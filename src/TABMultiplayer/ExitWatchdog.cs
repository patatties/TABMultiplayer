using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer
{
    /// <summary>
    /// "Exit to desktop" or closing the window sometimes left the process hanging, and it had to be ended in Task Manager
    /// (user, 2026-12-02, twice). Every exit step is logged with its time, so a hang shows where it stopped. And once an exit
    /// has begun, a background thread ends the process if it still runs 15 s later: by then the game has saved its
    /// settings, the replay and the game zip (which waits at most 8 s) are done.
    /// </summary>
    internal static class ExitWatchdog
    {
        private const int LimitMs = 15000;
        private static int _started;
        private static readonly Stopwatch Since = new Stopwatch();

        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint exitCode);

        /// <summary>An exit step (any thread): logged with the time since the exit began.</summary>
        public static void Step(string what)
        {
            Start();
            try { Log.Info("Exit: " + what + " (" + Since.ElapsedMilliseconds + " ms after the exit began)"); } catch { }
        }

        private static void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) == 1) return;
            Since.Start();
            var t = new Thread(() =>
            {
                Thread.Sleep(LimitMs);
                try { Log.Info("Exit: the process still runs " + LimitMs / 1000 + " s after the exit began; ending it now"); } catch { }
                TerminateProcess(GetCurrentProcess(), 0);
            }) { IsBackground = true, Name = "TABMP exit watchdog" };
            t.Start();
        }

        [HarmonyPatch]
        private static class WindowClosingPatch
        {
            private static System.Reflection.MethodBase TargetMethod() =>
                AccessTools.Method(AccessTools.TypeByName("DXPlatform_Desktop.DXForm"), "OnClosing");

            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static void Prefix() => Step("the game window closes");

            [HarmonyPostfix]
            private static void Postfix() => Step("window closing handled");
        }

        [HarmonyPatch(typeof(DXGame), nameof(DXGame.Dispose))]
        private static class DisposePatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static void Prefix() => Step("the game shuts down (Dispose)");
        }

        public static void Install() => AppDomain.CurrentDomain.ProcessExit += (s, e) => Step("process exit (.NET shuts down)");
    }
}
