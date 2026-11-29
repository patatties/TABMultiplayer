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
    /// Position = Body.InterpolatedPosition, between ticks and after the physics step. The Position setter also moves
    /// the entity between DXWorldGrid cell lists when it crosses a cell border, so on one player's screen a unit
    /// changes cell a frame earlier and lands at a different place in that cell's list. Target searches walk those
    /// lists, and on a tie the first entity wins: a Titan picked a different zombie on the host (camera on the units)
    /// than on the client (2026-11-29, angle-watch).
    ///
    /// In deterministic mode the render no longer sets Position. DeterministicClock.InterpolateAllPositions already
    /// sets it for every dynamic entity before each tick, the same on every machine; the render just draws that.
    /// </summary>
    [HarmonyPatch(typeof(DXEntity), "UpdateSceneObjectParallel")]
    internal static class RenderPosition
    {
        private static readonly MethodInfo SetPosition = AccessTools.PropertySetter(typeof(DXEntity), nameof(DXEntity.Position));

        public static int Replaced;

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

        private static void SetFromRender(DXEntity entity, PointF position)
        {
            if (DeterministicClock.Enabled && DXGame.IsIADeterministic && !DXGame.IsInDesigner) return;
            entity.Position = position;
        }
    }
}
