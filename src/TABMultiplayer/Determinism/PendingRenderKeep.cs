using System.Collections.Concurrent;
using System.Collections.Generic;
using DXVision;
using HarmonyLib;
using ZX.Components;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Some scene objects are drawn only in frames where their entity's scene update switched them on again
    /// (DefaultValueForSkipRenderingInNextFrame = true: the scene switches them off after every drawn frame): the floor under
    /// buildings, selection circles and highlights, shadows, custom masks. Drawing-only frames (DecoupledDrawing) skip the entity scene
    /// update, so these flickered off in every other frame (user, 2026-12-02: tiles around the command center blinking).
    /// The objects switched on in the last real frame are remembered and switched on again before each drawing-only frame.
    /// Display only: the flag is read only by the renderer.
    /// </summary>
    internal static class PendingRenderKeep
    {
        private static ConcurrentQueue<DXObject> _on = new ConcurrentQueue<DXObject>();

        private static void Keep(DXObject o)
        {
            if (o != null && !o.SkipRenderingInNextFrame && o.DefaultValueForSkipRenderingInNextFrame) _on.Enqueue(o);
        }

        /// <summary>At the start of a real frame: the scene update that follows records afresh.</summary>
        internal static void NewRealFrame()
        {
            if (!_on.IsEmpty) _on = new ConcurrentQueue<DXObject>();
        }

        /// <summary>Before a drawing-only frame is drawn.</summary>
        internal static void SwitchOnAgain()
        {
            foreach (DXObject o in _on) o.SkipRenderingInNextFrame = false;
        }

        private static bool Recording => DeterministicClock.DecoupledDrawing;

        [HarmonyPatch(typeof(CFloorUndeBuilding), nameof(CFloorUndeBuilding.Entity_EventOnUpdateSceneObjectParallel))]
        private static class FloorPatch
        {
            [HarmonyPostfix]
            private static void Postfix(CFloorUndeBuilding __instance) { if (Recording) Keep(__instance._OFloor); }
        }

        [HarmonyPatch(typeof(CSelectable), nameof(CSelectable.OnUpdateSceneObjectParallel))]
        private static class SelectablePatch
        {
            [HarmonyPostfix]
            private static void Postfix(CSelectable __instance)
            {
                if (!Recording) return;
                Keep(__instance._OSelector);
                Keep(__instance._OIluminator);
            }
        }

        [HarmonyPatch]
        private static class ShadowPatch
        {
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(CShadow), nameof(CShadow.Entity_EventOnUpdateSceneObjectParallelStatic));
                yield return AccessTools.Method(typeof(CShadow), nameof(CShadow.Entity_EventOnUpdateSceneObjectParallelDynamic));
            }

            [HarmonyPostfix]
            private static void Postfix(CShadow __instance) { if (Recording) Keep(__instance._OShadow); }
        }

        [HarmonyPatch(typeof(CShadowOnClip), nameof(CShadowOnClip.Entity_EventOnUpdateSceneObjectParallelStatic))]
        private static class ShadowOnClipPatch
        {
            [HarmonyPostfix]
            private static void Postfix(CShadowOnClip __instance)
            {
                if (!Recording) return;
                List<DXObject> shadows = __instance._OShadows;
                for (int i = 0; i < shadows.Count; i++) Keep(shadows[i]);
            }
        }

        [HarmonyPatch(typeof(CCustomMask), nameof(CCustomMask.Entity_EventOnUpdateSceneObjectParallel))]
        private static class MaskPatch
        {
            [HarmonyPostfix]
            private static void Postfix(CCustomMask __instance)
            {
                if (!Recording) return;
                List<DXObject> cells = __instance._OCells;
                if (cells == null) return;
                for (int i = 0; i < cells.Count; i++) Keep(cells[i]);
            }
        }
    }
}
