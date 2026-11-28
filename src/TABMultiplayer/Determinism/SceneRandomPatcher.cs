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
    /// DXScene.GlobalRandom is a public static field, so a getter patch can't intercept it.
    /// This finds every method in the game and engine assemblies that
    ///   (1) reads the field (ldsfld DXScene.GlobalRandom), or
    ///   (2) calls DXLinq.RandomElement&lt;T&gt;(source), which reads it internally (generic, so not patchable itself),
    /// and rewrites those spots with a transpiler to use SimRandom.SceneRandom() instead:
    ///   (1) ldsfld GlobalRandom            -> call SceneRandom()
    ///   (2) call RandomElement&lt;T&gt;(src)    -> call SceneRandom(); call RandomElement&lt;T&gt;(src, Random)
    /// SceneRandom() returns the seeded generator only on the logic tick in deterministic mode.
    /// </summary>
    internal static class SceneRandomPatcher
    {
        private static readonly FieldInfo GlobalRandomField = AccessTools.Field(typeof(DXScene), nameof(DXScene.GlobalRandom));
        private static readonly MethodInfo SceneRandomGetter = AccessTools.Method(typeof(SimRandom), nameof(SimRandom.SceneRandom));

        private static readonly MethodInfo RandomElementDefault = typeof(DXLinq).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "RandomElement" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);

        private static readonly MethodInfo RandomElementWithRandom = typeof(DXLinq).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "RandomElement" && m.IsGenericMethodDefinition && m.GetParameters().Length == 2
                         && m.GetParameters()[1].ParameterType == typeof(Random));

        public static void Apply(Harmony harmony, params Assembly[] assemblies)
        {
            var targets = new List<MethodBase>();
            int skipped = 0;
            foreach (Assembly asm in assemblies)
            {
                foreach (Type type in AccessTools.GetTypesFromAssembly(asm))
                {
                    foreach (MethodBase method in DeclaredMethods(type))
                    {
                        if (!References(method)) continue;
                        if (method.IsGenericMethodDefinition || method.DeclaringType.ContainsGenericParameters
                            || method == RandomElementDefault || method.IsConstructor || method.IsAbstract)
                        {
                            skipped++;
                            continue;
                        }
                        targets.Add(method);
                    }
                }
            }

            var transpiler = new HarmonyMethod(AccessTools.Method(typeof(SceneRandomPatcher), nameof(Transpiler)));
            int patched = 0;
            foreach (MethodBase m in targets)
            {
                try
                {
                    harmony.Patch(m, transpiler: transpiler);
                    patched++;
                }
                catch (Exception ex)
                {
                    Log.Error("SceneRandomPatcher: could not patch " + m.DeclaringType?.FullName + "." + m.Name + ": " + ex.Message);
                }
            }
            Log.Info("SceneRandomPatcher: patched " + patched + " methods using DXScene.GlobalRandom / RandomElement(), skipped " + skipped);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction ins in instructions)
            {
                if (ins.opcode == OpCodes.Ldsfld && Equals(ins.operand, GlobalRandomField))
                {
                    yield return new CodeInstruction(OpCodes.Call, SceneRandomGetter).MoveLabelsFrom(ins).MoveBlocksFrom(ins);
                    continue;
                }
                if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) && ins.operand is MethodInfo mi
                    && mi.IsGenericMethod && mi.GetGenericMethodDefinition() == RandomElementDefault)
                {
                    // Stack: [source] -> [source, random] -> RandomElement<T>(source, random)
                    yield return new CodeInstruction(OpCodes.Call, SceneRandomGetter).MoveLabelsFrom(ins).MoveBlocksFrom(ins);
                    yield return new CodeInstruction(OpCodes.Call, RandomElementWithRandom.MakeGenericMethod(mi.GetGenericArguments()));
                    continue;
                }
                yield return ins;
            }
        }

        private static IEnumerable<MethodBase> DeclaredMethods(Type type)
        {
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
                                     | BindingFlags.Static | BindingFlags.DeclaredOnly;
            MethodInfo[] methods;
            try { methods = type.GetMethods(all); }
            catch { yield break; }
            foreach (MethodInfo m in methods) yield return m;
        }

        /// <summary>Cheap IL byte scan for ldsfld GlobalRandom or call RandomElement&lt;T&gt;(source).</summary>
        private static bool References(MethodBase method)
        {
            byte[] il;
            try { il = method.GetMethodBody()?.GetILAsByteArray(); }
            catch { return false; }
            if (il == null) return false;

            Module module = method.Module;
            Type[] typeArgs = method.DeclaringType != null && method.DeclaringType.IsGenericType
                ? method.DeclaringType.GetGenericArguments() : null;
            Type[] methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;

            for (int i = 0; i + 4 < il.Length; i++)
            {
                byte op = il[i];
                if (op != 0x7E && op != 0x28) continue; // ldsfld, call
                int token = BitConverter.ToInt32(il, i + 1);
                try
                {
                    if (op == 0x7E)
                    {
                        if (module.ResolveField(token, typeArgs, methodArgs) == GlobalRandomField) return true;
                    }
                    else if (module.ResolveMethod(token, typeArgs, methodArgs) is MethodInfo mi
                             && mi.IsGenericMethod && mi.GetGenericMethodDefinition() == RandomElementDefault)
                    {
                        return true;
                    }
                }
                catch
                {
                    // Not a token at this position (operand bytes of another instruction).
                }
            }
            return false;
        }
    }
}
