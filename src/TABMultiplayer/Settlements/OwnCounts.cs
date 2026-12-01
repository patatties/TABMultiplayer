using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// Building limits per settlement (2026-12-01). The game counts a building type over the whole map: wonders
    /// (MaxInstances, e.g. one of each), the colonists needed for one more (MinColonistsRequisite x count), and whether
    /// a research still offers something. With own settlements these count the settlement whose economy is loaded:
    /// the own one in the UI, the ordering player's for an order, the entity's own in its update (Economy).
    /// The calls are rewritten in the Build and Technology commands' checks.
    /// </summary>
    internal static class OwnCounts
    {
        public static IEnumerable<DXEntity> EntitiesOfType(DXGame game, Type type)
        {
            IEnumerable<DXEntity> all = game.EntitiesOfType(type);
            if (!Settlements.Active || !Economy.Ready) return all;
            int s = Economy.Loaded;
            if (s <= 0) return all;
            return all.Where(e => Settlements.OwnerOf(e) == s);
        }

        /// <summary>Check in the log (tick 300 of a settlement game, logic thread): each settlement counts its own Command Center.</summary>
        public static void LogCheck()
        {
            int back = Economy.Loaded;
            var parts = new List<string>();
            for (int s = 1; s <= Settlements.Count; s++)
            {
                Economy.Ensure(s);
                parts.Add("s" + s + "=" + EntitiesOfType(DXGame.Current, typeof(ZX.Entities.CommandCenter)).Count());
            }
            Economy.Ensure(back);
            Log.Info("OwnCounts: Command Centers per settlement " + string.Join(" ", parts) + " (whole map " + DXGame.Current.EntitiesOfType(typeof(ZX.Entities.CommandCenter)).Count() + ")");
        }

        [HarmonyPatch]
        private static class CommandChecksPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.PropertyGetter(typeof(ZX.Commands.Build), nameof(ZX.Commands.Build.AllInstancesAlreadyBuilt));
                yield return AccessTools.Method(typeof(ZX.Commands.Build), nameof(ZX.Commands.Build.IsEnabledFor));
                yield return AccessTools.Method(typeof(ZX.Commands.Build), nameof(ZX.Commands.Build.IsVisibleFor));
                yield return AccessTools.Method(typeof(ZX.Commands.Technology), nameof(ZX.Commands.Technology.IsVisibleFor));
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            {
                MethodInfo all = AccessTools.Method(typeof(DXGame), nameof(DXGame.EntitiesOfType), new[] { typeof(Type) });
                MethodInfo own = AccessTools.Method(typeof(OwnCounts), nameof(EntitiesOfType));
                int n = 0;
                foreach (CodeInstruction ins in instructions)
                {
                    if (ins.Calls(all)) { ins.opcode = OpCodes.Call; ins.operand = own; n++; }
                    yield return ins;
                }
                if (n == 0) Log.Error("OwnCounts: no building count found in " + original.DeclaringType?.Name + "." + original.Name);
            }
        }
    }
}
