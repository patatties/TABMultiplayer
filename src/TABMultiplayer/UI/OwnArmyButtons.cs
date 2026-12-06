using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// The army buttons at the bottom right (one per unit type with its number: all Soldiers, all Rangers, ...) and the
    /// "select the whole army" key (F2) select and count only the local player's own units (user, 2026-12-06: "ik zie
    /// rechts onderin bij alle soldaten selecteren, of archers, of het hele leger, de troepen van mijn medespeler").
    /// The game takes every unit of the Player team, and in co-op the ally's units are Player team too. The
    /// LocalSelectionPatch (Settlements.cs) only refuses another settlement's unit when something is selected already,
    /// so the first ally unit of such a list slipped through as a view-only selection, and the numbers counted both
    /// colonies. The unit lists are filtered at the source: the game's calls are rewritten to <see cref="OfType"/> and
    /// <see cref="OfTypeGeneric{T}"/> in the button update (count), the button's click and the key handler.
    /// UI only: selection and these numbers are local to each PC and never reach the simulation (orders carry the
    /// selected IDs, and MayCommand refuses another settlement's units on every PC anyway).
    /// </summary>
    internal static class OwnArmyButtons
    {
        private static int _logged;

        /// <summary>Is this entity the local player's own (or is there nothing to filter)? Display only.</summary>
        internal static bool IsLocalOwn(DXEntity e)
        {
            if (!Settlements.Settlements.Active || Settlements.Settlements.ApplyingOrder || Settlements.Settlements.TestSelectAny) return true;
            int own = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            if (own == 0) return true; // a spectator: the game's own behaviour (view only, see LocalSelectionPatch)
            return Settlements.Settlements.OwnerOf(e) == own;
        }

        /// <summary>Replaces DXGame.EntitiesOfType(Type) in the army buttons: only the local player's own units.</summary>
        public static IEnumerable<DXEntity> OfType(DXGame game, Type type)
        {
            IEnumerable<DXEntity> all = game.EntitiesOfType(type);
            if (!Settlements.Settlements.Active) return all;
            return all.Where(IsLocalOwn);
        }

        /// <summary>Replaces DXGame.EntitiesOfType&lt;HumanArmyUnit&gt;() in the F2 key (select the whole army).</summary>
        public static IEnumerable<T> OfTypeGeneric<T>(DXGame game) where T : DXEntity
        {
            IEnumerable<T> all = game.EntitiesOfType<T>();
            if (!Settlements.Settlements.Active) return all;
            List<T> own = all.Where(e => IsLocalOwn(e)).ToList();
            if (_logged++ < 5) Log.Info("OwnArmyButtons: select the whole army: " + own.Count + " own unit(s) of " + all.Count() + " (settlement " + Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer) + ")");
            return own;
        }

        private static bool IsEntitiesOfType(CodeInstruction ins) =>
            (ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) && ins.operand is MethodInfo m && m.Name == nameof(DXGame.EntitiesOfType)
            && !m.IsGenericMethod && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Type);

        private static IEnumerable<CodeInstruction> RewriteTyped(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            MethodInfo own = AccessTools.Method(typeof(OwnArmyButtons), nameof(OfType));
            int n = 0;
            foreach (CodeInstruction ins in instructions)
            {
                if (IsEntitiesOfType(ins)) { ins.opcode = OpCodes.Call; ins.operand = own; n++; }
                yield return ins;
            }
            Log.Info("OwnArmyButtons: " + original.DeclaringType?.Name + "." + original.Name + ": " + n + " unit list(s) filtered to the own settlement");
        }

        /// <summary>The numbers on the army buttons (and which buttons show): only the own units.</summary>
        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.UpdateArmyButtons))]
        private static class CountPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
                RewriteTyped(instructions, original);
        }

        /// <summary>
        /// A click on an army button (an anonymous method of ZXSystem_GameLevel, found by its IL: it reads the button's
        /// "@Image" tag, lists the units of that type and selects them): only the own units.
        /// </summary>
        [HarmonyPatch]
        private static class ClickPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                MethodInfo setSelected = AccessTools.PropertySetter(typeof(CSelectable), nameof(CSelectable.Selected));
                var found = new List<MethodBase>();
                // The lambda captures `this`, so it is an instance method of the class itself (CreateSelectionGroups' b__N).
                foreach (Type t in new[] { typeof(ZXSystem_GameLevel) }.Concat(typeof(ZXSystem_GameLevel).GetNestedTypes(AccessTools.all)))
                    foreach (MethodInfo m in t.GetMethods(AccessTools.allDeclared))
                    {
                        if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null) continue;
                        try
                        {
                            List<CodeInstruction> il = PatchProcessor.GetOriginalInstructions(m);
                            if (il.Any(IsEntitiesOfType) && il.Any(ci => Equals(ci.operand, setSelected)) && il.Any(ci => Equals(ci.operand, "@Image"))) found.Add(m);
                        }
                        catch
                        {
                            // not readable: not ours
                        }
                    }
                // The loader's assembly holds two copies of this lambda (b__204_7 and b__226_7); both are rewritten.
                if (found.Count == 0) Log.Error("OwnArmyButtons: no army button click method found");
                else Log.Info("OwnArmyButtons: army button click method(s) found: " + found.Count);
                return found;
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original) =>
                RewriteTyped(instructions, original);
        }

        /// <summary>The "select the whole army" key (F2, in OnKeyUp): only the own units.</summary>
        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.OnKeyUp))]
        private static class SelectArmyKeyPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                MethodInfo own = AccessTools.Method(typeof(OwnArmyButtons), nameof(OfTypeGeneric)).MakeGenericMethod(typeof(HumanArmyUnit));
                int n = 0;
                foreach (CodeInstruction ins in instructions)
                {
                    if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) && ins.operand is MethodInfo m && m.Name == nameof(DXGame.EntitiesOfType)
                        && m.IsGenericMethod && m.GetGenericArguments()[0] == typeof(HumanArmyUnit) && m.GetParameters().Length == 0)
                    { ins.opcode = OpCodes.Call; ins.operand = own; n++; }
                    yield return ins;
                }
                if (n == 0) Log.Error("OwnArmyButtons: no EntitiesOfType<HumanArmyUnit>() found in ZXSystem_GameLevel.OnKeyUp");
            }
        }
    }
}
