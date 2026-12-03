using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TABMultiplayer.Net;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Test (ini TestFeedReplay = a replay folder or its replay.txt): a real multiplayer session plays a recorded game
    /// again. Every window sends the recorded orders of its own player number through lockstep as if that player gave
    /// them, at their recorded boundary (submitted well ahead, so latency does not move them). Lockstep's state hash
    /// exchange then shows whether all PCs stay in sync, also with TestLatencyMs (user, 2026-12-03: "play the whole
    /// multiplayer game again with 4 players and 100 ms"). The recorded hashes are compared too, for information only:
    /// a game part recorded after an in-process reload, or with another build, may go its own way from tick 30 on.
    /// </summary>
    internal static class ReplayFeed
    {
        private const int Lead = 120; // ticks ahead of the clock an order is handed to lockstep
        private static List<(long Boundary, int Seq, InputCapture.InputEvent Event)> _orders;
        private static Dictionary<long, string> _hashes;
        private static int _next, _late, _matched, _differed;
        private static long _firstDiff = -1;

        public static bool Active => _orders != null;

        /// <summary>A session game started its lockstep (main thread).</summary>
        public static void Start()
        {
            _orders = null; _hashes = null; _next = _late = _matched = _differed = 0; _firstDiff = -1;
            string want = DeterminismTest.CurrentConfig?.TestFeedReplay;
            if (string.IsNullOrWhiteSpace(want)) return;
            try
            {
                string file = want.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? want : Path.Combine(want, Replay.FileName);
                if (!Path.IsPathRooted(file)) file = Path.Combine(Replay.RootFolder, file);
                int me = Lockstep.LocalPlayer;
                var orders = new List<(long, int, InputCapture.InputEvent)>();
                var hashes = new Dictionary<long, string>();
                bool inOrders = false;
                foreach (string line in File.ReadAllLines(file))
                {
                    if (!inOrders) { inOrders = line == "orders:"; continue; }
                    if (line.StartsWith("H\t", StringComparison.Ordinal))
                    {
                        string[] hf = line.Split('\t');
                        if (hf.Length >= 3) hashes[long.Parse(hf[1], CultureInfo.InvariantCulture)] = hf[2];
                        continue;
                    }
                    string[] f = line.Split(new[] { '\t' }, 4);
                    if (f.Length < 4 || int.Parse(f[1], CultureInfo.InvariantCulture) != me) continue;
                    orders.Add((long.Parse(f[0], CultureInfo.InvariantCulture), int.Parse(f[2], CultureInfo.InvariantCulture), InputCapture.InputEvent.Parse(f[3])));
                }
                _orders = orders.OrderBy(o => o.Item1).ThenBy(o => o.Item2).ToList();
                _hashes = hashes;
                Log.Info("ReplayFeed: " + _orders.Count + " recorded order(s) of player " + me + " from " + file + " will be sent through lockstep; "
                         + hashes.Count + " recorded state hash(es) up to tick " + (hashes.Count > 0 ? hashes.Keys.Max() : 0));
            }
            catch (Exception ex) { Log.Error("ReplayFeed: could not read " + want, ex); _orders = null; }
        }

        /// <summary>Main thread, every frame of a running session game: hand lockstep the orders that come up soon.</summary>
        public static void Frame()
        {
            if (_orders == null) return;
            long horizon = DeterministicClock.Ticks + Lead;
            while (_next < _orders.Count && _orders[_next].Boundary <= horizon)
            {
                var o = _orders[_next++];
                if (o.Boundary <= Lockstep.ClosedUpTo && _late++ < 5)
                    Log.Error("ReplayFeed: order for boundary " + o.Boundary + " came too late (closed up to " + Lockstep.ClosedUpTo + "); it moves to a later tick");
                Lockstep.SubmitLocal(o.Event, o.Boundary);
                if (_next == _orders.Count) Log.Info("ReplayFeed: all " + _orders.Count + " order(s) sent (" + _late + " late)");
            }
        }

        /// <summary>Every state hash of this game (logic thread): compare with the recorded game (information only).</summary>
        public static void OnHash(long tick, string hash)
        {
            if (_hashes == null || !_hashes.TryGetValue(tick, out string want)) return;
            if (want == hash) { _matched++; if (tick % 3000 == 0) Log.Info("ReplayFeed: tick " + tick + " equals the recorded game (" + _matched + " equal, " + _differed + " different)"); return; }
            _differed++;
            if (_firstDiff < 0)
            {
                _firstDiff = tick;
                Log.Info("ReplayFeed: from tick " + tick + " this game differs from the recorded one (information: a reloaded or older recording); the PCs are compared with each other by lockstep");
            }
        }
    }
}
