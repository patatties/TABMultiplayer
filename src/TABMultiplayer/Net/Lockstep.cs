using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using DXVision;
using TABMultiplayer.Determinism;
using ZX.Components;

namespace TABMultiplayer.Net
{
    /// <summary>
    /// Milestone 5: lockstep between two game instances (co-op, shared control of one colony).
    ///
    /// Boundaries: player input belongs to a boundary B = the moment between tick B and tick B+1
    /// (DeterministicClock.Ticks == B). Local input made at boundary k is scheduled for B = k + InputDelay and sent.
    /// When a peer's clock steps from k to k+1 it "closes" boundary k + InputDelay: it sends a BATCH message with
    /// all its input for that boundary (possibly none). Boundaries below InputDelay are empty for everyone.
    /// Before stepping from k to k+1 every peer needs the batches of all peers for boundary k, and applies all
    /// input of boundary k at the start of a frame (like the replay), ordered by (player, sequence).
    /// Every HashInterval ticks both peers exchange a state hash; a mismatch is logged as DESYNC.
    ///
    /// Transport (ILink): TCP with one text line per message (NetMode host/client), or Steam P2P inside a
    /// Steam lobby session (SteamSession; one P2P packet per message).
    /// </summary>
    internal static class Lockstep
    {
        public const int ProtocolVersion = 3; // 3: HELLO carries the mod build
        private const int HashInterval = 30;
        private const int PingIntervalMs = 2000;
        private const double PeerTimeoutSec = 30;

        public static bool Active { get; private set; }
        public static bool IsHost { get; private set; }
        public static int LocalPlayer => IsHost ? 1 : 2;
        public static int InputDelay { get; private set; } = 4;
        public static bool Connected => _peer != null && _helloReceived;

        /// <summary>The other player left (closed, lost or timed out); the game goes on with local input only.</summary>
        public static bool PeerGone => _peerGone;

        public static int Desyncs;
        public static long StalledFrames;

        private static ILink _peer;
        private static volatile bool _helloReceived;
        private static volatile bool _peerGone;
        private static readonly Stopwatch SinceReceived = new Stopwatch();
        private static Timer _pingTimer;
        private static TcpListener _listener;
        private static string _saveTag;

        private static int _localSeq;
        // boundary -> input events (player, seq, event)
        private static readonly Dictionary<long, List<(int Player, int Seq, InputCapture.InputEvent Event)>> Inputs =
            new Dictionary<long, List<(int, int, InputCapture.InputEvent)>>();
        private static readonly List<InputCapture.InputEvent> PendingLocal = new List<InputCapture.InputEvent>();
        private static readonly HashSet<long> RemoteClosed = new HashSet<long>();
        private static long _appliedBoundary = -1;
        private static long _closedUpTo = -1; // local batches sent for boundaries <= this
        private static readonly Dictionary<long, ulong> LocalHashes = new Dictionary<long, ulong>();
        private static readonly Dictionary<long, ulong> RemoteHashes = new Dictionary<long, ulong>();
        private static readonly object Sync = new object();

        // ---------------- setup ----------------

        public static void Start(string mode, string address, int port, int inputDelay, string saveTag)
        {
            Reset(mode == "host", inputDelay, saveTag);
            var t = new Thread(() => ConnectLoop(address, port)) { IsBackground = true, Name = "TABMultiplayer net connect" };
            t.Start();
            Log.Info("Lockstep: " + mode + " on " + address + ":" + port + ", input delay " + InputDelay + " ticks, save '" + _saveTag + "'");
        }

        /// <summary>
        /// Start over an already open link (Steam P2P). The link delivers messages through OnMessage;
        /// <paramref name="attach"/> connects it and returns the link to send on.
        /// </summary>
        public static void StartOnLink(bool isHost, int inputDelay, string saveTag, Func<Action<string>, ILink> attach)
        {
            Reset(isHost, inputDelay, saveTag);
            ILink link = attach(OnMessage);
            _peer = link;
            link.Send("HELLO|" + ProtocolVersion + "|" + LocalPlayer + "|" + BuildInfo.Id + ";" + _saveTag);
            Log.Info("Lockstep: " + (isHost ? "host" : "client") + " over " + link + ", input delay " + InputDelay + " ticks, save '" + _saveTag + "'");
        }

        private static void Reset(bool isHost, int inputDelay, string saveTag)
        {
            Stop();
            IsHost = isHost;
            InputDelay = Math.Max(1, inputDelay);
            _saveTag = saveTag ?? "";
            lock (Sync)
            {
                Inputs.Clear(); PendingLocal.Clear(); RemoteClosed.Clear(); LocalHashes.Clear(); RemoteHashes.Clear();
                _appliedBoundary = -1; _closedUpTo = InputDelay - 1; _localSeq = 0; Desyncs = 0; StalledFrames = 0;
            }
            _helloReceived = false;
            _peerGone = false;
            SinceReceived.Restart();
            PauseVote.Reset();
            Active = true;
            _pingTimer = new Timer(_ => PingAndWatch(), null, PingIntervalMs, PingIntervalMs);
        }

        public static void Stop()
        {
            Active = false;
            try { _pingTimer?.Dispose(); } catch { }
            _pingTimer = null;
            try { _peer?.Close(); } catch { }
            try { _listener?.Stop(); } catch { }
            _peer = null;
            _listener = null;
        }

        private static void ConnectLoop(string address, int port)
        {
            try
            {
                TcpClient client;
                if (IsHost)
                {
                    _listener = new TcpListener(IPAddress.Loopback, port);
                    _listener.Start();
                    Log.Info("Lockstep: waiting for the client on port " + port);
                    client = _listener.AcceptTcpClient();
                }
                else
                {
                    while (true)
                    {
                        try
                        {
                            client = new TcpClient();
                            client.Connect(address, port);
                            break;
                        }
                        catch
                        {
                            if (!Active) return;
                            Thread.Sleep(500);
                        }
                    }
                }
                client.NoDelay = true;
                _peer = new Peer(client, OnMessage);
                _peer.Send("HELLO|" + ProtocolVersion + "|" + LocalPlayer + "|" + BuildInfo.Id + ";" + _saveTag);
                Log.Info("Lockstep: connected to " + client.Client.RemoteEndPoint);
            }
            catch (Exception ex)
            {
                Log.Error("Lockstep: connect failed", ex);
            }
        }

        // ---------------- messages ----------------

        /// <summary>
        /// Background timer: keeps the link alive (PING, also while loading or paused) and declares the other
        /// player gone when nothing arrived for PeerTimeoutSec.
        /// </summary>
        private static void PingAndWatch()
        {
            try
            {
                if (!Active || _peerGone || !Connected) return;
                Send("PING");
                if (SinceReceived.Elapsed.TotalSeconds > PeerTimeoutSec)
                    PeerLost("nothing received for " + PeerTimeoutSec + " s");
            }
            catch (Exception ex)
            {
                Log.Error("Lockstep: ping failed", ex);
            }
        }

        /// <summary>
        /// The other player is gone. The game continues: boundaries no longer wait for them, and their part of
        /// the colony gets no new orders. Safe from any thread; only the first call counts.
        /// </summary>
        public static void PeerLost(string reason)
        {
            lock (Sync)
            {
                if (!Active || _peerGone) return;
                _peerGone = true;
            }
            Log.Info("Lockstep: the other player left (" + reason + "); the game continues without them");
            PauseVote.OnPeerLost();
        }

        /// <summary>Send a message to the other player unless they are gone.</summary>
        private static void Send(string message)
        {
            if (_peerGone) return;
            _peer?.Send(message);
        }

        /// <summary>For PauseVote: a message outside the input stream.</summary>
        public static void SendControl(string message) => Send(message);

        private static void OnMessage(string line)
        {
            if (_peerGone) return;
            SinceReceived.Restart();
            string[] p = line.Split(new[] { '|' }, 4);
            switch (p[0])
            {
                case "PING":
                    break;
                case "PAUSE":
                    PauseVote.OnMessage(p);
                    break;
                case "HELLO":
                    if (p[1] != ProtocolVersion.ToString(CultureInfo.InvariantCulture))
                        Log.Error("Lockstep: protocol mismatch " + p[1]);
                    // HELLO|protocol|player|build;save
                    string[] hello = p.Length > 3 ? p[3].Split(new[] { ';' }, 2) : new string[0];
                    string theirBuild = hello.Length == 2 ? hello[0] : "?";
                    string theirSave = hello.Length == 2 ? hello[1] : (hello.Length == 1 ? hello[0] : "");
                    if (theirBuild != BuildInfo.Id)
                        Log.Error("Lockstep: the other player runs mod build " + theirBuild + ", here " + BuildInfo.Id + ": expect desyncs");
                    if (theirSave != _saveTag)
                        Log.Error("Lockstep: other player loaded a different save: '" + theirSave + "' (here '" + _saveTag + "')");
                    _helloReceived = true;
                    Log.Info("Lockstep: hello from player " + p[2] + " (mod build " + theirBuild + ")");
                    break;
                case "IN": // IN|boundary|player|seq;event
                {
                    long b = long.Parse(p[1], CultureInfo.InvariantCulture);
                    int player = int.Parse(p[2], CultureInfo.InvariantCulture);
                    string[] rest = p[3].Split(new[] { ';' }, 2);
                    int seq = int.Parse(rest[0], CultureInfo.InvariantCulture);
                    var ev = InputCapture.InputEvent.Parse(rest[1]);
                    lock (Sync) Add(b, player, seq, ev);
                    break;
                }
                case "CLOSE": // CLOSE|boundary
                    lock (Sync) RemoteClosed.Add(long.Parse(p[1], CultureInfo.InvariantCulture));
                    break;
                case "HASH": // HASH|tick|hash
                {
                    long tick = long.Parse(p[1], CultureInfo.InvariantCulture);
                    ulong h = ulong.Parse(p[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    lock (Sync)
                    {
                        RemoteHashes[tick] = h;
                        CompareHash(tick);
                    }
                    break;
                }
            }
        }

        private static void Add(long boundary, int player, int seq, InputCapture.InputEvent ev)
        {
            if (!Inputs.TryGetValue(boundary, out var list)) Inputs[boundary] = list = new List<(int, int, InputCapture.InputEvent)>();
            list.Add((player, seq, ev));
        }

        // ---------------- local input ----------------

        /// <summary>Schedule a local input (captured at the current boundary) for boundary Ticks + InputDelay.</summary>
        public static void SubmitLocal(InputCapture.InputEvent ev) => SubmitLocal(ev, DeterministicClock.Ticks + InputDelay);

        /// <summary>Schedule a local input for a given boundary (must not be closed yet).</summary>
        public static void SubmitLocal(InputCapture.InputEvent ev, long boundary)
        {
            lock (Sync)
            {
                if (boundary <= _closedUpTo) boundary = _closedUpTo + 1;
                ev.Tick = boundary;
                int seq = _localSeq++;
                Add(boundary, LocalPlayer, seq, ev);
                Send("IN|" + boundary.ToString(CultureInfo.InvariantCulture) + "|" + LocalPlayer + "|" + seq + ";" + ev.Serialize());
            }
        }

        // ---------------- clock integration ----------------

        /// <summary>Frame start: apply all input of boundary Ticks once every peer closed it.</summary>
        public static void ApplyAtFrameStart()
        {
            long k = DeterministicClock.Ticks;
            if (k <= _appliedBoundary || !ReadyFor(k)) return;
            List<(int Player, int Seq, InputCapture.InputEvent Event)> list;
            lock (Sync)
            {
                Inputs.TryGetValue(k, out list);
                Inputs.Remove(k);
                _appliedBoundary = k;
            }
            if (list == null) return;
            // Orders read DXEntity.Position (distribution over the target, path cell, look-at angle). Between ticks
            // the render moves on-screen units to the interpolated position after the physics step, and each player
            // has a different camera. Put every dynamic entity on that same position first, on screen or not.
            Determinism.DeterministicClock.InterpolateAllPositions(DXGame.Current);
            foreach (var item in list.OrderBy(x => x.Player).ThenBy(x => x.Seq))
            {
                InputCapture.ApplyNetworkEvent(item.Event, item.Player == LocalPlayer);
            }
        }

        private static bool ReadyFor(long boundary)
        {
            if (_peerGone) return true; // alone now: only local input
            if (!Connected) return false;
            if (boundary < InputDelay) return true; // initial boundaries are empty for everyone
            lock (Sync) return RemoteClosed.Contains(boundary);
        }

        /// <summary>
        /// Called by the clock before stepping from Ticks to Ticks+1: allowed only after boundary Ticks has been applied.
        /// Closing our own batch for Ticks + InputDelay happens here too.
        /// </summary>
        public static bool CanStep()
        {
            long k = DeterministicClock.Ticks;
            if (_appliedBoundary < k)
            {
                StalledFrames++;
                return false;
            }
            lock (Sync)
            {
                long close = k + InputDelay;
                if (close > _closedUpTo)
                {
                    for (long b = _closedUpTo + 1; b <= close; b++) Send("CLOSE|" + b.ToString(CultureInfo.InvariantCulture));
                    _closedUpTo = close;
                }
                RemoteClosed.RemoveWhere(b => b < k - 1);
            }
            return true;
        }

        /// <summary>End of a logic tick (logic thread): exchange a state hash every HashInterval ticks.</summary>
        public static void OnTickEnd(long tick)
        {
            if (!Active || _peerGone || tick % HashInterval != 0) return;
            ulong h = ComputeStateHash();
            lock (Sync)
            {
                LocalHashes[tick] = h;
                CompareHash(tick);
            }
            Send("HASH|" + tick.ToString(CultureInfo.InvariantCulture) + "|" + h.ToString("x16"));
        }

        private static void CompareHash(long tick)
        {
            if (!LocalHashes.TryGetValue(tick, out ulong a) || !RemoteHashes.TryGetValue(tick, out ulong b)) return;
            LocalHashes.Remove(tick);
            RemoteHashes.Remove(tick);
            if (a != b)
            {
                Desyncs++;
                if (Desyncs <= 5) Log.Error("Lockstep: DESYNC at tick " + tick + " (local " + a.ToString("x16") + ", remote " + b.ToString("x16") + ")");
            }
            else if (tick % (HashInterval * 10) == 0)
            {
                Log.Info("Lockstep: in sync at tick " + tick);
            }
        }

        /// <summary>Same state hash as the recorder (entities with CLife: template, position, angle, life).</summary>
        private static ulong ComputeStateHash()
        {
            // The seeded draw counters catch divergence in entities outside this hash (no CLife, e.g. pickable items)
            // and in IDs at once, not only when it reaches a unit (2026-11-29: invisible for 277 ticks).
            ulong sum = Mix(Mix(Mix(Mix(14695981039346656037UL, (uint)Determinism.SimRandom.IdCalls), (uint)Determinism.SimRandom.RandomCalls),
                (uint)Determinism.SimRandom.SceneCalls), (uint)Determinism.SimRandom.BehaviourCalls);
            foreach (DXEntity e in DXGame.Current.Entities)
            {
                if (e == null || e.Disposed) continue;
                CLife life = e.GetComponent<CLife>();
                if (life == null) continue;
                ulong h = 14695981039346656037UL;
                foreach (char c in e.Template?.Name ?? e.GetType().Name) { h ^= c; h *= 1099511628211UL; }
                PointF p = e.Position;
                h = Mix(h, BitConverter.ToUInt32(BitConverter.GetBytes(p.X), 0));
                h = Mix(h, BitConverter.ToUInt32(BitConverter.GetBytes(p.Y), 0));
                h = Mix(h, BitConverter.ToUInt32(BitConverter.GetBytes(e.Angle), 0));
                h = Mix(h, (uint)life.Life);
                ulong z = h;
                z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
                z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
                sum += z ^ (z >> 31);
            }
            return sum;
        }

        private static ulong Mix(ulong h, uint v)
        {
            for (int i = 0; i < 4; i++) { h ^= (byte)(v >> (i * 8)); h *= 1099511628211UL; }
            return h;
        }

        // ---------------- transport ----------------

        private sealed class Peer : ILink
        {
            private readonly TcpClient _client;
            private readonly StreamWriter _writer;
            private readonly object _writeLock = new object();

            public Peer(TcpClient client, Action<string> onMessage)
            {
                _client = client;
                NetworkStream stream = client.GetStream();
                _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                var reader = new StreamReader(stream, new UTF8Encoding(false));
                var t = new Thread(() =>
                {
                    try
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            try { onMessage(line); }
                            catch (Exception ex) { Log.Error("Lockstep: bad message '" + line + "'", ex); }
                        }
                        PeerLost("connection closed by the other player");
                    }
                    catch (Exception ex)
                    {
                        PeerLost("connection lost: " + ex.Message); // ignored after Stop (we closed it)
                    }
                }) { IsBackground = true, Name = "TABMultiplayer net reader" };
                t.Start();
            }

            public void Send(string line)
            {
                try
                {
                    lock (_writeLock) _writer.WriteLine(line);
                }
                catch (Exception ex)
                {
                    PeerLost("send failed: " + ex.Message);
                }
            }

            public void Close() => _client.Close();
        }
    }
}
