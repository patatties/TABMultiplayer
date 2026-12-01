using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Reflection.Emit;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// The render update of an entity that is on screen (DXEntity.UpdateSceneObjectParallel) sets
    /// Position = Body.InterpolatedPosition. The Position setter also moves the entity between DXWorldGrid cell lists
    /// when it crosses a cell border, so on one player's screen a unit changed cell a frame earlier and landed at a
    /// different place in that cell's list. Target searches walk those lists, and on a tie the first entity wins:
    /// a Titan picked a different zombie on the host (camera on the units) than on the client (2026-11-29).
    /// And DXGame.SetCamera runs that render update right before UpdateGameLogic, so the tick itself also saw the
    /// render's position for on-screen units only.
    ///
    /// In deterministic mode the render's write becomes display-only:
    ///  - it writes the private _Position field directly (no grid/cell update) and remembers the simulation value;
    ///  - right before UpdateGameLogic every remembered value is put back.
    /// So units are drawn smoothly (as in vanilla), while the simulation and the grid only ever see the position the
    /// clock set (DeterministicClock.InterpolateAllPositions), the same on every machine.
    /// (Dropping the write altogether was deterministic too, but units then jittered along their path.)
    /// </summary>
    [HarmonyPatch(typeof(DXEntity), "UpdateSceneObjectParallel")]
    internal static class RenderPosition
    {
        private static readonly MethodInfo SetPosition = AccessTools.PropertySetter(typeof(DXEntity), nameof(DXEntity.Position));

        private static readonly AccessTools.FieldRef<DXEntity, PointF> PositionField =
            AccessTools.FieldRefAccess<DXEntity, PointF>("_Position");

        // Simulation positions replaced by the render this frame (the render runs on several threads).
        private static readonly ConcurrentQueue<KeyValuePair<DXEntity, PointF>> Saved = new ConcurrentQueue<KeyValuePair<DXEntity, PointF>>();

        public static int Replaced;

        private static bool Active => DeterministicClock.Enabled && DXGame.IsIADeterministic && !DXGame.IsInDesigner;

        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo replacement = AccessTools.Method(typeof(RenderPosition), nameof(SetFromRender));
            foreach (CodeInstruction ins in instructions)
            {
                if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) && ins.operand as MethodInfo == SetPosition)
                {
                    Replaced++;
                    yield return new CodeInstruction(OpCodes.Call, replacement).MoveLabelsFrom(ins).MoveBlocksFrom(ins);
                    continue;
                }
                yield return ins;
            }
            Log.Info("RenderPosition: replaced " + Replaced + " Position write(s) in DXEntity.UpdateSceneObjectParallel");
        }

        /// <summary>Test: the old behaviour that jittered (render does not move units at all), to calibrate RenderSmoothness.</summary>
        public static bool TestNoDisplayPosition;

        private static void SetFromRender(DXEntity entity, PointF position)
        {
            if (!Active)
            {
                entity.Position = position;
                return;
            }
            if (TestNoDisplayPosition) return;
            // Smooth drawing: the same interpolation as DXPhysicBody.InterpolatedPosition, at the draw time between two
            // ticks instead of the tick's GameTime (display only, see DeterministicClock.DrawTime).
            DXPhysicBody body = entity.Body;
            if (DeterministicClock.SmoothDrawing && body != null)
            {
                try { position = DisplayPosition(body, DeterministicClock.DrawTime(DXGame.Current)); }
                catch { /* keep the game's own value */ }
            }
            ref PointF field = ref PositionField(entity);
            if (field == position) return;
            Saved.Enqueue(new KeyValuePair<DXEntity, PointF>(entity, field));
            field = position; // display only: no cell change
        }

        private static PointF DisplayPosition(DXPhysicBody b, double time)
        {
            if (DXPhysicWorld.TimeBodyPosition == DXPhysicWorld.TimeLastBodyPosition) return b.PositionComputed;
            if (b.LastPositionComputed == b.PositionComputed) return b.PositionComputed;
            float f = (float)((time - 83.33333333333333 - DXPhysicWorld.TimeLastBodyPosition) * DXPhysicWorld.FactorTimeForInterpolation);
            if (f <= 0f) return b.LastPositionComputed;
            if (f >= 1.5f) f = 1.5f;
            return DXHelper_Interpolator.Interpolate(b.LastPositionComputed, b.PositionComputed, f);
        }

        /// <summary>Put the simulation positions back. Main thread, the render's parallel loop has finished.</summary>
        public static void Restore()
        {
            while (Saved.TryDequeue(out var item))
            {
                PositionField(item.Key) = item.Value;
            }
        }

        [HarmonyPatch(typeof(DXGame), "UpdateGameLogic")]
        private static class BeforeLogicPatch
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                Restore();
                RenderSmoothness.ReportIfDue();
            }
        }

        /// <summary>After the render update: measure the position that is actually drawn (RenderSmoothness).</summary>
        [HarmonyPatch(typeof(DXEntity), "UpdateSceneObjectParallel")]
        private static class MeasurePatch
        {
            [HarmonyPostfix]
            private static void Postfix(DXEntity __instance)
            {
                if (!Active || __instance.PhysicalType != DXBodyType.Dynamic || DeterministicClock.HeadlessFrame) return; // catch-up frames are not drawn
                RenderSmoothness.Sample(__instance.ID, PositionField(__instance));
            }
        }

        /// <summary>Order input runs at frame start and reads Position too: make sure nothing display-only is left.</summary>
        [HarmonyPatch(typeof(DXGame), "StartFrame")]
        private static class BeforeFrameStartPatch
        {
            [HarmonyPrefix]
            [HarmonyPriority(Priority.First)]
            private static void Prefix() => Restore();
        }
    }
}
