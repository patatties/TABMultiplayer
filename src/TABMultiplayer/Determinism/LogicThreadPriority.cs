using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Research (ini TestLogicThreadPriority: 0 = normal, 1 = above normal, 2 = highest; 2026-12-03): the logic task runs
    /// on a pool thread next to the drawing, which keeps every core busy with its own parallel loops; on a busy PC the
    /// logic thread waits for a core although every frame waits for it. Raised only while the logic task runs, then
    /// restored (it is a pool thread). Timing only: no effect on what is computed.
    /// </summary>
    internal static class LogicThreadPriority
    {
        public static int Level;

        [HarmonyPatch]
        private static class LogicTaskPatch
        {
            private static IEnumerable<MethodBase> TargetMethods() =>
                typeof(DXGame).GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Where(m => m.Name.StartsWith("<UpdateGameLogic>b__") && m.GetParameters().Length == 0).Cast<MethodBase>();

            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static void Prefix(out bool __state)
            {
                __state = Level > 0;
                if (__state) Thread.CurrentThread.Priority = Level >= 2 ? ThreadPriority.Highest : ThreadPriority.AboveNormal;
            }

            [HarmonyFinalizer, HarmonyPriority(Priority.Last)]
            private static void Finalizer(bool __state)
            {
                if (__state) Thread.CurrentThread.Priority = ThreadPriority.Normal;
            }
        }
    }
}
