using System;
using System.Diagnostics;
using System.Threading;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Net
{
    /// <summary>
    /// Keeps frames coming while this game window is in the background during multiplayer (lobby or game).
    /// The game renders, and runs its frame logic (our lobby messages, lockstep, clock), only on WM_PAINT; a
    /// background window may get none for a long time. In a lobby that froze the host (a join was handled 18 s
    /// late, 2026-11-29); in a game one alt-tabbed player would stall everyone (lockstep waits).
    /// When no frame ran for 50 ms, the window is invalidated on its own UI thread. Same idea as AutoRunner's pump
    /// for unattended tests.
    /// </summary>
    internal static class RepaintPump
    {
        private static long _lastFrameTicks;
        private static bool _started;

        private static bool Needed => Session.Current != Session.Phase.Idle || Lockstep.Active;

        [HarmonyPatch(typeof(DXGame), "SetCamera")]
        private static class FramePatch
        {
            [HarmonyPrefix]
            private static void Prefix() => Interlocked.Exchange(ref _lastFrameTicks, Stopwatch.GetTimestamp());
        }

        public static void Start()
        {
            if (_started) return;
            _started = true;
            new Thread(() =>
            {
                IntPtr hwnd = IntPtr.Zero;
                System.Windows.Forms.Control form = null;
                int pending = 0;
                while (true)
                {
                    try
                    {
                        // Also while a test command waits (ui-check.ps1): an idle background window on the menu draws no frames.
                        if (!Needed && !System.IO.File.Exists(System.IO.Path.Combine(ModEntry.Mod.ModPath, "uicmd" + Instance.FileSuffix + ".trigger"))) { Thread.Sleep(200); continue; }
                        Thread.Sleep(10);
                        if (hwnd == IntPtr.Zero) hwnd = Process.GetCurrentProcess().MainWindowHandle;
                        if (form == null && hwnd != IntPtr.Zero) form = System.Windows.Forms.Control.FromHandle(hwnd);
                        long since = Stopwatch.GetTimestamp() - Interlocked.Read(ref _lastFrameTicks);
                        if (since <= Stopwatch.Frequency / 20) continue; // a frame within the last 50 ms: fine
                        if (form != null && !form.IsDisposed && Interlocked.CompareExchange(ref pending, 1, 0) == 0)
                        {
                            form.BeginInvoke((Action)(() =>
                            {
                                Interlocked.Exchange(ref pending, 0);
                                form.Invalidate();
                            }));
                        }
                    }
                    catch
                    {
                        Thread.Sleep(100); // best effort
                    }
                }
            }) { IsBackground = true, Name = "TABMultiplayer multiplayer repaint pump" }.Start();
        }
    }
}
