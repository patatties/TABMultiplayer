using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Reflection.Emit;
using DXVision;
using HarmonyLib;
using ZX.Systems;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Desync guard (2026-12-01). While a player drags a building to place it, the game adds that building's energy
    /// coverage to a preview layer (SysMiniMapUpdater._LayerEnergyPreview), on that player's PC only, and its energy
    /// checks (HasCellEnergy, HasCellAreaEnergy) count the preview as energy. Those checks also run in the simulation:
    /// placing a building from a (network) order, portable machine guns switching on, repair, level scripts. So an
    /// order could be valid on one PC and not on the other. In simulation code (logic tick, physics, level load, network
    /// orders, the frame queues) these checks now see the real energy map only; the player's own placement UI keeps
    /// the preview. The callers are rewritten (the checks are small and may be inlined, so patching them is unreliable).
    /// </summary>
    internal static class EnergyPreviewGuard
    {
        [ThreadStatic] private static int _frameQueue;

        internal static bool InSimulation =>
            DXGame.IsIADeterministic && (SimRandom.InSimulation || ParallelZombies.InPhaseA || Settlements.Settlements.ApplyingOrder || _frameQueue > 0);

        public static bool HasCellEnergy(SysMiniMapUpdater mm, int x, int y) =>
            InSimulation ? mm.LayerEnergy[x, y] != 0 : mm.HasCellEnergy(x, y);

        public static bool HasCellAreaEnergy(SysMiniMapUpdater mm, Rectangle area)
        {
            if (!InSimulation) return mm.HasCellAreaEnergy(area);
            uint[,] layer = mm.LayerEnergy;
            for (int i = area.Left; i < area.Right; i++)
                for (int j = area.Top; j < area.Bottom; j++)
                    if (layer[i, j] == 0) return false;
            return true;
        }

        /// <summary>The frame-start and frame-finish queues (work queued by orders and by the simulation).</summary>
        [HarmonyPatch(typeof(DXGame), "ExecutePostMethods")]
        private static class FrameQueuePatch
        {
            [HarmonyPrefix] private static void Prefix() => _frameQueue++;
            [HarmonyFinalizer] private static void Finalizer() { if (_frameQueue > 0) _frameQueue--; }
        }

        /// <summary>
        /// 2026-12-05: MachineWeaponPortable.OnUpdate (logic tick) skips its CheckIfIsEnabled while
        /// ZXSystem_GameLevel.InBuildingModeExtraEnergyEnabled is true: the LOCAL player's build cursor over an energy
        /// transfer. So a portable machine gun switched on or off a tick later, or not at all, on the PC whose player was
        /// placing a building. In simulation code that read is now false.
        /// (Other build-mode reads checked: IsInBuildingMode / CurrentEntityInBuildMode are read by the energy map
        /// overlay, the camera key, CTransparentIfNearUnits and the CBuildingEnhanced label: display only.)
        /// </summary>
        public static bool BuildCursorExtraEnergy(ZX.ZXSystem_GameLevel level) =>
            !InSimulation && level.InBuildingModeExtraEnergyEnabled;

        [HarmonyPatch(typeof(ZX.Entities.MachineWeaponPortable), "OnUpdate")]
        private static class PortableBuildCursorPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                MethodInfo getter = AccessTools.PropertyGetter(typeof(ZX.ZXSystem_GameLevel), nameof(ZX.ZXSystem_GameLevel.InBuildingModeExtraEnergyEnabled));
                int n = 0;
                foreach (CodeInstruction ins in instructions)
                {
                    if (ins.Calls(getter)) { ins.opcode = OpCodes.Call; ins.operand = AccessTools.Method(typeof(EnergyPreviewGuard), nameof(BuildCursorExtraEnergy)); n++; }
                    yield return ins;
                }
                if (n == 0) Log.Error("EnergyPreviewGuard: no build-cursor read found in MachineWeaponPortable.OnUpdate");
            }
        }

        [HarmonyPatch]
        private static class CallersPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(ZX.Entities.Structure), nameof(ZX.Entities.Structure.CanBePlacedAtSubCell));
                yield return AccessTools.Method(typeof(ZX.Entities.MachineWeaponPortable), nameof(ZX.Entities.MachineWeaponPortable.CheckIfIsEnabled));
                yield return AccessTools.Method(typeof(ZX.Commands.Repair), nameof(ZX.Commands.Repair.IsEnabledFor));
                Type script = AccessTools.TypeByName("ZX.Editor.ZXCodeVariablesAndFunctions");
                if (script != null)
                    foreach (string name in new[] { "HasCellEnergy", "HasAreaEnergy", "CountEnergyCellsInArea" })
                    {
                        MethodInfo m = AccessTools.Method(script, name);
                        if (m != null) yield return m;
                    }
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            {
                MethodInfo cell = AccessTools.Method(typeof(SysMiniMapUpdater), nameof(SysMiniMapUpdater.HasCellEnergy), new[] { typeof(int), typeof(int) });
                MethodInfo area = AccessTools.Method(typeof(SysMiniMapUpdater), nameof(SysMiniMapUpdater.HasCellAreaEnergy), new[] { typeof(Rectangle) });
                int n = 0;
                foreach (CodeInstruction ins in instructions)
                {
                    if (ins.Calls(cell)) { ins.opcode = OpCodes.Call; ins.operand = AccessTools.Method(typeof(EnergyPreviewGuard), nameof(HasCellEnergy)); n++; }
                    else if (ins.Calls(area)) { ins.opcode = OpCodes.Call; ins.operand = AccessTools.Method(typeof(EnergyPreviewGuard), nameof(HasCellAreaEnergy)); n++; }
                    yield return ins;
                }
                if (n == 0) Log.Error("EnergyPreviewGuard: no energy check found in " + original.DeclaringType?.Name + "." + original.Name);
            }
        }
    }
}
