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

        private static void Step(List<DXPhysicBody> bodies)
        {
            long t0 = Stopwatch.GetTimestamp();
            lock (DXPhysicWorld.Sync)
            {
                DXGame.Current.OnStartPhysics();
                PostMethods().ExecuteAll();
                for (int i = 0; i < bodies.Count; i++)
                {
                    DXEntity e = bodies[i].GameEntity;
                    if (e != null) StartUpdatePhysics(e);
                }
                long t1 = Stopwatch.GetTimestamp();
                if (Profiler.Enabled) Profiler.Add("physics: before the step (forces)", t1 - t0);
                long nativeStart = Stopwatch.GetTimestamp();
                _collisions = 0; _separations = 0;
                DXPhysicWorld.Step(1.0 / 12.0);
                if (Profiler.Enabled)
                {
                    Profiler.Add("physics: native step (measured)", Stopwatch.GetTimestamp() - nativeStart);
                    Profiler.Count("collision callbacks", _collisions);
                    Profiler.Count("separation callbacks", _separations);
                }
                DXGame.Current.OnFinishPhysics();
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
            DXPhysicWorld.NUpdates++;
            DXPhysicWorld.Iteration++;
            if (Profiler.Enabled) Profiler.Add("physics: after the step (positions)", Stopwatch.GetTimestamp() - t2);
        }
    }
}
