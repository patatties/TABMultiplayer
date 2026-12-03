using System.Diagnostics;
using DXVision;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Every 150 ticks (5 s at full speed) one log line with the ticks and drawn frames per second, without the profiler's cost
    /// (2026-12-03, user: how many ticks and frames on 512 nightmare). Logging only: reads the clock and the scene's frame counter.
    /// </summary>
    internal static class SpeedLog
    {
        private static readonly Stopwatch Wall = Stopwatch.StartNew();
        private static long _lastTick = -1, _lastMs;
        private static int _lastFrame;

        public static void OnTickEnd(long tick)
        {
            if (tick % 150 != 0) return;
            long ms = Wall.ElapsedMilliseconds;
            int frame = DXScene.Current?.Render_Iteration ?? 0;
            if (_lastTick >= 0 && tick > _lastTick && ms > _lastMs)
            {
                double s = (ms - _lastMs) / 1000.0;
                Log.Info("Speed at tick " + tick + ": " + ((tick - _lastTick) / s).ToString("0.0") + " ticks/s, "
                         + ((frame - _lastFrame) / s).ToString("0") + " frames/s");
            }
            _lastTick = tick; _lastMs = ms; _lastFrame = frame;
        }
    }
}
