using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Speed (2026-12-01): a 512 map has ~78,000 entities, ~70,000 of them plain DXEntity decoration (trees, grass,
    /// rocks). Their update does nothing but "LastH = _H" (DXEntity.OnUpdate is empty and they have no update handlers),
    /// yet every one went through UpdateEntityIsolated and all its patches, one by one in deterministic mode: ~9 ms per
    /// tick. The logic loop now calls this method instead: such an entity only gets its LastH set (exactly what its
    /// update did), every other entity goes through UpdateEntityIsolated as before. The same on every PC.
    /// </summary>
    internal static class FastEntityUpdate
    {
        private static readonly Action<DXEntity> Isolated =
            AccessTools.MethodDelegate<Action<DXEntity>>(AccessTools.Method(typeof(DXGame), "UpdateEntityIsolated"));
        private static readonly AccessTools.FieldRef<DXEntity, Action> UpdateHandlers =
            AccessTools.FieldRefAccess<DXEntity, Action>("EventOnUpdate");
        private static readonly AccessTools.FieldRef<DXEntity, float> H = AccessTools.FieldRefAccess<DXEntity, float>("_H");

        public static long Skipped;

        public static void Update(DXEntity entity)
        {
            if (ParallelZombies.Collect(entity)) return; // updated in the zombie phase right after this pass
            if (DXGame.IsIADeterministic && entity.GetType() == typeof(DXEntity) && UpdateHandlers(entity) == null)
            {
                entity.LastH = H(entity);
                Skipped++;
                return;
            }
            Isolated(entity);
        }

        /// <summary>The logic task's body (a compiler-made method of DXGame): its calls to UpdateEntityIsolated.</summary>
        [HarmonyPatch]
        private static class LogicLoopPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                var types = new List<Type> { typeof(DXGame) };
                types.AddRange(typeof(DXGame).GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public));
                foreach (Type t in types)
                    foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        if (m.Name.Contains("<UpdateGameLogic>")) yield return m;
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            {
                MethodInfo isolated = AccessTools.Method(typeof(DXGame), "UpdateEntityIsolated");
                MethodInfo fast = AccessTools.Method(typeof(FastEntityUpdate), nameof(Update));
                MethodInfo zombiePhase = AccessTools.Method(typeof(ParallelZombies), nameof(ParallelZombies.RunPhase));
                FieldInfo onUpdate = AccessTools.Field(typeof(DXGame), "EventOnUpdate");
                int n = 0, phase = 0;
                bool hasEntityPass = false;
                var list = instructions.ToList();
                foreach (CodeInstruction ins in list) if (ins.Calls(isolated)) hasEntityPass = true;
                foreach (CodeInstruction ins in list)
                {
                    // The zombie phase right after the entity pass, before the end-of-update handlers.
                    if (hasEntityPass && phase == 0 && onUpdate != null && ins.LoadsField(onUpdate))
                    {
                        var call = new CodeInstruction(OpCodes.Call, zombiePhase);
                        call.labels.AddRange(ins.labels);
                        ins.labels.Clear();
                        call.blocks.AddRange(ins.blocks);
                        ins.blocks.Clear();
                        yield return call;
                        phase++;
                    }
                    if (ins.Calls(isolated)) { ins.opcode = OpCodes.Call; ins.operand = fast; n++; }
                    yield return ins;
                }
                Log.Info("FastEntityUpdate: " + n + " call(s) replaced in " + original.Name + (phase > 0 ? ", zombie phase inserted" : ""));
            }
        }
    }
}
