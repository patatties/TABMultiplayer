using System;
using System.Collections.Generic;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Round 6: deterministic physics step.
    ///
    /// DXPhysicWorld.UpdateDefaultTime runs DXEntity.StartUpdatePhysics and DXPhysicBody.OnNewPositionComputed
    /// for all bodies in DXHelper_Task.For (parallel). OnNewPositionComputed sets DXEntity.Position, which
    /// moves the entity between DXWorldGrid cell lists, so the order inside those lists (used by neighbour and
    /// target queries) depends on thread timing. Here, while the physics step runs in deterministic mode,
    /// every DXHelper_Task.For runs sequentially on the calling thread, and the step counts as "simulation"
    /// for SimRandom (seeded random numbers and IDs).
    /// </summary>
    internal static class SequentialPhysics
    {
        [ThreadStatic] private static int _depth;

        public static bool InPhysicsStep => _depth > 0;

        /// <summary>
        /// Worker threads that run game code of the physics step (ParallelPhysics.StartUpdateAll): without this they are not
        /// "in the simulation" (thread-static), and simulation reads such as SimSprite fall back to presentation values that
        /// differ per PC (desync at tick 69 in the fuzz test, 2026-12-02).
        /// </summary>
        public static void EnterWorkerStep() => _depth++;
        public static void LeaveWorkerStep() { if (_depth > 0) _depth--; }

        private static bool Active => DeterministicClock.Enabled && DXGame.IsIADeterministic;

        private static readonly AccessTools.FieldRef<bool> UpdatingGameLogic =
            AccessTools.StaticFieldRefAccess<bool>(AccessTools.Field(typeof(DXGame), "UpdatingGameLogic"));

        /// <summary>Physics step, or game code running inside the logic tick (e.g. CCustomMask uses For).</summary>
        private static bool Sequential =>
            InPhysicsStep
            || (Active && UpdatingGameLogic() && System.Threading.Monitor.IsEntered(DXGame.SyncLogic))
            || (DXGame.IsIADeterministic && SimRandom.InLevelLoad); // level load: keep work (and its random) on one thread

        private static readonly AccessTools.FieldRef<DXPhysicBody, int> BodyIndex =
            AccessTools.FieldRefAccess<DXPhysicBody, int>("_Index");

        /// <summary>Sort DXPhysicWorld.Bodies by entity ID (it is filled in load order) and fix the _Index hints.</summary>
        public static int SortBodies()
        {
            List<DXPhysicBody> bodies = DXPhysicWorld.Bodies;
            if (bodies == null) return 0;
            lock (DXPhysicWorld.Sync)
            {
                bodies.Sort((a, b) => (a?.GameEntity?.ID ?? 0).CompareTo(b?.GameEntity?.ID ?? 0));
                for (int i = 0; i < bodies.Count; i++)
                {
                    if (bodies[i] != null) BodyIndex(bodies[i]) = i;
                }
            }
            return bodies.Count;
        }

        [HarmonyPatch(typeof(DXPhysicWorld), nameof(DXPhysicWorld.UpdateDefaultTime))]
        private static class StepPatch
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                if (!Active) return;
                _depth++;
                SimRandom.UseSharedBehaviourRandom(); // physics callbacks may run behaviour code too
            }

            [HarmonyFinalizer]
            private static void Finalizer()
            {
                if (_depth > 0) _depth--;
            }
        }

        // DXHelper_Task keeps its work items in a [ThreadStatic] pool. A For started on a thread that is itself
        // inside a parallel For (e.g. from its own chunk) re-rents the same items while pool threads still use
        // them (seen as a NullReferenceException in ExecuteWorkItem). Nested calls therefore run sequentially.
        [ThreadStatic] private static int _forNesting;

        private static bool RunInline => Sequential || _forNesting > 0;

        /// <summary>A worker of our own parallel phase (ParallelZombies): the game's parallel helpers run inline on it.</summary>
        public static void EnterNested() => _forNesting++;

        public static void LeaveNested() { if (_forNesting > 0) _forNesting--; }

        private static void Leave(bool entered)
        {
            if (entered) _forNesting--;
        }

        [HarmonyPatch(typeof(DXHelper_Task), nameof(DXHelper_Task.For),
            new[] { typeof(int), typeof(int), typeof(Action<int>), typeof(int), typeof(int) })]
        private static class For1
        {
            [HarmonyPrefix]
            private static bool Prefix(int startInclusive, int endExlusive, Action<int> action, out bool __state)
            {
                __state = false;
                if (!RunInline) { _forNesting++; __state = true; return true; }
                for (int i = startInclusive; i < endExlusive; i++) action(i);
                return false;
            }

            [HarmonyFinalizer]
            private static void Finalizer(bool __state) => Leave(__state);
        }

        [HarmonyPatch(typeof(DXHelper_Task), nameof(DXHelper_Task.For),
            new[] { typeof(int), typeof(int), typeof(Action<int, int>), typeof(int), typeof(int) })]
        private static class For2
        {
            [HarmonyPrefix]
            private static bool Prefix(int startInclusive, int endExlusive, Action<int, int> action, out bool __state)
            {
                __state = false;
                if (!RunInline) { _forNesting++; __state = true; return true; }
                if (endExlusive > startInclusive) action(startInclusive, endExlusive);
                return false;
            }

            [HarmonyFinalizer]
            private static void Finalizer(bool __state) => Leave(__state);
        }

        [HarmonyPatch(typeof(DXHelper_Task), nameof(DXHelper_Task.For),
            new[] { typeof(int), typeof(int), typeof(Action<int, int, int>), typeof(int), typeof(int) })]
        private static class For3
        {
            [HarmonyPrefix]
            private static bool Prefix(int startInclusive, int endExlusive, Action<int, int, int> action, out bool __state)
            {
                __state = false;
                if (!RunInline) { _forNesting++; __state = true; return true; }
                if (endExlusive > startInclusive) action(startInclusive, endExlusive, 0); // thread slot 0
                return false;
            }

            [HarmonyFinalizer]
            private static void Finalizer(bool __state) => Leave(__state);
        }
    }
}