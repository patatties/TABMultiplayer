using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DXVision;
using DXVision.GUI;
using HarmonyLib;
using ZX;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Desync fix (2026-12-03, found with the probes): ZXSystem_GameLevel.OnStartUpdate, the level's per-tick update,
    /// starts with "if (DXModalScreen.IsInModal) return;". A modal window is one player's UI (the Esc menu, a message
    /// box): in a session the game keeps running for everyone, but that player skipped the whole level update for every
    /// tick the window was open: the halving of the zombies' activity map every 60 ticks, the units distribution,
    /// ZXLevelState.OnUpdate, the level events. Seen as: the host opens the Esc menu, ~35 ticks later a zombie on the host
    /// follows "activity" the other PCs no longer have. Inside the deterministic simulation no window is modal; outside
    /// it (and in a single-player game, which pauses for the menu anyway) the real value.
    /// </summary>
    internal static class SimModal
    {
        public static bool IsInModal() => DXModalScreen.IsInModal && !(DXGame.IsIADeterministic && SimRandom.InSimulation);

        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.OnStartUpdate))]
        private static class LevelUpdatePatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                MethodInfo real = AccessTools.PropertyGetter(typeof(DXModalScreen), nameof(DXModalScreen.IsInModal));
                MethodInfo ours = AccessTools.Method(typeof(SimModal), nameof(IsInModal));
                int n = 0;
                foreach (CodeInstruction ins in instructions)
                {
                    if (ins.Calls(real)) { ins.opcode = OpCodes.Call; ins.operand = ours; n++; }
                    yield return ins;
                }
                if (n == 0) Log.Error("SimModal: no IsInModal read found in ZXSystem_GameLevel.OnStartUpdate");
                else Log.Info("SimModal: " + n + " IsInModal read(s) in the level update replaced");
            }
        }
    }
}
