using System;
using System.Diagnostics;
using DXVision;
using HarmonyLib;
using ZX;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Unattended test run: main menu -> load savegame -> unpause -> record -> close the window (like Alt+F4).
    /// With AutoRunPlay = true it stops after unpausing and leaves the game to the player (toolsplay-two.ps1).
    /// Enabled by "AutoRun = &lt;savegame&gt;" in the ini, and only while ModeSequence has steps left,
    /// so a normal game start after the test sequence is not hijacked.
    /// tools\run-tests.ps1 starts the game repeatedly.
    /// </summary>
    internal static class AutoRunner
    {
        private enum State { Off, WaitForMenu, Loading, Running, Playing, Closing, Done, Error }

        private static State _state = State.Off;
        private static string _save;
        private static bool _play; // AutoRunPlay: load, unpause, then leave the game to the player
        private static int _games = 1, _gamesDone, _stagger; // AutoSessionGames: session games back to back in this process
        private static readonly Stopwatch Timer = new Stopwatch();
        private static readonly Stopwatch Total = new Stopwatch();
        private static double MaxRunSeconds => DeterminismTest.CurrentConfig?.TestMaxRunSeconds ?? 300; // ini TestMaxRunSeconds
        private const double MaxMenuSeconds = 90;    // game start until the main menu is idle
        private const double MaxLoadingSeconds = 60; // savegame load until the level is visible
        private static string _error = "";
        private static Stopwatch _levelVisible;

        public static void Init(Config config)
        {
            _save = config.AutoRun?.Trim();
            _play = config.AutoRunPlay;
            config.AutoSessionRange(out int firstGame, out int lastGame);
            _games = lastGame - firstGame + 1;
            _stagger = config.AutoSessionGamesStagger;
            if (string.IsNullOrEmpty(_save)) return;
            if (!config.HasSequenceStepsLeft && !_play)
            {
                Log.Info("AutoRun: ModeSequence is used up, not auto-running (delete ModeSequence.state to run again)");
                return;
            }
            _state = State.WaitForMenu;
            Timer.Restart();
            Total.Restart();
            StartRepaintPump();
            Log.Info("AutoRun: will load '" + _save + "' from the main menu" + (_play ? " and leave it to the player (AutoRunPlay)" : ""));
        }

        // ---- Keep frames coming while the window is in the background ----
        // The game renders (and our clock ticks) only on WM_PAINT. A background or covered window may get
        // no paints for a long time, so the run stalls until something else makes it repaint.

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private static long _lastFrameTicks;

        // ---- Heartbeat for tools\run-tests.ps1: "<state>,<recorded ticks>" every 0.5 s, written from the frame.
        // If frames stop, the heartbeat stops too, so the script can detect a stalled run within seconds.
        private static readonly Stopwatch HeartbeatTimer = Stopwatch.StartNew();

        private static void WriteHeartbeat(bool force = false)
        {
            if (!force && HeartbeatTimer.ElapsedMilliseconds < 500) return;
            HeartbeatTimer.Restart();
            try
            {
                int tick = DeterminismTest.CurrentRecorder?.Tick ?? -1;
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(ModEntry.DataPath, "heartbeat" + Instance.FileSuffix + ".txt"),
                    _state + "," + tick + (_error.Length > 0 ? "," + _error : ""));
            }
            catch
            {
                // best effort
            }
        }

        private static void StartRepaintPump()
        {
            var thread = new System.Threading.Thread(() =>
            {
                IntPtr hwnd = IntPtr.Zero;
                System.Windows.Forms.Control form = null;
                int pending = 0;
                while (_state != State.Done)
                {
                    System.Threading.Thread.Sleep(10);
                    try
                    {
                        if (hwnd == IntPtr.Zero) hwnd = Process.GetCurrentProcess().MainWindowHandle;
                        if (form == null && hwnd != IntPtr.Zero) form = System.Windows.Forms.Control.FromHandle(hwnd);
                        long since = Stopwatch.GetTimestamp() - System.Threading.Interlocked.Read(ref _lastFrameTicks);
                        if (since <= Stopwatch.Frequency / 20) continue; // a frame within the last 50 ms: fine

                        if (form != null && !form.IsDisposed)
                        {
                            // Queue the invalidation on the game's own UI thread, so it lands between frames
                            // (InvalidateRect from this thread in the foreground showed as white flashes).
                            if (System.Threading.Interlocked.CompareExchange(ref pending, 1, 0) == 0)
                            {
                                form.BeginInvoke((Action)(() =>
                                {
                                    System.Threading.Interlocked.Exchange(ref pending, 0);
                                    form.Invalidate();
                                }));
                            }
                        }
                        else if (hwnd != IntPtr.Zero && GetForegroundWindow() != hwnd)
                        {
                            InvalidateRect(hwnd, IntPtr.Zero, false);
                        }
                    }
                    catch
                    {
                        // best effort
                    }
                }
            })
            { IsBackground = true, Name = "TABMultiplayer repaint pump" };
            thread.Start();
        }

        [HarmonyPatch(typeof(DXGame), "SetCamera")]
        private static class FramePatch
        {
            [HarmonyPrefix]
            private static void Prefix(DXGame __instance)
            {
                if (_state == State.Off || _state == State.Done) return;
                if (_state == State.Error) { WriteHeartbeat(); return; }
                System.Threading.Interlocked.Exchange(ref _lastFrameTicks, Stopwatch.GetTimestamp());
                WriteHeartbeat();
                if (DeterministicClock.PendingFrame) return; // test steps act like input: not next to a running tick
                try
                {
                    Step(__instance);
                }
                catch (Exception ex)
                {
                    Log.Error("AutoRun failed, closing", ex);
                    Close();
                }
            }
        }

        private static void Step(DXGame game)
        {
            if (_state == State.Playing) return; // the player is in charge now
            if (Total.Elapsed.TotalSeconds > MaxRunSeconds && _state != State.Closing)
            {
                Fail("timeout after " + MaxRunSeconds + " s");
                return;
            }

            switch (_state)
            {
                case State.WaitForMenu:
                    ZXGame zx = ZXGame.get_Current();
                    if (Net.Replay.Playing) { _state = State.Loading; Timer.Restart(); return; } // the replay loads the game itself
                    // The scene change into the menu must be completely finished (its last fade owns the
                    // fade callback); starting a load during it leaves the game stuck on a black screen.
                    if (Total.Elapsed.TotalSeconds > MaxMenuSeconds)
                    {
                        Fail("main menu not ready after " + MaxMenuSeconds + " s");
                        return;
                    }
                    if (!(zx?.CurrentGameSystem is ZXSystem_StartScreen) || zx.ChangingScene || zx.IsLoading)
                    {
                        Timer.Restart();
                        return;
                    }
                    if (Timer.Elapsed.TotalSeconds < 3) return; // menu idle for 3 s
                    _state = State.Loading;
                    Timer.Restart();
                    if (Net.AutoSession.Enabled || Net.Replay.Wanted)
                    {
                        Log.Info("AutoRun: main menu ready; the lobby (AutoSession) will load the game");
                        return;
                    }
                    Log.Info("AutoRun: main menu ready, loading '" + _save + "'");
                    game.InvokeOnStartFrame(() => ZXGame.get_Current().LoadGameSaved(_save));
                    return;

                case State.Loading:
                    if (!(DXScene.Current?.RootObject is DXIsometricGridObject) || (!_play && DeterminismTest.CurrentRecorder == null))
                    {
                        _levelVisible = null;
                        if (Timer.Elapsed.TotalSeconds > (Net.AutoSession.Enabled || Net.Replay.Wanted ? 240 : MaxLoadingSeconds))
                            Fail("savegame '" + _save + "' not loaded after " + MaxLoadingSeconds + " s");
                        return;
                    }
                    if (_levelVisible == null) _levelVisible = Stopwatch.StartNew();
                    if (_levelVisible.Elapsed.TotalSeconds < 2) return; // level visible for a moment, like a human
                    _levelVisible = null;
                    Log.Info("AutoRun: level loaded, unpausing");
                    game.Paused = false;
                    _state = _play ? State.Playing : State.Running;
                    if (_play) Log.Info("AutoRun: play mode, the game is yours");
                    Timer.Restart();
                    return;

                case State.Running:
                    StateRecorder recorder = DeterminismTest.CurrentRecorder;
                    if (Net.Session.Resyncing || (recorder != null && !recorder.Finished))
                    {
                        Timer.Restart();
                        WanderCamera();
                        return;
                    }
                    // ExitTest left the game for the main menu: let it finish its checks there before the window closes.
                    if (UI.SaveButton.ExitTestBusy) { Timer.Restart(); return; }
                    if (Timer.Elapsed.TotalSeconds < 1) return;
                    // AutoSessionGamesStagger: > 0 the clients leave that many seconds after the host, < 0 the host leaves later.
                    int stagger = _gamesDone + 1 < _games ? _stagger : 0;
                    double wait = stagger > 0 && Instance.Id != 1 ? stagger : stagger < 0 && Instance.Id == 1 ? -stagger : 0;
                    if (Timer.Elapsed.TotalSeconds < 1 + wait) return;
                    if (Net.AutoSession.Enabled && ++_gamesDone < _games)
                    {
                        // AutoSessionGames: leave like a player (Exit (no save) calls the same ShowStartScreen); AutoSession
                        // then opens or joins the next lobby in this same process.
                        Log.Info("AutoRun: recording of game " + _gamesDone + " of " + _games + " done, back to the main menu (as Exit (no save)) for the next game");
                        game.InvokeOnStartFrame(() => ZXGame.get_Current().ShowStartScreen(null, showLoadScreen: true));
                        _state = State.WaitForMenu;
                        Timer.Restart();
                        Total.Restart();
                        return;
                    }
                    Log.Info("AutoRun: recording done, closing the game");
                    Close();
                    return;
            }
        }

        // Camera test: the simulation must not depend on what is on screen (every player has a different camera).
        private static readonly Stopwatch CameraTimer = Stopwatch.StartNew();
        private static Random CameraRandom; // UI only; fixed path per sequence step so camera runs are reproducible
        public static int CameraMoves;
        private static long _lastFollowTick = -1;

        private static void WanderCamera()
        {
            if (DeterminismTest.CurrentConfig?.TestCameraFollowSelection == true)
            {
                // Every 30 ticks (game time, not wall time) so a run is reproducible.
                long tick = DeterministicClock.Ticks;
                if (tick == _lastFollowTick || tick % 30 != 0) return;
                _lastFollowTick = tick;
                var followed = ZX.Components.CSelectable.get_CurrentEntitySelected();
                if (followed != null) ZXSystem_GameLevel.get_Current()?.CenterCameraAtCell(followed.Cell, 30);
                return;
            }
            if (DeterminismTest.CurrentConfig?.CameraWander != true || CameraTimer.ElapsedMilliseconds < 1000) return;
            if (CameraRandom == null) CameraRandom = new Random(4242 + DeterminismTest.CurrentConfig.SequenceStep);
            CameraTimer.Restart();
            int n = DXWorldGrid.NCells;
            if (n <= 0) return;
            var cell = new System.Drawing.Point(CameraRandom.Next(n), CameraRandom.Next(n));
            ZXSystem_GameLevel.get_Current()?.CenterCameraAtCell(cell, 20 + CameraRandom.Next(40));
            CameraMoves++;
        }

        /// <summary>Unattended run went wrong: log it, tell run-tests.ps1 through the heartbeat ("Error,tick,reason") and close.</summary>
        private static void Fail(string reason)
        {
            if (_state == State.Off || _state == State.Done || _state == State.Error || _state == State.Playing) return;
            Log.Error("AutoRun: FAILED in state " + _state + ": " + reason);
            _error = (reason ?? "").Replace("\r", " ").Replace("\n", " ");
            _state = State.Error;
            WriteHeartbeat(force: true);
            if (!Process.GetCurrentProcess().CloseMainWindow()) Log.Error("AutoRun: CloseMainWindow failed");
        }

        /// <summary>Any message box during an unattended run is unexpected (load errors and the like).</summary>
        [HarmonyPatch(typeof(ZX.GUI.ZXMessageBox), nameof(ZX.GUI.ZXMessageBox.ShowOK))]
        private static class ShowOkPatch
        {
            [HarmonyPostfix]
            private static void Postfix(string title, string description) => Fail("dialog '" + title + "': " + description);
        }

        [HarmonyPatch(typeof(ZX.GUI.ZXMessageBox), nameof(ZX.GUI.ZXMessageBox.ShowMessage))]
        private static class ShowMessagePatch
        {
            [HarmonyPostfix]
            private static void Postfix(object message) => Fail("message window " + message?.GetType().Name);
        }

        private static void Close()
        {
            _state = State.Closing;
            // WM_CLOSE, the same as Alt+F4, so the game and the mod loader shut down normally.
            if (!Process.GetCurrentProcess().CloseMainWindow())
            {
                Log.Error("AutoRun: CloseMainWindow failed");
            }
            _state = State.Done;
        }
    }
}
