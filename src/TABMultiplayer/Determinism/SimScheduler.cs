using System;
using System.Collections.Generic;
using System.Reflection;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Delayed actions on game time instead of wall-clock time (round 10).
    ///
    /// DXHelper_Task.ExecuteWithDelay runs an action through a DXScript timer that advances per rendered frame
    /// in real milliseconds, and ExecuteOnlyAfterTime throttles on DXHelper_Environment.Ticks (real time).
    /// When simulation code uses them (e.g. a giant zombie's death, med kits, pickable items), what happens
    /// and on which tick depends on frame timing. In deterministic mode, calls made from simulation code are
    /// scheduled here instead and run on the logic thread at the end of the first tick whose GameTime has
    /// reached the due time, in (due time, scheduling order). Calls from UI code keep the original behaviour.
    /// </summary>
    internal static class SimScheduler
    {
        private struct Entry
        {
            public double Due;
            public long Seq;
            public string Id;
            public Action Action;
        }

        private static readonly List<Entry> Queue = new List<Entry>();
        private static readonly Dictionary<MethodInfo, double> LastRun = new Dictionary<MethodInfo, double>();
        private static long _seq;
        public static long Scheduled;
        public static long Throttled;

        public static void Reset()
        {
            lock (Queue)
            {
                Queue.Clear();
                LastRun.Clear();
                _seq = 0;
                Scheduled = 0;
                Throttled = 0;
            }
        }

        /// <summary>Run actions that are due. Called on the logic thread at the end of every tick.</summary>
        public static void RunDue()
        {
            if (!SimRandom.InSimulation) return;
            double now = DXGame.Current.GameTime;
            while (true)
            {
                Entry next;
                lock (Queue)
                {
                    int best = -1;
                    for (int i = 0; i < Queue.Count; i++)
                    {
                        Entry e = Queue[i];
                        if (e.Due > now) continue;
                        if (best < 0 || e.Due < Queue[best].Due || (e.Due == Queue[best].Due && e.Seq < Queue[best].Seq)) best = i;
                    }
                    if (best < 0) return;
                    next = Queue[best];
                    Queue.RemoveAt(best);
                }
                try
                {
                    next.Action();
                }
                catch (Exception ex)
                {
                    Log.Error("Scheduled action failed", ex);
                }
            }
        }

        private static void Schedule(string id, int delayMs, Action action)
        {
            lock (Queue)
            {
                if (id != null) Queue.RemoveAll(e => e.Id == id); // same as the original: replaces a pending one
                Queue.Add(new Entry { Due = DXGame.Current.GameTime + delayMs, Seq = _seq++, Id = id, Action = action });
                Scheduled++;
            }
        }

        /// <summary>
        /// The end of a game is presentation: the game pauses and then shows its window after a delay (a lost game's
        /// red fade, 1 s). Game time stands still then, so scheduled on game time the window never came; keep the
        /// game's own (real-time) timer there.
        /// </summary>
        [ThreadStatic] private static int _ending;

        [HarmonyPatch]
        private static class EndingPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(ZX.ZXSystem_GameLevel), nameof(ZX.ZXSystem_GameLevel.EndGameSurvival));
                yield return AccessTools.Method(typeof(ZX.ZXSystem_GameLevel), nameof(ZX.ZXSystem_GameLevel.EndGameCampaign));
            }

            [HarmonyPrefix]
            private static void Prefix() => _ending++;

            [HarmonyFinalizer]
            private static void Finalizer() => _ending--;
        }

        [HarmonyPatch(typeof(DXHelper_Task), nameof(DXHelper_Task.ExecuteWithDelay), new[] { typeof(int), typeof(Action) })]
        private static class DelayPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(int delayMs, Action action)
            {
                if (!SimRandom.InSimulation || _ending > 0) return true;
                Schedule(null, delayMs, action);
                return false;
            }
        }

        [HarmonyPatch(typeof(DXHelper_Task), nameof(DXHelper_Task.ExecuteWithDelay), new[] { typeof(string), typeof(int), typeof(Action) })]
        private static class DelayIdPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(string id, int delayMs, Action action)
            {
                if (!SimRandom.InSimulation || _ending > 0) return true;
                Schedule(id, delayMs, action);
                return false;
            }
        }

        /// <summary>Throttle on GameTime: run now unless the same method ran less than 'time' ms of game time ago.</summary>
        [HarmonyPatch(typeof(DXHelper_Task), nameof(DXHelper_Task.ExecuteOnlyAfterTime))]
        private static class ThrottlePatch
        {
            [HarmonyPrefix]
            private static bool Prefix(Action action, int time)
            {
                if (!SimRandom.InSimulation) return true;
                double now = DXGame.Current.GameTime;
                bool run;
                lock (Queue)
                {
                    run = !LastRun.TryGetValue(action.Method, out double last) || now > last + time;
                    if (run) LastRun[action.Method] = now;
                    else Throttled++;
                }
                if (run) action();
                return false;
            }
        }
    }
}
