using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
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

        // ---- culling in drawing-only frames ----
        // The engine marks every entity's scene object "skip" or "draw" in SetCamera (CheckSceneObjectVisibility); the renderer
        // uses the mark up once. Drawing-only frames skip SetCamera, so from their second frame on all ~130,000 scene objects
        // of a big map went through the renderer (~20 ms per frame on a 512 nightmare map). The positions of the last real
        // frame are kept here, and every drawing-only frame marks the objects again against the current camera (so units at
        // the edge appear while scrolling). Display only: the mark is read only by the renderer.
        private static DXObject[] _objects = new DXObject[0];
        private static float[] _sx = new float[0], _sy = new float[0], _r = new float[0];
        private static int _count;
        private static readonly AccessTools.FieldRef<DXGame, List<DXEntity>> EntitiesRef = AccessTools.FieldRefAccess<DXGame, List<DXEntity>>("_Entities");
        private static readonly Func<DXEntity, int> CheckMode = MakeModeGetter();

        private static Func<DXEntity, int> MakeModeGetter()
        {
            var field = AccessTools.Field(typeof(DXEntity), "_VisibilityCheckMode");
            var dm = new System.Reflection.Emit.DynamicMethod("TABMP_VisibilityMode", typeof(int), new[] { typeof(DXEntity) }, typeof(DXEntity), true);
            var il = dm.GetILGenerator();
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
            il.Emit(System.Reflection.Emit.OpCodes.Ldfld, field);
            il.Emit(System.Reflection.Emit.OpCodes.Ret);
            return (Func<DXEntity, int>)dm.CreateDelegate(typeof(Func<DXEntity, int>));
        }

        /// <summary>Real frame, right before the logic starts (main thread, logic idle): where every culled entity is.</summary>
        [HarmonyPatch(typeof(DXGame), "UpdateGameLogic")]
        private static class SnapshotPatch
        {
            [HarmonyPrefix]
            private static void Prefix(DXGame __instance)
            {
                if (!Recording || !CullEnabled || DeterministicClock.PendingFrame) return;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try { Snapshot(__instance); }
                catch (Exception ex) { _count = 0; Log.Error("PendingRenderKeep: snapshot failed", ex); }
                FramePacing.Snap(sw.Elapsed.TotalMilliseconds);
            }
        }

        private static void Snapshot(DXGame game)
        {
            List<DXEntity> list = EntitiesRef(game);
            int n = list.Count;
            if (_objects.Length < n)
            {
                int size = n + n / 4 + 64;
                _objects = new DXObject[size]; _sx = new float[size]; _sy = new float[size]; _r = new float[size];
            }
            float half = DXWorldGrid.NCellsDiv2F;
            System.Threading.Tasks.Parallel.For(0, n, i =>
            {
                DXEntity e = list[i];
                DXObject o = e?.SceneObject;
                int mode = e == null ? 0 : CheckMode(e);
                if (o == null || (mode != 1 && mode != 2)) { _objects[i] = null; return; } // Fast or Slow only, as the engine
                PointF p = e.Position;
                SizeF s = e.Size;
                _objects[i] = o;
                _sx[i] = (p.X - p.Y) * 0.70710677f + half;
                _sy[i] = (p.X + p.Y) * 0.5f;
                _r[i] = Math.Max(s.Width, s.Height) + 6f; // generous: the engine's cell test adds 5 cells
            });
            _count = n;
        }

        /// <summary>Drawing-only frame, after the camera moved: mark off-screen entities "skip" again.</summary>
        internal static void Cull()
        {
            int n = _count;
            if (!CullEnabled || n == 0 || DXScene.Current == null) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { CullAll(n); }
            finally { FramePacing.Cull(sw.Elapsed.TotalMilliseconds); }
        }

        /// <summary>ini TestPendingCull (default on): the culling of drawing-only frames, switchable for measurements.</summary>
        public static bool CullEnabled = true;

        private static void CullAll(int n)
        {
            RectangleF cam = DXScene.Current.CameraArea;
            float left = cam.X - 1f, top = cam.Y - 1f, right = cam.Right + 2f, bottom = cam.Bottom + 2f;
            System.Threading.Tasks.Parallel.For(0, (n + 4095) / 4096, chunk =>
            {
                int end = Math.Min(n, (chunk + 1) * 4096);
                for (int i = chunk * 4096; i < end; i++)
                {
                    DXObject o = _objects[i];
                    if (o == null) continue;
                    float r = _r[i], x = _sx[i], y = _sy[i];
                    o.SkipRenderingInNextFrame = left - r > x || right + r < x || top - r > y || bottom + r < y;
                }
            });
        }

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
