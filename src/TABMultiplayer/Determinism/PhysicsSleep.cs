using System;
using System.Collections.Generic;
using DXVision;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// "Far zombies" (host's choice; research for 30 ticks/s, 2026-12-02): zombies at rest far from every player lose their
    /// physics body until they move again. The native step's cost grows with the number of dynamic bodies (~22 ms for
    /// ~55,000 on a 512 nightmare map), not with their contacts; switching a body to static or kinematic crashed the native
    /// library, a collision mask saved nothing. Without a body a zombie is like a unit inside a building (the game deletes
    /// and re-creates bodies there itself: DeleteBodySafe / CreateBody). A zombie with no movement target that has not
    /// moved and has been far (ParallelZombies.IsFar: more than 32 cells from every player's unit or building) for 30
    /// ticks sleeps; it gets a new body (at its position, standing) as soon as it gets a movement target or is no longer
    /// far. While asleep: other bodies pass through it and physics searches do not find it (only far from the players).
    /// Decided at the start of the physics step, in body-list / sleep-list order: the same on every PC.
    /// </summary>
    internal static class PhysicsSleep
    {
        private const int RestTicks = 30;
        private static Dictionary<DXEntity, int> Resting = new Dictionary<DXEntity, int>();
        private static Dictionary<DXEntity, int> _restingNext = new Dictionary<DXEntity, int>();
        private static bool[] _stay = new bool[0];
        private static readonly List<DXEntity> Sleepers = new List<DXEntity>();
        private static readonly HashSet<DXEntity> SleeperSet = new HashSet<DXEntity>(); // lookups only
        private static bool[] _candidate = new bool[0];
        private static long _wakes, _sleeps, _logWakes, _logSleeps;

        public static bool Active => ParallelZombies.PerformanceMode && Enabled;
        /// <summary>ini TestPhysicsSleep (default on): measurement switch.</summary>
        public static bool Enabled = true;

        /// <summary>Game start (statics survive a level load).</summary>
        public static void Reset()
        {
            Resting.Clear();
            _restingNext.Clear();
            Sleepers.Clear();
            SleeperSet.Clear();
            _wakes = _sleeps = _logWakes = _logSleeps = 0;
        }

        public static bool IsAsleep(DXEntity e) => SleeperSet.Count > 0 && SleeperSet.Contains(e);

        /// <summary>Start of the physics step, before its queued body work runs (so new bodies take part in this step).</summary>
        public static void Update(List<DXPhysicBody> bodies)
        {
            if (!Active) return;
            // Wake first, in sleep-list order.
            if (Sleepers.Count > 0)
            {
                int ns = Sleepers.Count;
                if (_stay.Length < ns) _stay = new bool[ns * 2];
                bool[] stayFlags = _stay;
                List<DXEntity> sleepers = Sleepers;
                ParallelZombies.For(ns, i => // reads only
                {
                    DXEntity s = sleepers[i];
                    stayFlags[i] = s != null && !s.Disposed && s.InScene && s.Body == null && s is Zombie z
                                   && z.get_CMovable() is CMovable m && !m.TargetPosition.HasValue
                                   && ParallelZombies.IsFar(z) && z.get_CLife()?.IsAlive != false;
                });
                int kept = 0;
                for (int i = 0; i < ns; i++)
                {
                    DXEntity e = Sleepers[i];
                    if (stayFlags[i]) { Sleepers[kept++] = e; continue; }
                    SleeperSet.Remove(e);
                    bool gone = e == null || e.Disposed || !e.InScene;
                    if (gone || e.Body != null) continue;
                    e.CreateBody(); // queued on the physics world: runs right after this, in this order
                    _wakes++;
                }
                Sleepers.RemoveRange(kept, Sleepers.Count - kept);
            }
            // Then who falls asleep, in body-list order.
            int n = bodies.Count;
            if (_candidate.Length < n) _candidate = new bool[n * 2];
            bool[] cand = _candidate;
            ParallelZombies.For(n, i =>
            {
                cand[i] = false;
                DXPhysicBody b = bodies[i];
                if (b.Handle == IntPtr.Zero || !(b.GameEntity is Zombie z) || z.PhysicalType != DXBodyType.Dynamic || z.Disposed) return;
                CMovable m = z.get_CMovable();
                if (m == null || m.TargetPosition.HasValue || !ParallelZombies.IsFar(z)) return;
                if (z.get_CLife()?.IsAlive == false) return;
                System.Drawing.PointF v = b.Velocity;
                cand[i] = v.X * v.X + v.Y * v.Y <= 1e-6f;
            });
            // Rest counts carry over only for zombies that are still candidates: a fresh map each step, no lookup per body.
            Dictionary<DXEntity, int> next = _restingNext;
            next.Clear();
            for (int i = 0; i < n; i++)
            {
                if (!cand[i]) continue;
                DXEntity e = bodies[i].GameEntity;
                if (e == null) continue;
                Resting.TryGetValue(e, out int ticks);
                if (++ticks < RestTicks) { next[e] = ticks; continue; }
                e.DeleteBodySafe(); // Body = null now, the native body is disposed by the queue right after this
                Sleepers.Add(e);
                SleeperSet.Add(e);
                _sleeps++;
            }
            _restingNext = Resting;
            Resting = next;
            if (SimRandom.ProbeFrom > 0 && SimRandom.InProbeWindow((int)DeterministicClock.Ticks, 100000))
            {
                // Diagnostic (probe window): the sleep state, to compare two PCs.
                ulong h = 1469598103934665603UL, hr = h;
                unchecked
                {
                    foreach (DXEntity s in Sleepers) { h ^= s?.ID ?? 0; h *= 1099511628211UL; }
                    var rest = new List<KeyValuePair<ulong, int>>();
                    foreach (var kv in Resting) rest.Add(new KeyValuePair<ulong, int>(kv.Key.ID, kv.Value));
                    rest.Sort((a, b) => a.Key.CompareTo(b.Key));
                    foreach (var kv in rest) { hr ^= kv.Key ^ (ulong)kv.Value; hr *= 1099511628211UL; }
                }
                Log.Info("PhysicsSleep probe tick " + DeterministicClock.Ticks + ": " + Sleepers.Count + " asleep #" + h.ToString("x16") + ", "
                         + Resting.Count + " resting #" + hr.ToString("x16") + ", slept " + _sleeps + ", woke " + _wakes + ", bodies " + n);
            }
            _logSleeps += _sleeps; _logWakes += _wakes;
            if (Profiler.Enabled)
            {
                Profiler.Count("sleep: asleep", Sleepers.Count);
                Profiler.Count("sleep: fell asleep", _sleeps);
                Profiler.Count("sleep: woke", _wakes);
            }
            if (DeterministicClock.Ticks % 300 == 0)
            {
                Log.Info("PhysicsSleep: tick " + DeterministicClock.Ticks + ", " + Sleepers.Count + " zombie(s) without a body, "
                         + _logSleeps + " fell asleep and " + _logWakes + " woke in the last 300 ticks");
                _logSleeps = _logWakes = 0;
            }
            _sleeps = _wakes = 0;
        }
    }
}
