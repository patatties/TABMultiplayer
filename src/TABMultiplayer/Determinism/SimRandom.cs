using System;
using System.Threading;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Deterministic randomness for the simulation (milestone 3b).
    ///
    /// Problem: DXRandom.Global is [ThreadStatic] and seeded from a time-based System.Random,
    /// and DXGuid.New() (entity IDs) uses a time-seeded System.Random. Both differ per run.
    ///
    /// Fix, only while DXGame.IsIADeterministic is on and only on the logic tick:
    /// hand out a shared DXRandom with a fixed seed instead, and derive new entity IDs from a
    /// second seeded generator. Calls from other threads (render, sound, UI) keep the original,
    /// non-deterministic generators so they don't consume simulation random numbers.
    ///
    /// "On the logic tick" = DXGame.UpdatingGameLogic is set and this thread holds DXGame.SyncLogic.
    /// Only the logic task does both: it takes SyncLogic for the whole tick (in deterministic mode
    /// entities update sequentially on that same thread).
    /// </summary>
    internal static class SimRandom
    {
        private static readonly AccessTools.FieldRef<bool> UpdatingGameLogic =
            AccessTools.StaticFieldRefAccess<bool>(AccessTools.Field(typeof(DXGame), "UpdatingGameLogic"));

        private static DXRandom _random;
        private static DXRandom _ids;
        private static DXRandom _scene;

        public static bool Enabled { get; private set; }
        public static long RandomCalls;
        public static long IdCalls;
        public static long SceneCalls;

        /// <summary>Replacement for reads of DXScene.GlobalRandom (wired in by SceneRandomPatcher).</summary>
        public static DXRandom SceneRandom()
        {
            if (!OnLogicTick) return DXScene.GlobalRandom;
            SceneCalls++;
            return _scene;
        }

        /// <summary>Call on level load. Both peers must use the same seed.</summary>
        public static void Reset(bool enabled, int seed)
        {
            Enabled = enabled;
            _random = new DXRandom(seed);
            _ids = new DXRandom(seed ^ 0x5bd1e995);
            _scene = new DXRandom(seed ^ 0x2545f491);
            Interlocked.Exchange(ref RandomCalls, 0);
            Interlocked.Exchange(ref IdCalls, 0);
            Interlocked.Exchange(ref SceneCalls, 0);
        }

        private static bool OnLogicTick =>
            Enabled && DXGame.IsIADeterministic && UpdatingGameLogic() && Monitor.IsEntered(DXGame.SyncLogic);

        [HarmonyPatch(typeof(DXRandom), nameof(DXRandom.Global), MethodType.Getter)]
        private static class GlobalPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(ref DXRandom __result)
            {
                if (!OnLogicTick) return true;
                RandomCalls++;
                __result = _random;
                return false;
            }
        }

        [HarmonyPatch(typeof(DXGuid), nameof(DXGuid.New))]
        private static class GuidPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(ref ulong __result)
            {
                if (!OnLogicTick) return true;
                IdCalls++;
                ulong id;
                do
                {
                    id = ((ulong)(uint)_ids.Next() << 32) | (uint)_ids.Next();
                } while (id == 0);
                __result = id;
                return false;
            }
        }
    }
}
