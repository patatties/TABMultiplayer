using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using ZX;
using ZX.Behaviours;
using ZX.Entities;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Desync fix (2026-12-03, user: "Chase sometimes goes out of sync"; found by replaying the host's game: the host's
    /// own Chase order made 9 Snipers move differently on the host only). The Chase behaviour (ZXBehaviour
    /// GetNearestEnemyOnWholeMap, every 120 ticks per chasing unit) searches the map for enemies from the cell of the first
    /// chasing member of the unit's control group (Ctrl+1..8). Control groups are each player's own UI state, so the same
    /// unit searched from different places on different PCs. In a lockstep game the behaviour now sees no control groups:
    /// every chasing unit searches from its own cell, the same everywhere. The groups themselves keep working for the UI.
    /// </summary>
    [HarmonyPatch]
    internal static class ChaseGroupsFix
    {
        private static readonly MethodInfo Getter = AccessTools.Method(typeof(ZXLevelState), "get_EntitySelectionGroups");
        private static readonly MethodInfo Replacement = AccessTools.Method(typeof(ChaseGroupsFix), nameof(Groups));
        /// <summary>ini TestChaseGroupsFix (default on): measurement switch to show the old desync.</summary>
        public static bool Enabled = true;
        private static readonly List<ZXEntity>[] NoGroups = Enumerable.Range(0, 10).Select(_ => new List<ZXEntity>()).ToArray();

        /// <summary>Every behaviour method (lambdas of ZXBehaviour and its nested types) that reads the control groups.</summary>
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var types = new List<Type> { typeof(ZXBehaviour) };
            types.AddRange(typeof(ZXBehaviour).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic));
            foreach (Type t in types)
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (m.IsAbstract || m.ContainsGenericParameters) continue;
                    bool reads;
                    try { reads = PatchProcessor.ReadMethodBody(m).Any(i => (i.Key == OpCodes.Call || i.Key == OpCodes.Callvirt) && Equals(i.Value, Getter)); }
                    catch { continue; }
                    if (reads)
                    {
                        Log.Info("ChaseGroupsFix: patching " + t.Name + "." + m.Name);
                        yield return m;
                    }
                }
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction i in instructions)
            {
                if ((i.opcode == OpCodes.Call || i.opcode == OpCodes.Callvirt) && Equals(i.operand, Getter))
                    yield return new CodeInstruction(OpCodes.Call, Replacement).MoveLabelsFrom(i).MoveBlocksFrom(i);
                else yield return i;
            }
        }

        /// <summary>The control groups as the behaviour sees them: none in a lockstep game.</summary>
        public static List<ZXEntity>[] Groups(ZXLevelState state)
        {
            if (Net.Lockstep.Active && Enabled) return NoGroups;
            return state.get_EntitySelectionGroups();
        }
    }
}
