using System;
using DXVision;
using HarmonyLib;
using ZX;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// After LoadLevel, ZXSystem_GameLevel.ShowScene calls DXScene.Init on the main thread. That is where every level
    /// entity joins the game (DXGame.AddEntityToList) and runs OnSceneAdded: components draw random numbers and create
    /// entities there (CInfected and CInfectionNest create their smoke). This ran outside the seeded scope, so each
    /// player drew from their own generators: the restore desync of 2026-11-30 (a loaded save differed from tick 1 in
    /// a few zombies' IDs, templates and positions, 2 of 6 runs). Now the scene init of the first ShowScene after a
    /// level load is simulation code, like LoadLevel itself. Not the minimap (it renders the level into its own scene
    /// from a post method, at a moment that differs per player) and not later ShowScene calls.
    /// </summary>
    internal static class SceneInitScope
    {
        private static bool _armed; // set by LoadLevel, used by the next ShowScene
        [ThreadStatic] private static bool _inShowScene;

        /// <summary>LoadLevel postfix: the next ShowScene initialises this level's scene.</summary>
        public static void ArmAfterLoad() => _armed = true;

        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.ShowScene))]
        private static class ShowScenePatch
        {
            [HarmonyPrefix]
            private static void Prefix(out bool __state)
            {
                __state = _armed && SimRandom.Enabled && DXGame.IsIADeterministic;
                _armed = false;
                if (__state) _inShowScene = true;
            }

            [HarmonyFinalizer]
            private static void Finalizer(bool __state)
            {
                if (__state) _inShowScene = false;
            }
        }

        [HarmonyPatch(typeof(DXScene), nameof(DXScene.Init), new[] { typeof(IDXRenderer), typeof(DXObject) })]
        private static class SceneInitPatch
        {
            [HarmonyPrefix]
            private static void Prefix(out bool __state)
            {
                __state = _inShowScene;
                if (!__state) return;
                SimRandom.EnterLevelLoad(); // seeded random and IDs, sequential loops
                Log.Info("SceneInitScope: scene init of the loaded level runs as simulation code");
            }

            [HarmonyFinalizer]
            private static void Finalizer(bool __state)
            {
                if (__state) SimRandom.ExitLevelLoad();
            }
        }
    }
}
