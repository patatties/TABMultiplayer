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
        private List<string> _dumpRows = new List<string>(4096);
        private readonly StringBuilder _velocities = new StringBuilder(1 << 16); // diagnostics: body velocities in the probe window
        private readonly StringBuilder _hidden = new StringBuilder(1 << 16); // diagnostics (RecordHiddenState): zombies' turn/walk state in the probe window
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

        // Per-entity terms of the parallel pass (speed, 2026-12-01: ~15 ms per tick on a 512 map with 18,000 zombies).
        private ulong[] _hashes = new ulong[0];
        private ulong[] _ids = new ulong[0];
        private bool[] _counted = new bool[0];
        private string[] _rows = new string[0];

        private static CLife LifeOf(DXEntity e) => e is ZX.Entities.ZXEntity z ? z.get_CLife() : e.GetComponent<CLife>(); // the entity's cached field (speed)

        /// <summary>One entity's hash: template, position, angle and life.</summary>
        private static ulong EntityHash(DXEntity e, CLife life)
        {
            PointF p = e.Position;
            ulong h = Fnv.Offset;
            h = Fnv.Add(h, TemplateHash(e, e.Template?.Name ?? e.GetType().Name));
            h = Fnv.Add(h, (uint)Bits.Of(p.X));
            h = Fnv.Add(h, (uint)Bits.Of(p.Y));
            h = Fnv.Add(h, (uint)Bits.Of(e.Angle));
            h = Fnv.Add(h, (uint)life.Life);
            return h;
        }

        /// <summary>
        /// The order-dependent hash's term for the counted entity number i (entities with a life value, in list order; 2026-12-04: a sum of per-index terms instead of
        /// one FNV chain, so it is computed on all cores; the chain was ~19% of the logic task on 512 nightmare with debug
        /// logs on). Another order, or other IDs, gives other terms; local-only entities without life do not shift the numbers. Only runs of the same build are compared.
        /// </summary>
        private static ulong OrderedTerm(ulong h, ulong id, int i) => Fnv.Mix(h ^ Fnv.Mix(id + 0x9e3779b97f4a7c15UL * (ulong)(i + 1)));

        private bool TryParallelHashes(DXGame game, bool dump, out ulong stateHash, out ulong orderedHash, out int count)
        {
            stateHash = 0; orderedHash = 0; count = 0;
            List<DXEntity> list = EntityList(game);
            int n = list?.Count ?? 0;
            if (!ParallelZombies.Enabled || n < 4096) return false;
            if (_hashes.Length < n) { _hashes = new ulong[n * 2]; _ids = new ulong[n * 2]; _counted = new bool[n * 2]; }
            if (dump && _rows.Length < n) _rows = new string[n * 2];
            ulong[] hashes = _hashes, ids = _ids;
            bool[] counted = _counted;
            string[] rows = _rows;
            ParallelZombies.For(n, i =>
            {
                counted[i] = false;
                if (dump) rows[i] = null;
                DXEntity e = list[i];
                if (e == null || e.Disposed || IsFreeingToPool(e) || e.GetType() == typeof(DXEntity)) return;
                CLife life = LifeOf(e);
                if (life == null) return;
                ulong h = EntityHash(e, life);
                hashes[i] = Fnv.Mix(h);
                ids[i] = e.ID;
                counted[i] = true;
                if (dump) rows[i] = DumpRow(e, life);
            });
            for (int i = 0; i < n; i++)
            {
                if (!counted[i]) continue;
                count++;
                stateHash += hashes[i];
                orderedHash += OrderedTerm(hashes[i], ids[i], count - 1);
                if (dump) _dumpRows.Add(rows[i]);
            }
            return true;
        }

        private static string DumpRow(DXEntity e, CLife life)
        {
            PointF p = e.Position;
            return string.Join(",", (e.Template?.Name ?? e.GetType().Name).Replace(',', ';'),
                Bits.R(p.X), Bits.R(p.Y), Bits.R(e.Angle),
                life.Life.ToString(CultureInfo.InvariantCulture), e.ID.ToString(CultureInfo.InvariantCulture));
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
            ulong orderedHash = 0;
            int count = 0;

            // All cores (dump rows too) from tick 2 on; the first tick one by one, and checked against the parallel pass.
            bool done = _tick > 1 && TryParallelHashes(game, dump, out stateHash, out orderedHash, out count);
            if (!done)
            {
                List<DXEntity> list = EntityList(game);
                for (int i = 0; i < list.Count; i++)
                {
                    DXEntity e = list[i];
                    if (e == null || e.Disposed || IsFreeingToPool(e)) continue; // same filter as DXGame's logic tick
                    if (e.GetType() == typeof(DXEntity)) { if (_tick == 1 && e.GetComponent<CLife>() != null) _decorationWithLife++; continue; } // decoration (speed)

                    // Only entities with a life value (units, zombies, buildings). Decoration such as grass,
                    // trees and mineral markers is re-scattered randomly on every load and is not simulated.
                    CLife life = LifeOf(e);
                    if (life == null) continue;
                    count++;
                    ulong h = EntityHash(e, life);
                    ulong mixed = Fnv.Mix(h);
                    stateHash += mixed;
                    orderedHash += OrderedTerm(mixed, e.ID, count - 1);
                    if (dump) _dumpRows.Add(DumpRow(e, life));
                }
                if (_tick == 1 && TryParallelHashes(game, false, out ulong ps, out ulong po, out int pc) && (ps != stateHash || po != orderedHash || pc != count))
                    Log.Error("Recorder: the parallel checksum differs from the one-by-one checksum at tick " + _tick);
            }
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
                // Sorted and appended by the writer (off the logic thread; it owns _dumps).
                List<string> rows = _dumpRows;
                _dumpRows = new List<string>(rows.Count);
                int dumpTick = _tick;
                Queue(() =>
                {
                    rows.Sort(StringComparer.Ordinal);
                    foreach (string row in rows) _dumps.Append(dumpTick).Append(',').AppendLine(row);
                });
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
                if (HiddenStateProbe.Wanted)
                {
                    if (_hidden.Length == 0) _hidden.AppendLine(HiddenStateProbe.Header);
                    HiddenStateProbe.AppendRows(EntityList(game), _tick, _hidden);
                }
            }
            EntityProbe.OnTickEnd(_tick);
            if (_tick >= _recordTicks) Finish("completed " + _tick + " ticks");
            else if (_tick % 300 == 0) Write(); // every 10 s game time, so a crash or a lost game still leaves data
        }

        private bool _filesStarted; // writer only

        // The writer (2026-12-04, sampled: string copies and file writes were ~7% of the logic task with debug logs on): one
        // chain of jobs on the thread pool, in order. The logic thread only takes the texts; files are written next to it.
        private readonly object _writerLock = new object();
        private System.Threading.Tasks.Task _writer = System.Threading.Tasks.Task.CompletedTask;

        private void Queue(Action job)
        {
            lock (_writerLock)
                _writer = _writer.ContinueWith(_ =>
                {
                    try { job(); }
                    catch (Exception ex) { Log.Error("Could not write recording to " + _dir, ex); }
                }, System.Threading.Tasks.TaskScheduler.Default);
        }

        private void Write()
        {
            // ticks.csv and dumps.csv only grow: write the new part and drop it from memory, so a session of hours
            // costs the same per write as the first minute.
            string ticks = _ticks.ToString();
            _ticks.Clear();
            var files = new List<KeyValuePair<string, string>>();
            if (SimRandom.Enabled)
            {
                files.Add(new KeyValuePair<string, string>("random-calls.csv", SimRandom.TakeTrace()));
                files.Add(new KeyValuePair<string, string>("rng-states.csv", SimRandom.TakeStateLog()));
                files.Add(new KeyValuePair<string, string>("physics.csv", PhysicsProbe.Take()));
                files.Add(new KeyValuePair<string, string>("bodies-first-step.csv", PhysicsProbe.TakeFirstBodies()));
                files.Add(new KeyValuePair<string, string>("bodies-detail.csv", PhysicsProbe.TakeDetail()));
                files.Add(new KeyValuePair<string, string>("inputs.csv", InputCapture.TakeRecorded()));
                if (_velocities.Length > 0) files.Add(new KeyValuePair<string, string>("velocities.csv", _velocities.ToString()));
                if (_hidden.Length > 0) files.Add(new KeyValuePair<string, string>("hidden.csv", _hidden.ToString()));
                if (EntityProbe.EntityId != 0)
                {
                    files.Add(new KeyValuePair<string, string>("entity-trace.csv", EntityProbe.Take()));
                    files.Add(new KeyValuePair<string, string>("entities-at-probe-start.csv", EntityProbe.TakeAllEntities()));
                }
            }
            Queue(() =>
            {
                Directory.CreateDirectory(_dir);
                string dumps = _dumps.ToString();
                _dumps.Clear();
                if (!_filesStarted)
                {
                    File.WriteAllText(Path.Combine(_dir, "ticks.csv"), ticks);
                    File.WriteAllText(Path.Combine(_dir, "dumps.csv"), dumps);
                    _filesStarted = true;
                }
                else
                {
                    File.AppendAllText(Path.Combine(_dir, "ticks.csv"), ticks);
                    File.AppendAllText(Path.Combine(_dir, "dumps.csv"), dumps);
                }
                foreach (var f in files) File.WriteAllText(Path.Combine(_dir, f.Key), f.Value);
            });
        }

        /// <summary>Waits until everything queued is on disk (end of a recording; before its files are read).</summary>
        public void Flush()
        {
            System.Threading.Tasks.Task w;
            lock (_writerLock) w = _writer;
            try { if (!w.Wait(30000)) Log.Error("Recorder: writing the recording took longer than 30 s"); } catch { }
        }

        public void Finish(string reason)
        {
            if (_finished) return;
            _finished = true;
            try
            {
                Write();
                Flush();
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
