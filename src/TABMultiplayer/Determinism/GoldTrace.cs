using System;
using System.Diagnostics;
using System.Threading;
using HarmonyLib;
using ZX;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Diagnostics (ini TestTraceGoldFrom/TestTraceGoldTo): every change of the gold stock in that tick window, with the
    /// value, the stock before, the storage, the thread and the caller. Found 2026-12-04: a replay's gold went another
    /// way depending on how fast it was played back (with or without per-tick dumps).
    /// </summary>
    internal static class GoldTrace
    {
        public static long From, To;

        private static bool InWindow => From > 0 && DeterministicClock.Ticks >= From && DeterministicClock.Ticks <= To;

        [HarmonyPatch(typeof(ZXLevelState), nameof(ZXLevelState.AddGold))]
        private static class AddGoldPatch
        {
            [HarmonyPrefix]
            private static void Prefix(ZXLevelState __instance, int value)
            {
                if (!InWindow) return;
                var st = new StackTrace(2, false);
                string caller = "";
                for (int i = 0; i < Math.Min(4, st.FrameCount); i++) caller += (i > 0 ? " <- " : "") + st.GetFrame(i).GetMethod()?.DeclaringType?.Name + "." + st.GetFrame(i).GetMethod()?.Name;
                Log.Info("GoldTrace tick " + DeterministicClock.Ticks + ": AddGold(" + value + ") gold " + __instance.Gold + " storage " + __instance.TotalGoldStorage
                         + " thread " + Thread.CurrentThread.ManagedThreadId + " onTick " + EndGameDeferral.OnLogicTick + " <- " + caller);
            }
        }

        [HarmonyPatch(typeof(ZXLevelState), nameof(ZXLevelState.Gold), MethodType.Setter)]
        private static class GoldSetPatch
        {
            [HarmonyPrefix]
            private static void Prefix(ZXLevelState __instance, int value)
            {
                if (!InWindow || value == __instance.Gold) return;
                var st = new StackTrace(2, false);
                string caller = "";
                for (int i = 0; i < Math.Min(5, st.FrameCount); i++) caller += (i > 0 ? " <- " : "") + st.GetFrame(i).GetMethod()?.DeclaringType?.Name + "." + st.GetFrame(i).GetMethod()?.Name;
                Log.Info("GoldTrace tick " + DeterministicClock.Ticks + ": set " + __instance.Gold + " -> " + value + " thread " + Thread.CurrentThread.ManagedThreadId + " onTick " + EndGameDeferral.OnLogicTick + " <- " + caller);
            }
        }

        public static void OnTickEnd(long tick)
        {
            if (!InWindow) return;
            ZXLevelState s = ZXLevelState.get_Current();
            if (s != null) Log.Info("GoldTrace tick " + tick + " end: gold " + s.Gold + ", storage " + s.TotalGoldStorage + ", command center " + s.GoldGeneratedByCommandCenter);
        }
    }
}
