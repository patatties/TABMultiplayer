using DXVision;
using HarmonyLib;
using ZX;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// The map drawer creates grass entities at level load according to the player's own graphics option
    /// (ZXGameConfiguration.GrassQuality: none for VeryLow, more for higher settings), and each one draws an entity ID
    /// and random numbers from the simulation's generators. Two players with a different grass setting therefore got
    /// different IDs for everything after the grass, and desynced from tick 30 (first game with a friend on two PCs,
    /// 2026-11-29: 17637 entities on the host, 11409 on the client). In deterministic mode everyone uses Medium.
    /// <see cref="TestOverride"/> lets a test give one window another setting (TestGrassQualityInstance2 in the ini).
    /// </summary>
    [HarmonyPatch(typeof(ZXGameConfiguration), nameof(ZXGameConfiguration.GrassQuality), MethodType.Getter)]
    internal static class GrassQuality
    {
        public const DXQuality4Type Multiplayer = DXQuality4Type.Medium;

        /// <summary>Test only: the "player's own" setting for this window, applied before the multiplayer rule.</summary>
        public static DXQuality4Type? TestOverride;

        /// <summary>Test only: off = show the desync the fix prevents.</summary>
        public static bool Enforce = true;

        [HarmonyPostfix]
        private static void Postfix(ref DXQuality4Type __result)
        {
            if (TestOverride.HasValue) __result = TestOverride.Value;
            if (Enforce && (DXGame.IsIADeterministic || DeterministicClock.Enabled)) __result = Multiplayer;
        }
    }
}
