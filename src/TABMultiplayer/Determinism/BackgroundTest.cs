using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DXPlatform_Desktop;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Test switch "TestBackground = true" (set by run-tests.ps1 and ui-check.ps1): the window runs on its own in the
    /// background, so the user can keep working on the development PC (user's base rule, 2026-12-05). Only test windows;
    /// normal play never has it on.
    /// - Windowed at TestWindowSize (default 1280x720) instead of the player's fullscreen or full-screen borderless window.
    /// - Never activated: the window is shown without activation (SW_SHOWNOACTIVATE, WS_EX_NOACTIVATE), its OnShown
    ///   Focus/Activate/BringToFront are skipped (it goes to the bottom of the z-order instead), and the engine's
    ///   "mouse over the window: Focus()" in ReadInputState is skipped. A window that never has focus never reads the real
    ///   mouse or keyboard (DXGame.ProcessInputEvents resets input while not Focused) and never clips the cursor.
    /// - Cursor clipping (LockMouseOnScreen) is off.
    /// - No sound: BASS's global stream/sample/music volumes are 0 (process-wide output level; the game's own volume
    ///   settings and sound logic stay untouched).
    /// - The player's Configuration.txt is never written (the engine saves its options on exit, here a windowed 1280x720).
    /// Running speed: a windowed, unfocused, not minimized window keeps running at full speed (DXPlatform_DirectX's
    /// Application_Idle only hides a minimized window or an unfocused fullscreen one; RepaintPump/AutoRunner keep the
    /// frames coming). So the test windows must never be minimized.
    /// </summary>
    internal static class BackgroundTest
    {
        public static bool Active { get; private set; }
        private static Size? _size;

        /// <summary>Called at mod load, before the game creates its window.</summary>
        public static void Configure(Config config)
        {
            Active = config.TestBackground;
            if (!Active) return;
            string[] wh = config.TestWindowSize.ToLowerInvariant().Split('x');
            if (wh.Length == 2 && int.TryParse(wh[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int w)
                && int.TryParse(wh[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) && w >= 320 && h >= 240)
                _size = new Size(w, h);
            Log.Info("BackgroundTest: on: windowed " + (_size.HasValue ? _size.Value.Width + "x" + _size.Value.Height : "at the player's resolution")
                     + ", never activated or raised, no cursor clipping, sound output muted, Configuration.txt not written");
        }

        private static DXScreenParameters Windowed(DXScreenParameters p)
        {
            var window = p as DXScreenParameters_Window;
            if (window != null && !window.FullBorderless && (!_size.HasValue || window.WindowArea.Size == _size.Value)) return p;
            Size size = _size ?? (p is DXScreenParameters_FullScreen f ? f.Size : window?.WindowArea.Size ?? new Size(1280, 720));
            Log.Info("BackgroundTest: screen " + (p?.ToString() ?? "default") + " -> window " + size.Width + "x" + size.Height);
            return new DXScreenParameters_Window(new Rectangle(0, 0, size.Width, size.Height)) { NScreen = p?.NScreen ?? 0 };
        }

        [HarmonyPatch(typeof(DXGame), nameof(DXGame.Run))]
        private static class RunPatch
        {
            [HarmonyPrefix]
            private static void Prefix(ref DXScreenParameters screenParametes) { if (Active) screenParametes = Windowed(screenParametes); } // sic: the engine's parameter name
        }

        [HarmonyPatch(typeof(DXGame), nameof(DXGame.SetScreenParameters))]
        private static class SetScreenPatch
        {
            [HarmonyPrefix]
            private static void Prefix(ref DXScreenParameters parameters) { if (Active) parameters = Windowed(parameters); }
        }

        [HarmonyPatch(typeof(DXGame), nameof(DXGame.SaveConfiguration))]
        private static class SaveConfigurationPatch
        {
            private static bool _logged;

            [HarmonyPrefix]
            private static bool Prefix()
            {
                if (!Active) return true;
                if (!_logged) { _logged = true; Log.Info("BackgroundTest: the game's options are not saved (Configuration.txt stays the player's)"); }
                return false;
            }
        }

        // ---- no activation ----

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_NOACTIVATE = 0x08000000L, WS_EX_APPWINDOW = 0x00040000L; // APPWINDOW: keep the taskbar button
        private const int SW_SHOW = 5, SW_SHOWNOACTIVATE = 4;

        private static void NoActivateStyle(Form form)
        {
            try
            {
                IntPtr h = form.Handle;
                long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
                if ((ex & WS_EX_NOACTIVATE) == 0) SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ex | WS_EX_NOACTIVATE | WS_EX_APPWINDOW));
            }
            catch (Exception ex) { Log.Error("BackgroundTest: no-activate style failed", ex); }
        }

        /// <summary>After the window handle exists and before it is shown (ShowDialog in Platform.Run).</summary>
        [HarmonyPatch(typeof(DXPlatform_DirectX), nameof(DXPlatform_DirectX.Init))]
        private static class PlatformInitPatch
        {
            [HarmonyPostfix]
            private static void Postfix(DXPlatform_DirectX __instance) { if (Active && __instance.Window != null) NoActivateStyle(__instance.Window); }
        }

        /// <summary>WinForms shows a form with SW_SHOW (activates) unless ShowWithoutActivation; the game's form doesn't override it.</summary>
        [HarmonyPatch]
        private static class ShowParamsPatch
        {
            private static MethodBase TargetMethod() => AccessTools.PropertyGetter(typeof(Form), "ShowParams");

            [HarmonyPostfix]
            private static void Postfix(Form __instance, ref int __result)
            {
                if (Active && __result == SW_SHOW && __instance.GetType().Name == "DXForm") __result = SW_SHOWNOACTIVATE;
            }
        }

        /// <summary>
        /// The engine's own focus grabs: DXForm.OnShown (Focus, Activate, BringToFront), ReadInputState (Focus when the real
        /// mouse is over the window), InitWindow (Focus for fullscreen/borderless), and the cursor clip in Window_Paint.
        /// </summary>
        [HarmonyPatch]
        private static class FocusGrabPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(AccessTools.TypeByName("DXPlatform_Desktop.DXForm"), "OnShown");
                yield return AccessTools.Method(typeof(DXPlatform_DirectX), nameof(DXPlatform_DirectX.ReadInputState));
                yield return AccessTools.Method(typeof(DXPlatform_DirectX), nameof(DXPlatform_DirectX.InitWindow));
                yield return AccessTools.Method(typeof(DXPlatform_DirectX), "Window_Paint");
            }

            private static readonly MethodInfo ControlFocus = AccessTools.Method(typeof(Control), nameof(Control.Focus));
            private static readonly MethodInfo FormActivate = AccessTools.Method(typeof(Form), nameof(Form.Activate));
            private static readonly MethodInfo ControlBringToFront = AccessTools.Method(typeof(Control), nameof(Control.BringToFront));
            private static readonly MethodInfo LockCursorGetter = AccessTools.PropertyGetter(typeof(DXGame), nameof(DXGame.LockCursorOnScreenBounds));

            [HarmonyTranspiler]
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            {
                int replaced = 0;
                foreach (CodeInstruction ci in instructions)
                {
                    if ((ci.opcode == OpCodes.Call || ci.opcode == OpCodes.Callvirt) && ci.operand is MethodInfo m)
                    {
                        string with = m == ControlFocus ? nameof(Focus) : m == FormActivate ? nameof(Activate)
                            : m == ControlBringToFront ? nameof(BringToFront) : m == LockCursorGetter ? nameof(LockCursor) : null;
                        if (with != null)
                        {
                            ci.opcode = OpCodes.Call; // same stack: the instance becomes the first argument
                            ci.operand = AccessTools.Method(typeof(BackgroundTest), with);
                            replaced++;
                        }
                    }
                    yield return ci;
                }
                if (replaced == 0) Log.Info("BackgroundTest: nothing to replace in " + original.DeclaringType?.Name + "." + original.Name);
            }
        }

        private static bool Focus(Control c) => Active ? false : c.Focus();

        private static void Activate(Form f) { if (!Active) f.Activate(); }

        private static void BringToFront(Control c)
        {
            if (!Active) { c.BringToFront(); return; }
            // Just shown: under every other window instead of on top of the user's work.
            if (c is Form f) NoActivateStyle(f);
            SetWindowPos(c.Handle, new IntPtr(1) /* HWND_BOTTOM */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* NOSIZE|NOMOVE|NOACTIVATE */);
            Log.Info("BackgroundTest: window shown without activation, at the bottom of the z-order");
        }

        private static bool LockCursor(DXGame game) => !Active && game.LockCursorOnScreenBounds;

        // ---- no sound ----

        /// <summary>BASS is up (SoundPlayer_Bass.Init): its global volumes to 0. Pure output level: every sound still loads,
        /// plays and ends as before (a null sound player would draw DXRandom.Global for its handles).</summary>
        [HarmonyPatch]
        private static class BassInitPatch
        {
            private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("DXVision.SoundPlayer_Bass"), "Init");

            [HarmonyPostfix]
            private static void Postfix()
            {
                if (!Active) return;
                try
                {
                    Type bass = AccessTools.TypeByName("Un4seen.Bass.Bass");
                    Type cfg = AccessTools.TypeByName("Un4seen.Bass.BASSConfig");
                    MethodInfo set = AccessTools.Method(bass, "BASS_SetConfig", new[] { cfg, typeof(int) });
                    bool ok = true;
                    foreach (int option in new[] { 4, 5, 6 }) // BASS_CONFIG_GVOL_SAMPLE, _STREAM, _MUSIC
                        ok &= (bool)set.Invoke(null, new object[] { Enum.ToObject(cfg, option), 0 });
                    Log.Info("BackgroundTest: sound muted (BASS global volumes 0" + (ok ? ")" : "; BASS refused one)"));
                }
                catch (Exception ex) { Log.Error("BackgroundTest: muting BASS failed", ex); }
            }
        }
    }
}
