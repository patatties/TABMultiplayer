using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Research log for drawing apart from the tick (user, 2026-12-02: scrolling not smooth, 60 frames/s on nightmare): how
    /// even the time between drawn frames is. The camera scrolls by the previous frame's duration, so uneven frames make it
    /// jerk. Every 10 s one "FramePacing" line: intervals (median, 95%, max), per frame kind, the tick-finish time on the
    /// main thread (physics, finish frame) and the jitter (mean change between two following intervals).
    /// </summary>
    internal static class FramePacing
    {
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static readonly List<double> Intervals = new List<double>();
        private static readonly double[] KindSum = new double[3];
        private static readonly int[] KindCount = new int[3];
        private static double _last = -1, _lastInterval = -1, _jitterSum, _completeSum, _completeMax, _windowStart;
        private static int _jitterN, _completes;
        private static bool _completedThisFrame;

        /// <summary>Start of a drawn frame. <paramref name="lastWasPending"/>: the frame before drew next to a running tick.</summary>
        internal static void FrameStart(bool lastWasPending)
        {
            double now = Clock.Elapsed.TotalMilliseconds;
            if (_last >= 0)
            {
                double interval = now - _last;
                Intervals.Add(interval);
                int kind = _completedThisFrame ? 2 : lastWasPending ? 1 : 0;
                KindSum[kind] += interval;
                KindCount[kind]++;
                if (_lastInterval >= 0) { _jitterSum += Math.Abs(interval - _lastInterval); _jitterN++; }
                _lastInterval = interval;
            }
            else _windowStart = now;
            _last = now;
            _completedThisFrame = false;
            if (now - _windowStart >= 10000) Report(now);
        }

        private static double _renderStart, _renderSumPending, _renderSumReal, _cullSum, _snapSum;
        private static int _renderNPending, _renderNReal, _cullN, _snapN;

        internal static void Cull(double ms) { _cullSum += ms; _cullN++; }
        internal static void Snap(double ms) { _snapSum += ms; _snapN++; }

        /// <summary>Time of the scene drawing itself (DXScene.RenderScene), per frame kind.</summary>
        [HarmonyLib.HarmonyPatch(typeof(DXVision.DXScene), nameof(DXVision.DXScene.RenderScene))]
        private static class RenderTimePatch
        {
            [HarmonyLib.HarmonyPrefix]
            private static void Prefix() { if (DeterministicClock.DecoupledDrawing) _renderStart = Clock.Elapsed.TotalMilliseconds; }

            [HarmonyLib.HarmonyPostfix]
            private static void Postfix()
            {
                if (!DeterministicClock.DecoupledDrawing || _renderStart <= 0) return;
                double ms = Clock.Elapsed.TotalMilliseconds - _renderStart;
                _renderStart = 0;
                if (DeterministicClock.PendingFrame) { _renderSumPending += ms; _renderNPending++; }
                else { _renderSumReal += ms; _renderNReal++; }
            }
        }

        internal static void Completed(double ms)
        {
            _completedThisFrame = true;
            _completeSum += ms;
            _completeMax = Math.Max(_completeMax, ms);
            _completes++;
        }

        private static void Report(double now)
        {
            if (Intervals.Count > 0)
            {
                var sorted = Intervals.OrderBy(x => x).ToList();
                string F(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
                string Kind(int k) => KindCount[k] == 0 ? "-" : F(KindSum[k] / KindCount[k]) + "ms x" + KindCount[k];
                Log.Info("FramePacing: " + Intervals.Count + " frames in " + F((now - _windowStart) / 1000) + " s ("
                         + F(Intervals.Count * 1000 / (now - _windowStart)) + " fps), interval median " + F(sorted[sorted.Count / 2])
                         + " / 95% " + F(sorted[(int)(sorted.Count * 0.95)]) + " / max " + F(sorted[sorted.Count - 1])
                         + " ms, jitter " + F(_jitterN == 0 ? 0 : _jitterSum / _jitterN) + " ms | normal " + Kind(0)
                         + ", drawing-only " + Kind(1) + ", tick finish " + Kind(2) + " | tick finish on main "
                         + F(_completes == 0 ? 0 : _completeSum / _completes) + " ms avg, " + F(_completeMax) + " max, x" + _completes
                         + " | cap " + F(DeterministicClock.PendingFrameMs) + " ms | scene drawing: drawing-only "
                         + (_renderNPending == 0 ? "-" : F(_renderSumPending / _renderNPending) + " ms x" + _renderNPending)
                         + ", real " + (_renderNReal == 0 ? "-" : F(_renderSumReal / _renderNReal) + " ms x" + _renderNReal)
                         + " | cull " + (_cullN == 0 ? "off" : F(_cullSum / _cullN) + " ms") + ", snapshot "
                         + (_snapN == 0 ? "-" : F(_snapSum / _snapN) + " ms"));
            }
            _renderSumPending = _renderSumReal = _cullSum = _snapSum = 0;
            _renderNPending = _renderNReal = _cullN = _snapN = 0;
            Intervals.Clear();
            Array.Clear(KindSum, 0, 3);
            Array.Clear(KindCount, 0, 3);
            _jitterSum = _completeSum = _completeMax = 0;
            _jitterN = _completes = 0;
            _windowStart = now;
        }
    }
}
