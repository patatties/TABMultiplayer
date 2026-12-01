using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using DXVision;
using ZX.Components;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Milestone 3: records a checksum of the simulation state after every logic tick,
    /// so two runs of the same savegame can be compared.
    ///
    /// Runs inside DXGame.EventOnUpdate, i.e. on the logic task, after all entities were
    /// updated for that tick and while DXGame.SyncLogic is held.
    ///
    /// The main checksum is order-independent (sum of per-entity hashes) and ignores entity IDs,
    /// because IDs of new entities come from a time-seeded System.Random (DXGuid.New).
    /// A second, order-dependent hash (list order + IDs) is recorded alongside it.
    /// </summary>
    internal sealed class StateRecorder
    {
        // DXEntity.FreeingToPool is internal.
        private static readonly Func<DXEntity, bool> IsFreeingToPool =
            HarmonyLib.AccessTools.MethodDelegate<Func<DXEntity, bool>>(
                HarmonyLib.AccessTools.PropertyGetter(typeof(DXEntity), "FreeingToPool"));

        private const int DenseDumpTicks = 60;
        private readonly string _dir;
        private readonly int _recordTicks;
        private readonly int _dumpEvery;
        private readonly bool _pauseWhenDone;
        private readonly StringBuilder _ticks = new StringBuilder(1 << 16);
        private readonly StringBuilder _dumps = new StringBuilder(1 << 20);
        private readonly List<string> _dumpRows = new List<string>(4096);
        private readonly StringBuilder _velocities = new StringBuilder(1 << 16); // diagnostics: body velocities in the probe window
        private int _tick;
        private bool _finished;

        public StateRecorder(string runDir, int recordTicks, int dumpEvery, bool pauseWhenDone)
        {
            _dir = runDir;
            _recordTicks = recordTicks;
            _dumpEvery = dumpEvery;
            _pauseWhenDone = pauseWhenDone;
            _ticks.AppendLine("tick,iaIteration,gameTime,entities,stateHash,orderedHash,logicUsage,ids,random,sceneRandom,behaviourRandom");
            _dumps.AppendLine("tick,template,x,y,angle,life,id");
        }

        public bool Finished => _finished;

        /// <summary>Number of completed ticks.</summary>
        public int Tick => _tick;

        private int _decorationWithLife;

        // The template name's hash per template object (speed: it was hashed char by char for every entity, every tick).
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<object, ulong> TemplateHashes =
            new System.Collections.Concurrent.ConcurrentDictionary<object, ulong>();

        private static ulong TemplateHash(DXEntity e, string name)
        {
            object key = (object)e.Template ?? e.GetType();
            if (!TemplateHashes.TryGetValue(key, out ulong h)) TemplateHashes[key] = h = Fnv.String(name);
            return h;
        }

        private static readonly HarmonyLib.AccessTools.FieldRef<DXGame, List<DXEntity>> EntityList =
            HarmonyLib.AccessTools.FieldRefAccess<DXGame, List<DXEntity>>("_Entities");

        // Per-entity hashes of the parallel pass (speed, 2026-12-01: ~15 ms per tick on a 512 map with 18,000 zombies).
        private ulong[] _hashes = new ulong[0];
        private bool[] _counted = new bool[0];

        /// <summary>The same two checksums as the one-by-one pass, with the per-entity part on all cores.</summary>
        private bool TryParallelHashes(DXGame game, out ulong stateHash, out ulong orderedHash, out int count)
        {
            stateHash = 0; orderedHash = Fnv.Offset; count = 0;
            List<DXEntity> list = EntityList(game);
            int n = list?.Count ?? 0;
            if (!ParallelZombies.Enabled || n < 4096) return false;
            if (_hashes.Length < n) { _hashes = new ulong[n * 2]; _counted = new bool[n * 2]; }
            ulong[] hashes = _hashes;
            bool[] counted = _counted;
            ParallelZombies.For(n, i =>
            {
                counted[i] = false;
                DXEntity e = list[i];
                if (e == null || e.Disposed || IsFreeingToPool(e) || e.GetType() == typeof(DXEntity)) return;
                CLife life = e.GetComponent<CLife>();
                if (life == null) return;
                string template = e.Template?.Name ?? e.GetType().Name;
                PointF p = e.Position;
                ulong h = Fnv.Offset;
                h = Fnv.Add(h, TemplateHash(e, template));
                h = Fnv.Add(h, (uint)Bits.Of(p.X));
                h = Fnv.Add(h, (uint)Bits.Of(p.Y));
                h = Fnv.Add(h, (uint)Bits.Of(e.Angle));
                h = Fnv.Add(h, (uint)life.Life);
                hashes[i] = h;
                counted[i] = true;
            });
            for (int i = 0; i < n; i++)
            {
                if (!counted[i]) continue;
                count++;
                ulong h = hashes[i];
                stateHash += Fnv.Mix(h);
                orderedHash = Fnv.Add(orderedHash, h);
                orderedHash = Fnv.Add(orderedHash, list[i].ID);
            }
            return true;
        }

        /// <summary>Folder of this recording (ticks.csv, inputs.csv, dumps.csv ...).</summary>
        public string Dir => _dir;

        public void OnLogicTick()
        {
            if (_finished) return;
            DXGame game = DXGame.Current;
            if (game == null) return;

            _tick++;
            // Dump every tick at the start (to pin down the first divergent tick), then every DumpEvery ticks.
            bool dump = _dumpEvery > 0 && (SimRandom.InProbeWindow(_tick, DenseDumpTicks) || _tick % _dumpEvery == 0);
            ulong stateHash = 0;
            ulong orderedHash = Fnv.Offset;
            int count = 0;

            bool done = !dump && _tick > 1 && TryParallelHashes(game, out stateHash, out orderedHash, out count);
            if (!done)
            foreach (DXEntity e in game.Entities)
            {
                if (e == null || e.Disposed || IsFreeingToPool(e)) continue; // same filter as DXGame's logic tick
                if (e.GetType() == typeof(DXEntity)) { if (_tick == 1 && e.GetComponent<CLife>() != null) _decorationWithLife++; continue; } // decoration (speed)

                // Only entities with a life value (units, zombies, buildings). Decoration such as grass,
                // trees and mineral markers is re-scattered randomly on every load and is not simulated.
                CLife life = e.GetComponent<CLife>();
                if (life == null) continue;
                count++;

                string template = e.Template?.Name ?? e.GetType().Name;
                PointF p = e.Position;
                float angle = e.Angle;
                int lifeValue = life.Life;

                ulong h = Fnv.Offset;
                h = Fnv.Add(h, TemplateHash(e, template));
                h = Fnv.Add(h, (uint)Bits.Of(p.X));
                h = Fnv.Add(h, (uint)Bits.Of(p.Y));
                h = Fnv.Add(h, (uint)Bits.Of(angle));
                h = Fnv.Add(h, (uint)lifeValue);
                stateHash += Fnv.Mix(h);

                orderedHash = Fnv.Add(orderedHash, h);
                orderedHash = Fnv.Add(orderedHash, e.ID);

                if (dump)
                {
                    _dumpRows.Add(string.Join(",", template.Replace(',', ';'),
                        Bits.R(p.X), Bits.R(p.Y), Bits.R(angle),
                        lifeValue.ToString(CultureInfo.InvariantCulture), e.ID.ToString(CultureInfo.InvariantCulture)));
                }
            }

            if (!done && _tick > 1 && TryParallelHashes(game, out ulong ps, out ulong po, out int pc) && (ps != stateHash || po != orderedHash || pc != count))
                Log.Error("Recorder: the parallel checksum differs from the one-by-one checksum at tick " + _tick);
            if (_tick == 1) Log.Info("Recorder: plain decoration entities with a life value: " + _decorationWithLife + " (they are left out of the state hash)");
            _ticks.Append(_tick).Append(',')
                  .Append(game.IAIteration).Append(',')
                  .Append(game.GameTime.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                  .Append(count).Append(',')
                  .Append(stateHash.ToString("x16")).Append(',')
                  .Append(orderedHash.ToString("x16")).Append(',')
                  // Fraction of the real-time budget the previous logic tick used (1.0 = the game starts slowing down).
                  .Append(game.IALogicUsageFactor.ToString("0.###", CultureInfo.InvariantCulture))
                  // Cumulative seeded draws: the first tick where these differ between players is where they diverged,
                  // even if the difference is in entities outside the checksum (no CLife, e.g. pickable items).
                  .Append(',').Append(SimRandom.IdCalls).Append(',').Append(SimRandom.RandomCalls)
                  .Append(',').Append(SimRandom.SceneCalls).Append(',').Append(SimRandom.BehaviourCalls).AppendLine();

            if (dump)
            {
                _dumpRows.Sort(StringComparer.Ordinal);
                foreach (string row in _dumpRows) _dumps.Append(_tick).Append(',').AppendLine(row);
                _dumpRows.Clear();
            }


            // Diagnostics: every body's velocity in the dense probe window (positions alone showed a divergence only
            // after the next physics step; the velocity set by the logic shows it a few ticks earlier).
            if (SimRandom.InProbeWindow(_tick, DenseDumpTicks))
            {
                var rows = new List<string>();
                foreach (DXEntity e in game.Entities)
                {
                    if (e == null || e.Disposed || e.Body == null) continue;
                    PointF v = e.Body.Velocity;
                    rows.Add(e.ID.ToString(CultureInfo.InvariantCulture) + "," + (e.Template?.Name ?? e.GetType().Name).Replace(',', ';')
                             + "," + Bits.R(v.X) + "," + Bits.R(v.Y) + "," + Bits.R(e.Position.X) + "," + Bits.R(e.Position.Y));
                }
                rows.Sort(StringComparer.Ordinal);
                foreach (string r in rows) _velocities.Append(_tick).Append(',').AppendLine(r);
            }
            EntityProbe.OnTickEnd(_tick);
            if (_tick >= _recordTicks) Finish("completed " + _tick + " ticks");
            else if (_tick % 300 == 0) Write(); // every 10 s game time, so a crash or a lost game still leaves data
        }

        private bool _filesStarted;

        private void Write()
        {
            Directory.CreateDirectory(_dir);
            // ticks.csv and dumps.csv only grow: write the new part and drop it from memory, so a session of hours
            // costs the same per write as the first minute (this runs on the logic thread, lockstep waits for it).
            if (!_filesStarted)
            {
                File.WriteAllText(Path.Combine(_dir, "ticks.csv"), _ticks.ToString());
                File.WriteAllText(Path.Combine(_dir, "dumps.csv"), _dumps.ToString());
                _filesStarted = true;
            }
            else
            {
                File.AppendAllText(Path.Combine(_dir, "ticks.csv"), _ticks.ToString());
                File.AppendAllText(Path.Combine(_dir, "dumps.csv"), _dumps.ToString());
            }
            _ticks.Clear();
            _dumps.Clear();
            if (SimRandom.Enabled)
            {
                File.WriteAllText(Path.Combine(_dir, "random-calls.csv"), SimRandom.TakeTrace());
                File.WriteAllText(Path.Combine(_dir, "rng-states.csv"), SimRandom.TakeStateLog());
                File.WriteAllText(Path.Combine(_dir, "physics.csv"), PhysicsProbe.Take());
                File.WriteAllText(Path.Combine(_dir, "bodies-first-step.csv"), PhysicsProbe.TakeFirstBodies());
                File.WriteAllText(Path.Combine(_dir, "bodies-detail.csv"), PhysicsProbe.TakeDetail());
                File.WriteAllText(Path.Combine(_dir, "inputs.csv"), InputCapture.TakeRecorded());
                if (_velocities.Length > 0) File.WriteAllText(Path.Combine(_dir, "velocities.csv"), _velocities.ToString());
                if (EntityProbe.EntityId != 0)
                {
                    File.WriteAllText(Path.Combine(_dir, "entity-trace.csv"), EntityProbe.Take());
                    File.WriteAllText(Path.Combine(_dir, "entities-at-probe-start.csv"), EntityProbe.TakeAllEntities());
                }
            }
        }

        public void Finish(string reason)
        {
            if (_finished) return;
            _finished = true;
            try
            {
                Write();
                Log.Info("Recording finished after " + _tick + " ticks (" + reason + "): " + _dir
                         + (SimRandom.Enabled ? $" | seeded random calls={SimRandom.RandomCalls}, seeded IDs={SimRandom.IdCalls}, seeded scene random={SimRandom.SceneCalls}, behaviour random={SimRandom.BehaviourCalls} (+{SimRandom.BehaviourCallsOffTick} off tick)" : "")
                         + (DeterministicClock.Enabled ? $" | own clock ticks={DeterministicClock.Ticks}" : "")
                         + $" | scheduled delayed actions={SimScheduler.Scheduled}, throttled={SimScheduler.Throttled}"
                         + $" | inputs recorded={InputCapture.RecordedCount}, replayed={InputCapture.ReplayedCount}"
                         + $" | queued sim actions={QueuedSimActions.Wrapped}");
            }
            catch (Exception ex)
            {
                Log.Error("Could not write recording to " + _dir, ex);
            }

            DXGame game = DXGame.Current;
            if (_pauseWhenDone && game != null && reason.StartsWith("completed"))
            {
                // The Paused setter waits for the logic task, and we are on it: defer to the main thread.
                game.InvokeOnStartFrame(() => Net.PauseVote.SetPausedDirect(game, true));
            }
        }

        private static class Fnv
        {
            public const ulong Offset = 14695981039346656037UL;
            private const ulong Prime = 1099511628211UL;

            public static ulong Add(ulong h, ulong v)
            {
                for (int i = 0; i < 8; i++)
                {
                    h ^= (byte)(v >> (i * 8));
                    h *= Prime;
                }
                return h;
            }

            public static ulong String(string s)
            {
                ulong h = Offset;
                foreach (char c in s)
                {
                    h ^= c;
                    h *= Prime;
                }
                return h;
            }

            // splitmix64 finalizer: spreads bits so the per-entity sum doesn't cancel out.
            public static ulong Mix(ulong z)
            {
                z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
                z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
                return z ^ (z >> 31);
            }
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct Bits
        {
            [FieldOffset(0)] private float _f;
            [FieldOffset(0)] private int _i;

            public static int Of(float f) => new Bits { _f = f }._i;
            public static string R(float f) => f.ToString("R", CultureInfo.InvariantCulture);
        }
    }
}
