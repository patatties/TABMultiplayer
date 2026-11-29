using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using DXVision;
using HarmonyLib;
using Steamworks;
using ZX;

namespace TABMultiplayer.Net
{
    /// <summary>
    /// Milestone 6: co-op through a Steam lobby.
    ///
    /// Host ("SteamHost = &lt;savegame&gt;" in the ini): on the main menu it creates a friends-only lobby and opens
    /// Steam's invite dialog. A friend accepts the invite (or "Join game" in the friends list, or the game is started
    /// by Steam with +connect_lobby &lt;id&gt;) and joins the lobby. The friend then says JOIN over Steam P2P, the host
    /// sends its savegame (SAVE chunks) and START, and both load that save. The next level load runs the lockstep
    /// (Lockstep.StartOnLink) over the same P2P connection.
    ///
    /// Messages are UTF-8 text, one reliable P2P packet each:
    ///   JOIN|modVersion|name            friend -> host
    ///   REJECT|reason                   host -> friend
    ///   SAVE|name|ext|index|count|b64   host -> friend, the savegame files in chunks
    ///   START|gameId|name               host -> friend: load the save now
    ///   L|gameId|lockstep message       both ways, for Lockstep (dropped when the game id doesn't match)
    /// Steam's P2P transport relays through Steam when a direct connection isn't possible (no port forwarding).
    /// </summary>
    internal static class SteamSession
    {
        private const int Channel = 0;
        private const int ChunkBytes = 256 * 1024; // base64 below Steam's 1 MB per reliable packet
        private const string LobbyKey = "tabmp";

        public static CSteamID Lobby = CSteamID.Nil;
        public static CSteamID Peer = CSteamID.Nil;
        public static bool IsHost { get; private set; }
        public static int GameId { get; private set; }
        public static string GameSave { get; private set; } = "";

        /// <summary>The client stores the host's save in its own folder, so it never overwrites a save of its own.</summary>
        public static bool UseSessionSaveFolder => !IsHost && GameId != 0;

        public const string SessionSaveFolderName = "TABMultiplayer-session";

        private static bool _ready;
        private static readonly Stopwatch InitRetry = Stopwatch.StartNew();
        private static CSteamID _me;
        private static string _hostSave = "";
        private static bool _hostTried;
        private static bool _pendingLevel;     // next level load is the session game
        private static bool _unpausePending;
        private static readonly Stopwatch MenuIdle = new Stopwatch();
        private static readonly Stopwatch LevelVisible = new Stopwatch();
        private static readonly ConcurrentQueue<Action> MainThread = new ConcurrentQueue<Action>();
        private static readonly Dictionary<string, string[]> IncomingSave = new Dictionary<string, string[]>();

        // Kept in fields: Steamworks.NET unregisters a callback when its object is collected.
        private static Callback<LobbyEnter_t> _onLobbyEnter;
        private static Callback<GameLobbyJoinRequested_t> _onJoinRequested;
        private static Callback<GameRichPresenceJoinRequested_t> _onRichPresenceJoin;
        private static Callback<LobbyChatUpdate_t> _onLobbyChatUpdate;
        private static Callback<P2PSessionRequest_t> _onP2PRequest;
        private static Callback<P2PSessionConnectFail_t> _onP2PFail;
        private static CallResult<LobbyCreated_t> _onLobbyCreated;

        private static readonly object LinkGate = new object();
        private static Action<string> _lockstepHandler;
        private static readonly List<(int Game, string Message)> Buffered = new List<(int, string)>();

        /// <summary>Exact build of the mod (DLL hash); both players must match. See BuildInfo.</summary>
        private static string ModVersion => BuildInfo.Id;

        /// <summary>Message window for the local player (main thread).</summary>
        private static void Notice(string title, string text)
        {
            Log.Info("Steam: notice '" + title + "': " + text);
            try { ZX.GUI.ZXMessageBox.ShowOK(title, text, null); }
            catch (Exception ex) { Log.Error("Steam: could not show a message window", ex); }
        }

        public static void Configure(Config config)
        {
            _hostSave = Instance.Id == 1 ? (config.SteamHost ?? "").Trim() : "";
            if (_hostSave.Length > 0) Log.Info("Steam: will host a lobby for savegame '" + _hostSave + "' on the main menu");
        }

        // ---------------- frame (main thread) ----------------

        [HarmonyPatch(typeof(DXGame), "SetCamera")]
        private static class FramePatch
        {
            [HarmonyPrefix]
            private static void Prefix(DXGame __instance)
            {
                try
                {
                    Frame(__instance);
                }
                catch (Exception ex)
                {
                    Log.Error("Steam: frame failed", ex);
                }
            }
        }

        private static void Frame(DXGame game)
        {
            if (!_ready)
            {
                if (InitRetry.ElapsedMilliseconds < 1000) return;
                InitRetry.Restart();
                TryInit();
                if (!_ready) return;
            }
            SteamAPI.RunCallbacks(); // harmless if the game runs them too
            while (MainThread.TryDequeue(out Action action))
            {
                try { action(); }
                catch (Exception ex) { Log.Error("Steam: session action failed", ex); }
            }

            ZXGame zx = ZXGame.get_Current();
            bool menuIdle = zx?.CurrentGameSystem is ZXSystem_StartScreen && !zx.ChangingScene && !zx.IsLoading;
            if (!menuIdle) MenuIdle.Reset();
            else if (!MenuIdle.IsRunning) MenuIdle.Start();

            if (_hostSave.Length > 0 && !_hostTried && MenuIdle.Elapsed.TotalSeconds > 2)
            {
                _hostTried = true;
                HostLobby();
            }

            if (_unpausePending)
            {
                bool levelShown = DXScene.Current?.RootObject is DXIsometricGridObject && zx != null && !zx.IsLoading && !zx.ChangingScene;
                if (!levelShown) LevelVisible.Reset();
                else if (!LevelVisible.IsRunning) LevelVisible.Start();
                if (LevelVisible.Elapsed.TotalSeconds > 1)
                {
                    _unpausePending = false;
                    game.Paused = false;
                    Log.Info("Steam: session game loaded, unpaused");
                }
            }
        }

        private static void TryInit()
        {
            try
            {
                _me = SteamUser.GetSteamID();
            }
            catch (Exception)
            {
                return; // Steam not initialised by the game yet
            }
            if (_me == CSteamID.Nil) return;
            _ready = true;
            _onLobbyEnter = Callback<LobbyEnter_t>.Create(OnLobbyEnter);
            _onJoinRequested = Callback<GameLobbyJoinRequested_t>.Create(c => { Log.Info("Steam: invite accepted, joining lobby " + c.m_steamIDLobby); Join(c.m_steamIDLobby); });
            _onRichPresenceJoin = Callback<GameRichPresenceJoinRequested_t>.Create(c => JoinFromConnectString(c.m_rgchConnect));
            _onLobbyChatUpdate = Callback<LobbyChatUpdate_t>.Create(OnLobbyChatUpdate);
            _onP2PRequest = Callback<P2PSessionRequest_t>.Create(OnP2PRequest);
            _onP2PFail = Callback<P2PSessionConnectFail_t>.Create(c =>
            {
                Log.Error("Steam: P2P connection to " + Name(c.m_steamIDRemote) + " failed (error " + c.m_eP2PSessionError + ")");
                if (c.m_steamIDRemote == Peer) Lockstep.PeerLost("Steam P2P connection failed (error " + c.m_eP2PSessionError + ")");
            });
            _onLobbyCreated = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
            new Thread(ReceiveLoop) { IsBackground = true, Name = "TABMultiplayer steam receive" }.Start();
            Log.Info("Steam: ready as " + Name(_me) + " (" + _me + ")");

            // Started by Steam from an invite while the game was not running: +connect_lobby <id>
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "+connect_lobby") JoinFromConnectString("+connect_lobby " + args[i + 1]);
        }

        private static string Name(CSteamID id)
        {
            try { return SteamFriends.GetFriendPersonaName(id); }
            catch { return id.ToString(); }
        }

        // ---------------- lobby ----------------

        private static void HostLobby()
        {
            Log.Info("Steam: creating a friends-only lobby");
            _onLobbyCreated.Set(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, 2));
        }

        private static void OnLobbyCreated(LobbyCreated_t result, bool ioFailure)
        {
            if (ioFailure || result.m_eResult != EResult.k_EResultOK)
            {
                Log.Error("Steam: could not create a lobby (" + result.m_eResult + (ioFailure ? ", IO failure" : "") + ")");
                return;
            }
            Lobby = new CSteamID(result.m_ulSteamIDLobby);
            IsHost = true;
            SteamMatchmaking.SetLobbyData(Lobby, LobbyKey, ModVersion);
            SteamMatchmaking.SetLobbyData(Lobby, "built", BuildInfo.BuiltUtc);
            SteamMatchmaking.SetLobbyData(Lobby, "save", _hostSave);
            SteamFriends.SetRichPresence("connect", "+connect_lobby " + Lobby.m_SteamID.ToString(CultureInfo.InvariantCulture));
            Log.Info("Steam: lobby " + Lobby + " created; opening the invite dialog");
            SteamFriends.ActivateGameOverlayInviteDialog(Lobby);
        }

        private static void JoinFromConnectString(string connect)
        {
            string[] parts = (connect ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (parts[i] == "+connect_lobby" && ulong.TryParse(parts[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong id))
                {
                    Log.Info("Steam: joining lobby " + id + " (" + connect + ")");
                    Join(new CSteamID(id));
                    return;
                }
            }
            Log.Error("Steam: unknown join request '" + connect + "'");
        }

        private static void Join(CSteamID lobby)
        {
            if (Lobby != CSteamID.Nil && Lobby != lobby) SteamMatchmaking.LeaveLobby(Lobby);
            SteamMatchmaking.JoinLobby(lobby);
        }

        private static void OnLobbyEnter(LobbyEnter_t c)
        {
            var lobby = new CSteamID(c.m_ulSteamIDLobby);
            if (c.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                Log.Error("Steam: could not enter lobby " + lobby + " (response " + c.m_EChatRoomEnterResponse + ")");
                return;
            }
            Lobby = lobby;
            CSteamID owner = SteamMatchmaking.GetLobbyOwner(lobby);
            if (owner == _me) return; // our own lobby (host)

            IsHost = false;
            Peer = owner;
            string hostVersion = SteamMatchmaking.GetLobbyData(lobby, LobbyKey);
            Log.Info("Steam: entered lobby of " + Name(owner) + " (mod " + hostVersion + ", save '" + SteamMatchmaking.GetLobbyData(lobby, "save") + "')");
            if (hostVersion != ModVersion)
            {
                string hostBuilt = SteamMatchmaking.GetLobbyData(lobby, "built");
                Log.Error("Steam: host runs mod build " + hostVersion + " (" + hostBuilt + " UTC), here " + ModVersion + " (" + BuildInfo.BuiltUtc + " UTC); leaving the lobby");
                SteamMatchmaking.LeaveLobby(lobby);
                Lobby = CSteamID.Nil;
                Peer = CSteamID.Nil;
                Notice("Different mod version",
                    "The host has a different build of TAB Multiplayer.\n\nHost: " + hostVersion + " (" + hostBuilt + " UTC)\nYou: "
                    + ModVersion + " (" + BuildInfo.BuiltUtc + " UTC)\n\nInstall the same zip as the host and try again.");
                return;
            }
            SendRaw(Peer, "JOIN|" + ModVersion + "|" + Name(_me) + "|" + BuildInfo.BuiltUtc);
        }

        private static void OnLobbyChatUpdate(LobbyChatUpdate_t c)
        {
            var user = new CSteamID(c.m_ulSteamIDUserChanged);
            const uint entered = 0x0001; // k_EChatMemberStateChangeEntered
            if ((c.m_rgfChatMemberStateChange & entered) != 0)
            {
                Log.Info("Steam: " + Name(user) + " entered the lobby");
                return;
            }
            Log.Info("Steam: " + Name(user) + " left the lobby (state change " + c.m_rgfChatMemberStateChange + ")");
            if (user == Peer)
            {
                Log.Info("Steam: the other player left the lobby");
                Lockstep.PeerLost("left the Steam lobby");
                SteamNetworking.CloseP2PSessionWithUser(Peer);
                Peer = CSteamID.Nil;
            }
        }

        private static bool IsLobbyMember(CSteamID user)
        {
            if (Lobby == CSteamID.Nil) return false;
            int n = SteamMatchmaking.GetNumLobbyMembers(Lobby);
            for (int i = 0; i < n; i++)
                if (SteamMatchmaking.GetLobbyMemberByIndex(Lobby, i) == user) return true;
            return false;
        }

        private static void OnP2PRequest(P2PSessionRequest_t c)
        {
            CSteamID user = c.m_steamIDRemote;
            if (user == Peer || IsLobbyMember(user))
            {
                SteamNetworking.AcceptP2PSessionWithUser(user);
                Log.Info("Steam: accepted P2P connection from " + Name(user));
            }
            else
            {
                Log.Info("Steam: ignored P2P connection from " + Name(user) + " (not in our lobby)");
            }
        }

        // ---------------- messages ----------------

        private static void SendRaw(CSteamID to, string message)
        {
            byte[] data = Encoding.UTF8.GetBytes(message);
            if (!SteamNetworking.SendP2PPacket(to, data, (uint)data.Length, EP2PSend.k_EP2PSendReliable, Channel))
                Log.Error("Steam: sending " + data.Length + " bytes to " + to + " failed");
        }

        private static void ReceiveLoop()
        {
            byte[] buffer = new byte[64 * 1024];
            while (true)
            {
                try
                {
                    while (SteamNetworking.IsP2PPacketAvailable(out uint size, Channel))
                    {
                        if (buffer.Length < size) buffer = new byte[size];
                        if (!SteamNetworking.ReadP2PPacket(buffer, size, out uint read, out CSteamID from, Channel)) break;
                        Dispatch(from, Encoding.UTF8.GetString(buffer, 0, (int)read));
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Steam: receive failed", ex);
                    Thread.Sleep(1000);
                }
                Thread.Sleep(1);
            }
        }

        private static void Dispatch(CSteamID from, string message)
        {
            if (message.StartsWith("L|", StringComparison.Ordinal))
            {
                if (from != Peer) return;
                string[] p = message.Split(new[] { '|' }, 3);
                int game = int.Parse(p[1], CultureInfo.InvariantCulture);
                lock (LinkGate)
                {
                    if (_lockstepHandler != null && game == GameId) _lockstepHandler(p[2]);
                    else Buffered.Add((game, p[2])); // the other player's level loaded first
                }
                return;
            }
            MainThread.Enqueue(() => HandleSessionMessage(from, message));
        }

        private static void HandleSessionMessage(CSteamID from, string message)
        {
            string[] p = message.Split('|');
            switch (p[0])
            {
                case "JOIN": // host
                    if (!IsHost) return;
                    if (Peer != CSteamID.Nil && Peer != from)
                    {
                        SendRaw(from, GameId != 0 ? "REJECT|This game has already started." : "REJECT|This game already has two players.");
                        return;
                    }
                    if (p.Length > 1 && p[1] != ModVersion)
                    {
                        string theirBuilt = p.Length > 3 ? p[3] : "?";
                        SendRaw(from, "REJECT|The host has a different build of TAB Multiplayer. Host: " + ModVersion + " (" + BuildInfo.BuiltUtc + " UTC), you: " + p[1] + " (" + theirBuilt + " UTC). Install the same zip as the host.");
                        Log.Error("Steam: " + Name(from) + " has mod build " + p[1] + " (" + theirBuilt + " UTC), here " + ModVersion + " (" + BuildInfo.BuiltUtc + " UTC); refused");
                        return;
                    }
                    Peer = from;
                    Log.Info("Steam: " + Name(from) + " joined; sending savegame '" + _hostSave + "' and starting");
                    StartGameAsHost();
                    break;

                case "REJECT":
                    Log.Error("Steam: the host refused: " + (p.Length > 1 ? p[1] : "?"));
                    Notice("Could not join", p.Length > 1 ? p[1] : "The host refused.");
                    break;

                case "SAVE": // SAVE|name|ext|index|count|b64
                    if (from != Peer || IsHost) return;
                    ReceiveSaveChunk(p[1], p[2], int.Parse(p[3], CultureInfo.InvariantCulture), int.Parse(p[4], CultureInfo.InvariantCulture), p[5]);
                    break;

                case "START": // START|gameId|name
                    if (from != Peer || IsHost) return;
                    BeginGame(int.Parse(p[1], CultureInfo.InvariantCulture), p[2]);
                    break;
            }
        }

        // ---------------- savegame transfer and start ----------------

        private static void StartGameAsHost()
        {
            string folder = ZXGame.get_SaveGameFolder();
            var files = new List<(string Ext, byte[] Data)>();
            foreach (string ext in new[] { ".zxsav", ".zxcheck" })
            {
                string path = Path.Combine(folder, _hostSave + ext);
                if (!File.Exists(path))
                {
                    Log.Error("Steam: savegame file " + path + " not found");
                    SendRaw(Peer, "REJECT|the host's savegame is missing");
                    return;
                }
                files.Add((ext, File.ReadAllBytes(path)));
            }
            foreach (var (ext, data) in files)
            {
                int count = Math.Max(1, (data.Length + ChunkBytes - 1) / ChunkBytes);
                for (int i = 0; i < count; i++)
                {
                    int offset = i * ChunkBytes;
                    string b64 = Convert.ToBase64String(data, offset, Math.Min(ChunkBytes, data.Length - offset));
                    SendRaw(Peer, "SAVE|" + _hostSave + "|" + ext + "|" + i + "|" + count + "|" + b64);
                }
                Log.Info("Steam: sent " + _hostSave + ext + " (" + data.Length + " bytes, " + count + " chunks)");
            }
            int gameId = (Environment.TickCount & 0x7fffffff) | 1;
            SendRaw(Peer, "START|" + gameId + "|" + _hostSave);
            BeginGame(gameId, _hostSave);
        }

        private static void ReceiveSaveChunk(string name, string ext, int index, int count, string b64)
        {
            string key = name + ext;
            if (!IncomingSave.TryGetValue(key, out string[] chunks) || chunks.Length != count) IncomingSave[key] = chunks = new string[count];
            chunks[index] = b64;
            foreach (string chunk in chunks) if (chunk == null) return;

            IncomingSave.Remove(key);
            var bytes = new MemoryStream();
            foreach (string chunk in chunks) { byte[] part = Convert.FromBase64String(chunk); bytes.Write(part, 0, part.Length); }
            string folder = SessionSaveFolder();
            Directory.CreateDirectory(folder);
            // Same file name as on the host: the save's password is derived from it.
            File.WriteAllBytes(Path.Combine(folder, name + ext), bytes.ToArray());
            Log.Info("Steam: received " + name + ext + " (" + bytes.Length + " bytes) into " + folder);
        }

        /// <summary>Folder for the host's save on the client (inside this instance's save folder).</summary>
        public static string SessionSaveFolder() => Path.Combine(Determinism.SaveRestorer.InstanceSavesFolder, SessionSaveFolderName);

        private static void BeginGame(int gameId, string save)
        {
            lock (LinkGate)
            {
                GameId = gameId;
                Buffered.RemoveAll(m => m.Game != gameId);
            }
            GameSave = save;
            if (IsHost && Lobby != CSteamID.Nil)
            {
                // Joining is only possible in the lobby before the game: close it and drop "Join game" in the friends list.
                SteamMatchmaking.SetLobbyJoinable(Lobby, false);
                SteamFriends.SetRichPresence("connect", null);
                Log.Info("Steam: game started, lobby closed to new players");
            }
            _pendingLevel = true;
            _unpausePending = true;
            ZXGame zx = ZXGame.get_Current();
            if (!(zx?.CurrentGameSystem is ZXSystem_StartScreen))
                Log.Error("Steam: not on the main menu; loading the session save anyway");
            Log.Info("Steam: game " + gameId + " starts, loading '" + save + "' (" + (IsHost ? "host" : "client, from " + SessionSaveFolder()) + ")");
            DXGame.Current.InvokeOnStartFrame(() => ZXGame.get_Current().LoadGameSaved(save));
        }

        // ---------------- lockstep link ----------------

        /// <summary>Called by LoadLevel: true once for the level load that starts the session game.</summary>
        public static bool TakePendingGame()
        {
            if (!_pendingLevel || Peer == CSteamID.Nil) return false;
            _pendingLevel = false;
            return true;
        }

        /// <summary>Connect Lockstep to the P2P link; delivers messages that arrived before this level loaded.</summary>
        public static ILink AttachLockstep(Action<string> handler)
        {
            lock (LinkGate)
            {
                _lockstepHandler = handler;
                foreach (var m in Buffered)
                    if (m.Game == GameId) handler(m.Message);
                Buffered.Clear();
            }
            return new SteamLink(Peer, GameId);
        }

        private sealed class SteamLink : ILink
        {
            private readonly CSteamID _to;
            private readonly int _game;

            public SteamLink(CSteamID to, int game)
            {
                _to = to;
                _game = game;
            }

            public void Send(string message) => SendRaw(_to, "L|" + _game.ToString(CultureInfo.InvariantCulture) + "|" + message);

            public void Close()
            {
                lock (LinkGate) _lockstepHandler = null;
            }

            public override string ToString() => "Steam P2P with " + Name(_to) + " (game " + _game + ")";
        }
    }
}
