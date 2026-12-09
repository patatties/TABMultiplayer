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
    ///
    /// 2026-12-10, still hanging on "Exit to desktop" from the main menu (user: wait until Windows says "not responding").
    /// The watchdog thread cannot help there: once .NET has run its ProcessExit handlers, ExitProcess kills every other
    /// thread first and then tears down the native DLLs (Steam's among them), and that teardown is where the 2026-11-29
    /// dump hung. Steam lobby searches (the lobby browser) register Steam call results too, so the old "only after a P2P
    /// session" rule no longer covers it. So now: the game window is hidden as soon as the game shuts down (Dispose: the
    /// player sees it close at once, and Windows never marks a hidden window "not responding"), and the last ProcessExit
    /// handler ends the process with TerminateProcess, skipping the native teardown. By then the game has saved its settings
    /// (Dispose) and our log is written (every line is appended at once).
    /// </summary>
    internal static class ExitWatchdog
    {
        private const int LimitMs = 15000;
        private static int _started;
        private static readonly Stopwatch Since = new Stopwatch();

        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint exitCode);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        /// <summary>
        /// Ends the process now, skipping the native DLL teardown that could hang. Only from a ProcessExit handler
        /// (.NET's own exit work is done then) or after the exit has stalled.
        /// </summary>
        public static void EndProcess(string why)
        {
            try { Log.Info("Exit: ending the process (" + why + ", " + Since.ElapsedMilliseconds + " ms after the exit began)"); } catch { }
            TerminateProcess(GetCurrentProcess(), 0);
        }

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
            // Registered now, so after every other ProcessExit handler (the mod loader's, SteamNet's): it runs last.
            // (When the first step comes from ProcessExit itself, this one does not run any more; SteamNet's ends the process.)
            try { AppDomain.CurrentDomain.ProcessExit += (s, e) => EndProcess("all exit handlers done"); } catch { }
            var t = new Thread(() =>
            {
                Thread.Sleep(LimitMs);
                EndProcess("it still runs " + LimitMs / 1000 + " s after the exit began");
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
            private static void Prefix()
            {
                Step("the game shuts down (Dispose)");
                HideWindow();
            }
        }

        /// <summary>The player sees the game close at once, whatever the shutdown still does (on the window's own thread).</summary>
        private static void HideWindow()
        {
            try
            {
                IntPtr window = Process.GetCurrentProcess().MainWindowHandle;
                if (window != IntPtr.Zero && ShowWindow(window, 0 /* SW_HIDE */)) Step("game window hidden");
            }
            catch { }
        }

        public static void Install() => AppDomain.CurrentDomain.ProcessExit += (s, e) => Step("process exit (.NET shuts down)");
    }
}
