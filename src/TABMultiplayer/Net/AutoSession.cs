using System.Diagnostics;
using System.Linq;
using ZX;

namespace TABMultiplayer.Net
{
    /// <summary>
    /// Unattended lobby for tests (no UI): "AutoSession = auto" makes instance 1 host and the other instances join
    /// 127.0.0.1 (AutoSessionAddress/AutoSessionPort). Clients mark themselves ready; the host chooses AutoSessionSave
    /// and starts once AutoSessionPlayers players are in the lobby and ready. From there the normal session code runs:
    /// save transfer, S.START, level load, Lockstep.StartSession. Combine with AutoRun (any value) so AutoRunner keeps
    /// the heartbeat for run-tests.ps1 and closes the game when the recording is done.
    /// </summary>
    internal static class AutoSession
    {
        private static string _role = "";   // "", "host", "join"
        private static int _players = 2;
        private static string _save = "";
        private static string _address = "127.0.0.1";
        private static int _port = Session.DefaultPort;
        private static bool _opened, _started;
        private static bool _searching;
        private static int _games = 1, _gamesStarted;
        private static readonly Stopwatch MenuIdle = new Stopwatch();
        private static readonly Stopwatch Retry = new Stopwatch();

        public static bool Enabled => _role.Length > 0;

        /// <summary>Test (TestRejoinAtTick): join the host again, as a player who lost the connection would.</summary>
        public static void RejoinForTest() => Session.Join("Instance " + Instance.Id, _address, _port);

        public static void Configure(Config config)
        {
            string mode = (config.AutoSession ?? "").Trim().ToLowerInvariant();
            if (mode == "auto") mode = Instance.Id == 1 ? "host" : "join";
            _role = mode == "host" || mode == "join" ? mode : "";
            if (!Enabled) return;
            _players = config.AutoSessionPlayers;
            _save = config.AutoSessionSave;
            _address = config.AutoSessionAddress;
            _port = config.AutoSessionPort;
            _games = config.AutoSessionGames;
            Log.Info("AutoSession: " + _role + (_role == "host" ? " for " + _players + " player(s), save '" + _save + "'" : " " + _address) + ", port " + _port);
        }

        /// <summary>Main thread, every frame (from Session's frame hook).</summary>
        public static void Frame()
        {
            if (!Enabled) return;
            ZXGame zx = ZXGame.get_Current();
            bool menuIdle = zx?.CurrentGameSystem is ZXSystem_StartScreen && !zx.ChangingScene && !zx.IsLoading;
            if (!menuIdle) { MenuIdle.Reset(); return; }
            if (!MenuIdle.IsRunning) MenuIdle.Start();
            if (MenuIdle.Elapsed.TotalSeconds < 3) return;
            if (_started)
            {
                // AutoSessionGames: back on the main menu with the session closed, the next game in the same process.
                if (_gamesStarted >= _games || Session.Current != Session.Phase.Idle) return;
                _started = false;
                _opened = false;
                Retry.Reset();
                Log.Info("AutoSession: game " + _gamesStarted + " of " + _games + " is over, " + (_role == "host" ? "hosting" : "joining") + " the next one in this process");
                return;
            }

            if (_role == "host")
            {
                if (!_opened)
                {
                    try { Config cfg = Config.Load(ModEntry.DataPath); Session.SetGameOptions(cfg.AutoSessionResources, true, cfg.AutoSessionPerformance || cfg.PerfFarZombies); } catch { }
                    // AutoSessionAddress=lan: a real LAN lobby (all interfaces, LAN discovery answers), as a player hosts one.
                    _opened = Session.Host("Instance " + Instance.Id, _port, bindAll: _address.ToLowerInvariant() == "lan");
                    // "newmap[:theme,duration,infected]" starts on a new random map instead of a save game.
                    if (_opened && _save.StartsWith("newmap")) Session.SetNewMap(NewMapGame.Settings.Parse(_save.Length > 7 ? _save.Substring(7) : ""));
                    else if (_opened) Session.SetSave(_save);
                    if (_opened) { try { if (Config.Load(ModEntry.DataPath).AutoSessionVeterancy) Session.SetExpertVeterancy(true); } catch { } }
                    return;
                }
                if (Session.Slots.Count(s => s.Taken) >= _players && Session.CannotStartReason() == null)
                {
                    _started = true;
                    _gamesStarted++;
                    Log.Info("AutoSession: everyone is ready, starting game " + _gamesStarted + " of " + _games);
                    Session.Start();
                }
                return;
            }

            // join: connect (again after a failure, e.g. the host was not listening yet), then stay ready
            if (Session.Current == Session.Phase.Idle && !_searching && (!Retry.IsRunning || Retry.Elapsed.TotalSeconds > 2))
            {
                Retry.Restart();
                if (_address.ToLowerInvariant() == "lan")
                {
                    // Find the lobby like a player would: LAN search, first joinable lobby with our build.
                    _searching = true;
                    LanDiscovery.SearchAsync(games =>
                    {
                        _searching = false;
                        LanDiscovery.Game g = games.FirstOrDefault(x => x.Joinable);
                        if (g != null) Session.Join("Instance " + Instance.Id, g.Address, g.TcpPort);
                    });
                    return;
                }
                Session.Join("Instance " + Instance.Id, _address, _port);
                return;
            }
            if (Session.Current == Session.Phase.Lobby && Session.LocalPlayer > 0 && !Session.Slots[Session.LocalPlayer - 1].Ready
                && Session.Slots[Session.LocalPlayer - 1].Taken && (!Retry.IsRunning || Retry.Elapsed.TotalSeconds > 1))
            {
                Retry.Restart();
                Session.SetReady(true);
            }
            if (Session.Current >= Session.Phase.Starting) { _started = true; _gamesStarted++; Log.Info("AutoSession: game " + _gamesStarted + " of " + _games + " starting"); }
        }
    }
}
