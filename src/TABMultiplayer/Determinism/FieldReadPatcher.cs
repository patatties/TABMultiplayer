using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Replaces every read of a static field (ldsfld) in the game and engine assemblies with a call to a
    /// replacement getter, using a transpiler on each method that reads it. Used for static fields that
    /// simulation code reads but that must look different inside the simulation (a getter patch can't
    /// intercept a field).
    /// </summary>
    internal static class FieldReadPatcher
    {
        private static readonly Dictionary<FieldInfo, MethodInfo> Replacements = new Dictionary<FieldInfo, MethodInfo>();

        public static void Apply(Harmony harmony, FieldInfo field, MethodInfo getter, Type skipDeclaringType, params Assembly[] assemblies)
        {
            Replacements[field] = getter;
            var transpiler = new HarmonyMethod(AccessTools.Method(typeof(FieldReadPatcher), nameof(Transpiler)));
            int patched = 0, failed = 0;
            foreach (Assembly asm in assemblies)
            {
                foreach (Type type in AccessTools.GetTypesFromAssembly(asm))
                {
                    if (type == skipDeclaringType) continue;
                    MethodInfo[] methods;
                    try
                    {
                        methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
                                                  | BindingFlags.Static | BindingFlags.DeclaredOnly);
                    }
                    catch
                    {
                        continue;
                    }
                    foreach (MethodInfo m in methods)
                    {
                        if (m.IsAbstract || m.IsGenericMethodDefinition || m.DeclaringType.ContainsGenericParameters) continue;
                        if (!ReadsField(m, field)) continue;
                        try
                        {
                            harmony.Patch(m, transpiler: transpiler);
                            patched++;
                        }
                        catch (Exception ex)
                        {
                            failed++;
                            Log.Error("FieldReadPatcher: could not patch " + m.DeclaringType?.FullName + "." + m.Name + ": " + ex.Message);
                        }
                    }
                }
            }
            Log.Info("FieldReadPatcher: " + field.DeclaringType?.Name + "." + field.Name + " -> " + getter.DeclaringType?.Name + "."
                     + getter.Name + " in " + patched + " methods" + (failed > 0 ? " (" + failed + " failed)" : ""));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction ins in instructions)
            {
                if (ins.opcode == OpCodes.Ldsfld && ins.operand is FieldInfo f && Replacements.TryGetValue(f, out MethodInfo getter))
                {
                    yield return new CodeInstruction(OpCodes.Call, getter).MoveLabelsFrom(ins).MoveBlocksFrom(ins);
                    continue;
                }
                yield return ins;
            }
        }

        private static bool ReadsField(MethodBase method, FieldInfo field)
        {
            byte[] il;
            try { il = method.GetMethodBody()?.GetILAsByteArray(); }
            catch { return false; }
            if (il == null) return false;
            Module module = method.Module;
            for (int i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != 0x7E) continue; // ldsfld
                try
                {
                    if (module.ResolveField(BitConverter.ToInt32(il, i + 1)) == field) return true;
                }
                catch
                {
                    // operand bytes of another instruction
                }
            }
            return false;
        }
    }

    /// <summary>
    /// Camera-dependent visibility seen by simulation code. Simulation code reads DXWorldGrid.VisibleCells
    /// (cells on screen) to decide e.g. whether to spawn hit effects or zombie sounds, and draws seeded
    /// random numbers and IDs for them. Every player has a different camera, so inside the simulation all
    /// cells count as visible: effects and sounds are created the same way for everyone. Rendering keeps
    /// using the real visibility.
    /// </summary>
    internal static class SimVisibility
    {
        private static bool[,] _allVisible;

        public static bool[,] VisibleCells()
        {
            bool[,] real = DDXVisibleCells();
            if (real == null || !SimRandom.InSimulation) return real;
            if (_allVisible == null || _allVisible.GetLength(0) != real.GetLength(0) || _allVisible.GetLength(1) != real.GetLength(1))
            {
                var a = new bool[real.GetLength(0), real.GetLength(1)];
                for (int x = 0; x < a.GetLength(0); x++)
                    for (int y = 0; y < a.GetLength(1); y++)
                        a[x, y] = true;
                _allVisible = a;
            }
            return _allVisible;
        }

        private static bool[,] DDXVisibleCells() => DXVision.DXWorldGrid.VisibleCells;
    }
}
