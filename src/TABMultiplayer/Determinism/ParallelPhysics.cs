using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Speed (2026-12-01): the physics step's bookkeeping on all cores. The game's own step (DXPhysicWorld.UpdateDefaultTime)
    /// runs, in deterministic mode one by one (SequentialPhysics): every entity's StartUpdatePhysics, the native step, and
    /// then every moving body's OnNewPositionComputed, which copies the native position into the body and the entity.
    /// The last pass is done here in two parts: on all cores, everything a body does to itself (reads its native position
    /// and velocity, updates its own fields and its entity's LastPosition); then one by one in body order, only the
    /// entity's Position (that moves it between world-grid cells, where order matters), exactly as before.
    /// </summary>
    internal static class ParallelPhysics
    {
        private static readonly Action<DXEntity> StartUpdatePhysics =
            AccessTools.MethodDelegate<Action<DXEntity>>(AccessTools.Method(typeof(DXEntity), "StartUpdatePhysics"));
        private static readonly AccessTools.FieldRef<DXPostMethodManager> PostMethods =
            AccessTools.StaticFieldRefAccess<DXPostMethodManager>(AccessTools.Field(typeof(DXPhysicWorld), "PostMethods"));

        private static bool[] _moved = new bool[0];
        private static long _collisions, _separations;

        /// <summary>
        /// Research for "freezing" idle bodies (2026-12-02, option A): how many dynamic bodies are at rest, and how many of those
        /// touch no other body (no other body within the sum of the radii plus a margin). Profiler only, every 30 ticks.
        /// </summary>
        private static void CountRestingBodies(List<DXPhysicBody> bodies)
        {
            List<DXEntity>[,] grid = DeterministicClock.EntitiesAtCell();
            if (grid == null) return;
            int w = grid.GetLength(0), h = grid.GetLength(1);
            int dynamicCount = 0, resting = 0, isolated = 0, isolatedFar = 0;
            foreach (DXPhysicBody b in bodies)
            {
                DXEntity e = b.GameEntity;
                if (e == null || e.PhysicalType != DXBodyType.Dynamic || b.Handle == IntPtr.Zero) continue;
                dynamicCount++;
                PointF v = b.Velocity;
                if (v.X * v.X + v.Y * v.Y > 1e-6f) continue;
                resting++;
                float r = Math.Max(e.Width, e.Height) / 2f;
                bool touching = false, near = false;
                Point c = e.Cell;
                for (int x = c.X - 2; x <= c.X + 2 && !touching; x++)
                for (int y = c.Y - 2; y <= c.Y + 2 && !touching; y++)
                {
                    if (x < 0 || y < 0 || x >= w || y >= h) continue;
                    List<DXEntity> cell = grid[x, y];
                    if (cell == null) continue;
                    foreach (DXEntity o in cell)
                    {
                        if (o == null || o == e || o.Body == null || o.PhysicalType == DXBodyType.None) continue;
                        float dx = o.Position.X - e.Position.X, dy = o.Position.Y - e.Position.Y;
                        float reach = r + Math.Max(o.Width, o.Height) / 2f;
                        float d2 = dx * dx + dy * dy;
                        if (d2 < (reach + 0.25f) * (reach + 0.25f)) { touching = true; break; }
                        if (d2 < (reach + 2f) * (reach + 2f)) near = true;
                    }
                }
                if (!touching) { isolated++; if (!near) isolatedFar++; }
            }
            Profiler.Count("A: dynamic bodies (x30)", dynamicCount * 30L);
            Profiler.Count("A: at rest (x30)", resting * 30L);
            Profiler.Count("A: at rest, touching nothing (x30)", isolated * 30L);
            Profiler.Count("A: at rest, nothing within 2 cells (x30)", isolatedFar * 30L);
        }

        // Profiler only: how often the native step calls back into managed code.
        [HarmonyPatch(typeof(DXPhysicWorld), "OnBodyCollision")]
        private static class CollisionCountPatch
        {
            [HarmonyPrefix] private static void Prefix() { if (Profiler.Enabled) _collisions++; }
        }

        [HarmonyPatch(typeof(DXPhysicWorld), "OnBodySeparation")]
        private static class SeparationCountPatch
        {
            [HarmonyPrefix] private static void Prefix() { if (Profiler.Enabled) _separations++; }
        }

        [HarmonyPatch(typeof(DXPhysicWorld), nameof(DXPhysicWorld.UpdateDefaultTime))]
        private static class StepPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.Low)] // after SequentialPhysics' prefix (simulation scope)
            private static bool Prefix()
            {
                if (!ParallelZombies.Enabled || !DeterministicClock.Enabled || !DXGame.IsIADeterministic) return true;
                List<DXPhysicBody> bodies = DXPhysicWorld.Bodies;
                if (bodies == null || bodies.Count < 2048 || !DXPhysicWorld.Initialized || !DXPhysicWorld.Enabled) return true;
                try { Step(bodies); }
                catch (Exception ex) { Log.Error("ParallelPhysics: step failed", ex); }
                return false;
            }
        }

        /// <summary>ini TestParallelStartPhysics (default on): measurement switch for the zombie part below.</summary>
        public static bool ParallelStart = true;
        private static bool[] _serial = new bool[0];

        /// <summary>
        /// Every entity's StartUpdatePhysics (2026-12-02, speed). For a zombie that is only its CMovable.OnStartUpdatePhysics:
        /// it reads its own fields, its own sprite, the game time and the world grid (not changed here), and writes only its
        /// own CMovable fields and its own native body (velocity, force, mass: no shared state in the library; space
        /// sleeping is off). So zombies run on all cores; every other entity (trains, sensors, humans, ...) afterwards one
        /// by one in body order, as before. No zombie reads what another entity writes here, so the order does not matter.
        /// A zombie also listed under an old body (deleted, disposed after the step) gets that second call one by one.
        /// </summary>
        private static void StartUpdateAll(List<DXPhysicBody> bodies)
        {
            int n = bodies.Count;
            if (!ParallelStart)
            {
                for (int i = 0; i < n; i++)
                {
                    DXEntity e = bodies[i].GameEntity;
                    if (e != null) StartUpdatePhysics(e);
                }
                return;
            }
            if (_serial.Length < n) _serial = new bool[n * 2];
            bool[] serial = _serial;
            ParallelZombies.For(n, i =>
            {
                DXPhysicBody b = bodies[i];
                DXEntity e = b.GameEntity;
                // Only through its current body: a body deleted this step (DeleteBodySafe) stays in the list with the same
                // entity until after the step, and one zombie on two threads at once is a race (force read-modify-write).
                if (e is ZX.Entities.Zombie && e.Body == b && e.PhysicalType != DXBodyType.Sensor)
                {
                    serial[i] = false;
                    SequentialPhysics.EnterWorkerStep(); // simulation reads (SimSprite) on this thread too
                    try { StartUpdatePhysics(e); }
                    finally { SequentialPhysics.LeaveWorkerStep(); }
                }
                else serial[i] = e != null;
            });
            for (int i = 0; i < n; i++)
                if (serial[i]) StartUpdatePhysics(bodies[i].GameEntity);
        }

        private static void Step(List<DXPhysicBody> bodies)
        {
            long t0 = Stopwatch.GetTimestamp();
            long a0 = Profiler.Allocated;
            lock (DXPhysicWorld.Sync)
            {
                DXGame.Current.OnStartPhysics();
                long ts = Stopwatch.GetTimestamp();
                Profiler.AddAlloc("physics: OnStartPhysics", a0); long a1 = Profiler.Allocated;
                PhysicsSleep.Update(bodies); // far zombies at rest lose their body (queued: runs in the line below)
                long tq = Stopwatch.GetTimestamp();
                Profiler.AddAlloc("physics: sleep", a1); long a2 = Profiler.Allocated;
                PostMethods().ExecuteAll();
                long tu = Stopwatch.GetTimestamp();
                Profiler.AddAlloc("physics: queued body work", a2); long a3 = Profiler.Allocated;
                if (Profiler.Enabled) { Profiler.Add("physics: before: sleep bookkeeping", tq - ts); Profiler.Add("physics: before: queued body work", tu - tq); }
                StartUpdateAll(bodies);
                long t1 = Stopwatch.GetTimestamp();
                Profiler.AddAlloc("physics: StartUpdatePhysics", a3);
                if (Profiler.Enabled) Profiler.Add("physics: before the step (forces)", t1 - t0);
                if (Profiler.Enabled && DeterministicClock.Ticks % 30 == 0) CountRestingBodies(bodies);
                long nativeStart = Stopwatch.GetTimestamp();
                _collisions = 0; _separations = 0;
                DXPhysicWorld.Step(1.0 / 12.0);
                if (Profiler.Enabled)
                {
                    Profiler.Add("physics: native step (measured)", Stopwatch.GetTimestamp() - nativeStart);
                    Profiler.Count("collision callbacks", _collisions);
                    Profiler.Count("separation callbacks", _separations);
                }
                long a4 = Profiler.Allocated;
                DXGame.Current.OnFinishPhysics();
                Profiler.AddAlloc("physics: OnFinishPhysics", a4);
            }
            long t2 = Stopwatch.GetTimestamp();
            bool lockTaken = false;
            Monitor.Enter(DXGame.SyncLogic, ref lockTaken);
            try
            {
                DXPhysicWorld.TimeLastBodyPosition = DXPhysicWorld.TimeBodyPosition;
                DXPhysicWorld.TimeBodyPosition = DXGame.Current.GameTime;
                DXPhysicWorld.FactorTimeForInterpolation = 1.0 / (DXPhysicWorld.TimeBodyPosition - DXPhysicWorld.TimeLastBodyPosition);
                int n = bodies.Count;
                if (_moved.Length < n) _moved = new bool[n * 2];
                bool[] moved = _moved;
                ParallelZombies.For(n, i =>
                {
                    moved[i] = false;
                    DXPhysicBody b = bodies[i];
                    DXEntity e = b.GameEntity;
                    if (b.Handle == IntPtr.Zero || e == null || e.PhysicalType == DXBodyType.Static) return;
                    // The body's OnNewPositionComputed without the last line (designer branch: never in a game).
                    if (e.PhysicalType != DXBodyType.Dynamic) return;
                    PointF physic = b.PhysicPosition;
                    if (e.Position == physic && e.LastPosition == physic) return;
                    e.LastPosition = e.Position;
                    b.Velocity = b.PhysicVelocity;
                    b.LastPositionComputed = b.PositionComputed;
                    b.PositionComputed = physic;
                    if (DeterministicClock.StaysInCell(e, physic)) { e.Position = physic; return; } // own fields only (see there)
                    moved[i] = true;
                });
                long setStart = Stopwatch.GetTimestamp();
                for (int i = 0; i < n; i++)
                {
                    if (!moved[i]) continue;
                    DXPhysicBody b = bodies[i];
                    b.GameEntity.Position = b.PositionComputed;
                }
                if (Profiler.Enabled)
                {
                    int c = 0;
                    for (int i = 0; i < n; i++) if (moved[i]) c++;
                    Profiler.Add("physics: after the step: set one by one", Stopwatch.GetTimestamp() - setStart);
                    Profiler.Count("bodies moved", c);
                    Profiler.Count("bodies", n);
                }
            }
            finally
            {
                if (lockTaken) Monitor.Exit(DXGame.SyncLogic);
            }
            if (Profiler.Enabled && DXPhysicWorld.NUpdates % 120 == 119) OwnPhysics.LogStepProfile(DeterministicClock.Ticks);
            DXPhysicWorld.NUpdates++;
            DXPhysicWorld.Iteration++;
            if (Profiler.Enabled) Profiler.Add("physics: after the step (positions)", Stopwatch.GetTimestamp() - t2);
        }
    }
}

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Research (ini TestPhysicsIterations, 0 = the game's 10): the native solver's iteration count. The space is created
    /// once at program start (ZXGame calls DXPhysicWorld.Init), so this applies to the whole run. Fewer iterations: a cheaper
    /// step, softer contacts. Changes the simulation: every PC of a game must use the same value.
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(DXVision.DXPhysicWorld), nameof(DXVision.DXPhysicWorld.Init))]
    internal static class PhysicsIterationsPatch
    {
        [HarmonyLib.HarmonyPrefix]
        private static void Prefix(ref int iterations)
        {
            try
            {
                int wanted = Config.Load(ModEntry.Mod.ModPath).TestPhysicsIterations;
                if (wanted > 0 && wanted != iterations)
                {
                    Log.Info("Physics: solver iterations " + iterations + " -> " + wanted + " (TestPhysicsIterations)");
                    iterations = wanted;
                }
            }
            catch (System.Exception ex) { Log.Error("PhysicsIterationsPatch failed", ex); }
        }
    }
}

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// A fresh native physics space at every level load (2026-12-02). The game creates the space once at program start and
    /// at a level change only disposes the bodies, so the native library's inner state (its spatial tree, reused memory,
    /// contact cache) carried the history of earlier games. At a resync the PCs stop at different ticks, so that history
    /// differed, and after the reload the same bodies were solved in a slightly different order: a desync about 30 ticks
    /// later (found with physics sleep, which creates and removes many bodies). Now every PC starts each level with a new
    /// space, the same callbacks and the same solver iterations.
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(DXVision.DXPhysicWorld), nameof(DXVision.DXPhysicWorld.Clear))]
    internal static class FreshPhysicsSpacePatch
    {
        private static readonly System.Type Native = HarmonyLib.AccessTools.TypeByName("DXVision.DXPhysicsNative");

        [HarmonyLib.HarmonyPostfix]
        private static void Postfix()
        {
            try
            {
                if (!DXVision.DXPhysicWorld.Initialized || DXVision.DXPhysicWorld.Handle == System.IntPtr.Zero) return;
                if (DXVision.DXPhysicWorld.Bodies != null && DXVision.DXPhysicWorld.Bodies.Count > 0)
                {
                    Log.Info("Physics: " + DXVision.DXPhysicWorld.Bodies.Count + " body/bodies left after the clear; keeping the space");
                    return;
                }
                int iterations = 10;
                try { int wanted = Config.Load(ModEntry.Mod.ModPath).TestPhysicsIterations; if (wanted > 0) iterations = wanted; } catch { }
                object collision = HarmonyLib.AccessTools.Field(typeof(DXVision.DXPhysicWorld), "CollisionCallback").GetValue(null);
                object separation = HarmonyLib.AccessTools.Field(typeof(DXVision.DXPhysicWorld), "SeparationCallback").GetValue(null);
                // The library has no Space_Dispose (the import exists, the export not): the old space, empty now, stays (a few KB).
                var handle = (System.IntPtr)HarmonyLib.AccessTools.Method(Native, "Space_Create").Invoke(null, new object[] { 0f, 0f, iterations });
                DXVision.DXPhysicWorld.Handle = handle;
                HarmonyLib.AccessTools.Method(Native, "Space_SetCollisionCallback").Invoke(null, new[] { handle, collision });
                HarmonyLib.AccessTools.Method(Native, "Space_SetSeparationCallback").Invoke(null, new[] { handle, separation });
                Log.Info("Physics: a fresh native space for the next level (solver iterations " + iterations + "); library check: " + PhysicsTrapWatch.State());
            }
            catch (System.Exception ex) { Log.Error("Physics: could not make a fresh space", ex); }
        }
    }
}

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Research (2026-12-02, own physics build): the game's physics library has an anti-tamper check. At every Space_Create it
    /// checksums the running exe against DXPhysicsNative.cfg; on a mismatch (the mod loader's exe) it arms a trap that, after
    /// 900 + 300*k steps, runs steps with dt*0.1, dt*0.01 or a bad space pointer, chosen by the local clock's seconds. This
    /// logs the trap's state from the library's memory every 300 ticks (offsets from the static analysis of this one DLL).
    /// </summary>
    internal static class PhysicsTrapWatch
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern System.IntPtr GetModuleHandle(string name);

        public static string State()
        {
            if (OwnPhysics.Active) return "our own library (no trap)";
            System.IntPtr b = GetModuleHandle("DXPhysicsNative.dll");
            if (b == System.IntPtr.Zero) return "library not loaded";
            byte a = System.Runtime.InteropServices.Marshal.ReadByte(b, 0x3ae30), bb = System.Runtime.InteropServices.Marshal.ReadByte(b, 0x3ae31),
                 c = System.Runtime.InteropServices.Marshal.ReadByte(b, 0x3ae32);
            int steps = System.Runtime.InteropServices.Marshal.ReadInt32(b, 0x3ae18), threshold = System.Runtime.InteropServices.Marshal.ReadInt32(b, 0x39af0);
            return "trap A(dt*0.1)=" + a + " B(dt*0.01)=" + bb + " C(bad space)=" + c + ", steps " + steps + ", threshold " + threshold;
        }
    }
}
