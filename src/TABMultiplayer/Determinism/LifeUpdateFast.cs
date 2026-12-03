using System.Threading;
using HarmonyLib;
using ZX;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Speed (2026-12-03, found with StackSampler's heap mode): CLife.Entity_EventOnUpdate runs every update of every unit
    /// and zombie, and its lambda for the damage vibration captures a local, so the compiler creates that closure object
    /// at the start of the method, on every call: 77% of all young objects on a 512 nightmare map (~1 MB per tick, a gen0
    /// GC every few ticks). Most calls do nothing at all: no terrain check (every 30th), no regeneration (every 60th), no
    /// pending life change and no death to process. Exactly those calls are skipped here; every other call runs the
    /// game's method as before. Only reads, so the result is the same.
    /// </summary>
    [HarmonyPatch(typeof(CLife), nameof(CLife.Entity_EventOnUpdate))]
    internal static class LifeUpdateFast
    {
        /// <summary>ini TestLifeUpdateFast (default on): measurement switch.</summary>
        public static bool Enabled = true;

        [HarmonyPrefix]
        private static bool Prefix(CLife __instance)
        {
            if (!Enabled) return true;
            if (Volatile.Read(ref __instance._LifeOffset) != 0) return true;
            if (__instance.IsIAFrameModule(30) || __instance.IsIAFrameModule(60)) return true;
            if (!__instance.IsAlive && !__instance.DeathProccessed) return true; // a death to process
            if (ZXGame.CinematicMode && __instance.Entity is CommandCenter) return true;
            return false; // the game's method would do nothing
        }
    }
}
