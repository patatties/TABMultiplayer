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
        /// <summary>Physics steps a far zombie must be at rest before it loses its body (ini TestSleepRestSteps; default 30).</summary>
        public static int RestTicks = 30;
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

        /// <summary>Live desync correction: how many steps this zombie has been resting (0 = not counted).</summary>
        internal static int RestOf(DXEntity e) => e != null && Resting.TryGetValue(e, out int n) ? n : 0;

        /// <summary>Live desync correction (main thread, between ticks): set the rest count to the host's (lookups only, order-free).</summary>
        internal static void SetRest(DXEntity e, int n)
        {
            if (e == null) return;
            if (n <= 0) Resting.Remove(e);
            else Resting[e] = n;
        }

        /// <summary>
        /// Part of "Far zombies" since 2026-12-03 (user's choice; ini TestFarZombiesNoBody, default on): far zombies have no body at all,
        /// also while they walk (30 ticks after they became far); they get it back when they are no longer far. A walking
        /// one moves without physics (StepBodiless, every tick): straight to its next path cell at the speed physics gives
        /// it, through other zombies. Measured cost it avoids: the bodies of far walking zombies in the native step, and
        /// the delete/create of a body each time a far zombie starts or stops walking (~10% of the main thread).
        /// </summary>
        public static bool NoBodyWhenFar = true;
        private static long _bodilessSteps;

        /// <summary>A far zombie's step of this tick: 0 = none, 1 = applied in the parallel pass (stays in its cell), 2 = apply in list order.</summary>
        private struct Step { public System.Drawing.PointF From, To; public float Angle; public byte Kind; }
        private static Step[] _steps = new Step[0];
        /// <summary>ini TestBodilessSerial (measurement switch): every step one by one on the logic thread, as before 2026-12-04.</summary>
        public static bool BodilessSerial;

        /// <summary>
        /// Logic thread, after the zombie phase: one step for every far zombie without a body that has a target. Speed
        /// (2026-12-04, sampled: ~29% of the logic task, ~51,000 far zombies one by one): each step is computed on all cores,
        /// reading only the zombie's own state (path, speed, position). A step that stays in the zombie's grid cell writes
        /// only its own fields (DXEntity.Position then leaves the grid alone), so it is applied right there. A step into
        /// another cell changes the grid's cell lists, so those are applied afterwards on this thread in sleep-list order,
        /// exactly as before. No step reads another zombie, so the result equals the one-by-one loop.
        /// </summary>
        public static void StepBodiless()
        {
            if (!NoBodyWhenFar || !Active || Sleepers.Count == 0) return;
            int n = Sleepers.Count;
            if (_steps.Length < n) _steps = new Step[n * 2];
            Step[] steps = _steps;
            List<DXEntity> sleepers = Sleepers;
            bool applyInPlace = !BodilessSerial && !AngleWatch.PatchWanted; // the angle diagnostics write a shared log
            if (BodilessSerial) for (int i = 0; i < n; i++) ComputeStep(sleepers[i], ref steps[i], false);
            else ParallelZombies.For(n, i => ComputeStep(sleepers[i], ref steps[i], applyInPlace));
            long moved = 0;
            for (int i = 0; i < n; i++)
            {
                if (steps[i].Kind == 0) continue;
                moved++;
                if (steps[i].Kind == 2) Apply((Zombie)sleepers[i], ref steps[i]);
            }
            _bodilessSteps += moved;
        }

        private static void ComputeStep(DXEntity e, ref Step s, bool applyInPlace)
        {
            s.Kind = 0;
            if (!(e is Zombie z) || z.Disposed || z.Body != null) return;
            CMovable m = z.get_CMovable();
            if (m == null || !m.TargetPosition.HasValue || m.IsJumping) return;
            System.Drawing.Point? next = m.get_NextCell();
            System.Drawing.PointF dest = next.HasValue ? m.GetPositionWithPathfindingMargin(next.Value) : m.TargetPosition.Value;
            System.Drawing.PointF pos = z.Position;
            float dx = dest.X - pos.X, dy = dest.Y - pos.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            float step = m._CurrentSpeed * 1.3f / 30f; // physics drives a walker at 1.3 x its speed (CMovable.MoveTo)
            System.Drawing.PointF np;
            if (len <= step)
            {
                np = dest;
                if (next.HasValue) m._RemoveFirstPathCell = true; // as MoveTo does when it reaches a path cell (own field)
            }
            else np = new System.Drawing.PointF(pos.X + dx / len * step, pos.Y + dy / len * step);
            if (np == pos) return;
            s.From = pos;
            s.To = np;
            s.Angle = z.AngleToLookAt(np);
            if (applyInPlace && z.IsOneCellSize && DXWorldGrid.CellFromPoint(np) == z.Cell) { Apply(z, ref s); s.Kind = 1; }
            else s.Kind = 2;
        }

        private static void Apply(Zombie z, ref Step s)
        {
            z.LastPosition = s.From;
            z.get_CMovable().TargetAngle = s.Angle;
            z.Position = s.To; // another cell: moves it in the grid's cell lists (one by one, in list order)
        }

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
                                   && z.get_CMovable() is CMovable m && (NoBodyWhenFar || !m.TargetPosition.HasValue)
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
                if (m == null || !ParallelZombies.IsFar(z)) return;
                if (NoBodyWhenFar) { cand[i] = !m.IsJumping && z.get_CLife()?.IsAlive != false; return; } // far: no body, also while walking
                if (m.TargetPosition.HasValue) return;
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
                         + _logSleeps + " fell asleep and " + _logWakes + " woke in the last 300 ticks" + (NoBodyWhenFar ? ", " + _bodilessSteps + " steps walked without a body" : ""));
                _bodilessSteps = 0;
                _logSleeps = _logWakes = 0;
            }
            _sleeps = _wakes = 0;
        }
    }
}
