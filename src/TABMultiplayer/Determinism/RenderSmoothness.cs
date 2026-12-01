using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Threading;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Automatic check that units move smoothly on screen (the user spotted jitter by eye on 2026-11-29; this lets
    /// Claude validate it without looking). For every dynamic entity on screen, each rendered frame's drawn position
    /// is compared with the previous one. A unit walking smoothly keeps its direction from step to step; jitter shows
    /// as reversals (a step more than 120 degrees away from the previous step).
    ///
    /// Every 10 s: "RenderSmoothness: ..." in the log. Above <see cref="MaxReversalPercent"/> (with enough samples)
    /// the line is an ERROR, which run-tests.ps1 reports like a desync.
    /// </summary>
    internal static class RenderSmoothness
    {
        // Calibrated 2026-11-29 (min step 0.01): normal drawing 0.7-15.7% per 10 s depending on the scene (marching
        // troops ~1%, a base with workers up to ~16%; the drawn position equals vanilla by construction), the jitter
        // bug (simulation position drawn) 56%.
        public const double MaxReversalPercent = 30.0;
        private const int MinSamples = 2000;
        private const float MinStep = 0.01f;            // world units per frame; below this it is crowd wobble, not walking
        private const double ReversalCos = -0.5;        // cos(120 degrees)

        private sealed class Track
        {
            public PointF Last;
            public float Dx, Dy;   // last non-zero step
            public bool HasLast, HasStep, WasMoving;
        }

        private static readonly ConcurrentDictionary<ulong, Track> Tracks = new ConcurrentDictionary<ulong, Track>();
        // Calibration: the same statistic for several minimum step sizes (world units per frame).
        private static readonly float[] Thresholds = { 0.0001f, 0.002f, 0.005f, 0.01f, 0.02f };
        private static readonly long[] ThSteps = new long[5], ThReversals = new long[5];
        private static long _steps, _reversals;
        // Smooth drawing: frames in which a unit that moved in the previous frame stands still (positions that only
        // change with the 30-per-second ticks show as ~50% at 60 frames per second).
        private static long _moving, _stalls;
        private static long _totalSteps, _totalReversals;
        private static readonly Stopwatch Timer = Stopwatch.StartNew();

        public static void Reset()
        {
            Tracks.Clear();
            Interlocked.Exchange(ref _steps, 0);
            Interlocked.Exchange(ref _reversals, 0);
            Interlocked.Exchange(ref _totalSteps, 0);
            Interlocked.Exchange(ref _totalReversals, 0);
            Timer.Restart();
        }

        /// <summary>Render threads; each entity is updated by one thread per frame.</summary>
        public static void Sample(ulong id, PointF drawn)
        {
            Track t = Tracks.GetOrAdd(id, _ => new Track());
            if (!t.HasLast)
            {
                t.Last = drawn;
                t.HasLast = true;
                return;
            }
            float dx = drawn.X - t.Last.X, dy = drawn.Y - t.Last.Y;
            t.Last = drawn;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len >= MinStep && len <= 2f) { Interlocked.Increment(ref _moving); t.WasMoving = true; }
            else if (len < Thresholds[0] && t.WasMoving) { Interlocked.Increment(ref _stalls); t.WasMoving = false; }
            else t.WasMoving = false;
            if (len < Thresholds[0]) return;
            if (len > 2f) { t.HasStep = false; return; } // teleport / respawn / was off screen: not a walking step
            if (t.HasStep)
            {
                float prevLen = (float)Math.Sqrt(t.Dx * t.Dx + t.Dy * t.Dy);
                double cos = (dx * t.Dx + dy * t.Dy) / (len * prevLen);
                bool reversal = cos < ReversalCos;
                float minLen = Math.Min(len, prevLen);
                for (int i = 0; i < Thresholds.Length; i++)
                {
                    if (minLen < Thresholds[i]) break;
                    Interlocked.Increment(ref ThSteps[i]);
                    if (reversal) Interlocked.Increment(ref ThReversals[i]);
                }
                if (minLen >= MinStep)
                {
                    Interlocked.Increment(ref _steps);
                    if (reversal) Interlocked.Increment(ref _reversals);
                }
            }
            t.Dx = dx; t.Dy = dy; t.HasStep = true;
        }

        /// <summary>Main thread, once per frame (before the logic tick).</summary>
        public static void ReportIfDue()
        {
            if (Timer.Elapsed.TotalSeconds < 10) return;
            Timer.Restart();
            long steps = Interlocked.Exchange(ref _steps, 0);
            long reversals = Interlocked.Exchange(ref _reversals, 0);
            if (steps == 0) return;
            long totalSteps = Interlocked.Add(ref _totalSteps, steps);
            long totalReversals = Interlocked.Add(ref _totalReversals, reversals);
            double pct = 100.0 * reversals / steps;
            string line = string.Format(CultureInfo.InvariantCulture,
                "RenderSmoothness: {0:F2}% reversals ({1} of {2} on-screen movement steps, last 10 s); total {3:F2}% of {4}",
                pct, reversals, steps, 100.0 * totalReversals / totalSteps, totalSteps);
            var cal = new System.Text.StringBuilder(" | by min step:");
            for (int i = 0; i < Thresholds.Length; i++)
            {
                long s = Interlocked.Read(ref ThSteps[i]), r = Interlocked.Read(ref ThReversals[i]);
                cal.Append(string.Format(CultureInfo.InvariantCulture, " {0}={1:F1}%/{2}", Thresholds[i], s == 0 ? 0 : 100.0 * r / s, s));
            }
            line += cal;
            long moving = Interlocked.Exchange(ref _moving, 0), stalls = Interlocked.Exchange(ref _stalls, 0);
            if (moving + stalls > 0) line += string.Format(CultureInfo.InvariantCulture, " | stalls {0:F1}% of {1} moving frames", 100.0 * stalls / (moving + stalls), moving + stalls);
            if (steps >= MinSamples && pct > MaxReversalPercent) Log.Error(line + " -> JITTER (limit " + MaxReversalPercent + "%)");
            else Log.Info(line);
        }
    }
}
