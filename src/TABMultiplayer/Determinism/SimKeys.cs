using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Desync fix (2026-12-03, found in an audit for player-local state read by the simulation): the Attack, Travel, Patrol
    /// and SetRallyPoint commands ask DXInputState whether Shift is held when they run, to add a waypoint instead of
    /// starting a new route. An order runs on every PC a few ticks after the click: each PC read its own keyboard, so a
    /// Shift order made a route on the ordering PC and replaced it on the others (and on the ordering PC too if Shift was
    /// already released). The order now carries the Shift state of the click (InputCapture), and these commands read
    /// that while the order is applied; anywhere else inside the simulation (e.g. a unit from a building with a rally
    /// point) Shift counts as not held.
    /// </summary>
    internal static class SimKeys
    {
        /// <summary>While an order is applied: the Shift state recorded with it.</summary>
        public static bool? OrderShift;

        public static bool IsKeyPressed(DXInputState state, DXKeys key, bool remove)
        {
            if (key == DXKeys.Shift && DXGame.IsIADeterministic)
            {
                if (OrderShift.HasValue) return OrderShift.Value;
                if (SimRandom.InSimulation) return false;
            }
            return state.IsKeyPressed(key, remove);
        }

        [HarmonyPatch]
        private static class CommandsPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                MethodInfo real = AccessTools.Method(typeof(DXInputState), nameof(DXInputState.IsKeyPressed));
                foreach (System.Type t in new[] { typeof(ZX.Commands.Attack), typeof(ZX.Commands.Travel), typeof(ZX.Commands.Patrol), typeof(ZX.Commands.SetRallyPoint) })
                    foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        if (m.GetMethodBody() != null && PatchProcessor.ReadMethodBody(m).Any(i => i.Value is MethodInfo mi && mi == real))
                            yield return m;
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            {
                MethodInfo real = AccessTools.Method(typeof(DXInputState), nameof(DXInputState.IsKeyPressed));
                MethodInfo ours = AccessTools.Method(typeof(SimKeys), nameof(IsKeyPressed));
                int n = 0;
                foreach (CodeInstruction ins in instructions)
                {
                    if (ins.Calls(real)) { ins.opcode = OpCodes.Call; ins.operand = ours; n++; }
                    yield return ins;
                }
                Log.Info("SimKeys: " + n + " key read(s) in " + original.DeclaringType?.Name + "." + original.Name);
            }
        }
    }
}
