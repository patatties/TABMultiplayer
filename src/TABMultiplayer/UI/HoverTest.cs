using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// run-tests.ps1 -Actions "..:N:Hover-x-y": the file hovertest[.iN].trigger holds "x,y" (percent of the drawn area).
    /// For 4 s the mouse stands there for the game's own input handling: after every ProcessInputEvents (also the one at
    /// the end of FinishFrame) the object under it is updated, as a real hover does. Test windows have no focus, so
    /// the game ignores the real cursor there. Logs which settlement the economy had loaded during those calls
    /// (friend game 2026-12-02: the host's build categories vanished on mouse over).
    /// </summary>
    internal static class HoverTest
    {
        private static readonly Action<DXGame, Point> UpdateObjectCursor =
            AccessTools.MethodDelegate<Action<DXGame, Point>>(AccessTools.Method(typeof(DXGame), "UpdateObjectCursor"));

        private static Point? _at;
        private static double _until;
        private static int _calls, _notOwn;
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        private static readonly System.Diagnostics.Stopwatch Poll = System.Diagnostics.Stopwatch.StartNew();

        [HarmonyPatch(typeof(DXGame), nameof(DXGame.ProcessInputEvents))]
        private static class InputPatch
        {
            [HarmonyPostfix]
            private static void Postfix(DXGame __instance)
            {
                try
                {
                    if (Poll.ElapsedMilliseconds > 500) { Poll.Restart(); CheckTrigger(__instance); }
                    if (_at == null) return;
                    if (Clock.Elapsed.TotalSeconds > _until)
                    {
                        if (_probeName == null) Log.Info("HoverTest: done, " + _calls + " input passes, " + _notOwn + " of them with another settlement's economy loaded");
                        _probeName = null;
                        _at = null;
                        return;
                    }
                    _calls++;
                    int own = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
                    if (own > 0 && Settlements.Economy.Loaded != own) _notOwn++;
                    __instance.InputState.Mouse.Position = _at.Value;
                    UpdateObjectCursor(__instance, _at.Value);
                    if (_probeAt > 0 && Clock.Elapsed.TotalSeconds >= _probeAt) ProbeNow(__instance, _at.Value);
                    if (_releaseAt > 0 && !__instance.InputState.Mouse.Buttons.Contains(DXMouseState.TButton.Left))
                        __instance.InputState.Mouse.Buttons.Add(DXMouseState.TButton.Left); // held down meanwhile
                    if (_releaseAt > 0 && Clock.Elapsed.TotalSeconds >= _releaseAt)
                    {
                        _releaseAt = 0;
                        Log.Info("UI probe: before release, " + DescribeMouseObject());
                        __instance.InputState.Mouse.Buttons.Remove(DXMouseState.TButton.Left);
                        __instance.InputStateLastFrame.Mouse.Buttons.Add(DXMouseState.TButton.Left);
                        MouseUp(__instance, DXMouseState.TButton.Left, _at.Value);
                        __instance.InputStateLastFrame.Mouse.Buttons.Remove(DXMouseState.TButton.Left);
                        Log.Info("UI probe: released");
                    }
                }
                catch (Exception ex) { Log.Error("HoverTest failed", ex); _at = null; }
            }
        }

        private static readonly Action<DXGame, DXMouseState.TButton, Point> MouseDown =
            AccessTools.MethodDelegate<Action<DXGame, DXMouseState.TButton, Point>>(AccessTools.Method(typeof(DXGame), "ProcessMouseDown"));
        private static readonly Action<DXGame, DXMouseState.TButton, Point> MouseUp =
            AccessTools.MethodDelegate<Action<DXGame, DXMouseState.TButton, Point>>(AccessTools.Method(typeof(DXGame), "ProcessMouseUp"));

        /// <summary>
        /// ui-check "probe x y" / "click x y" (percent of the drawn area): the mouse stands there for 1.5 s (the game finds the
        /// object under the mouse while drawing, so it needs a frame or two), then the object the game found is logged with
        /// its parents, and for a click the left button is pressed and released there through the game's own handlers
        /// (2026-12-02: the lobby buttons did not react in their middle).
        /// </summary>
        public static void Probe(float px, float py, bool click, bool tap = false)
        {
            Rectangle area = DXGame.Current.ScreenParameters.RenderArea;
            _at = new Point((int)(area.Width * px / 100f), (int)(area.Height * py / 100f));
            _until = Clock.Elapsed.TotalSeconds + 1.5;
            _probeAt = Clock.Elapsed.TotalSeconds + 0.6;
            _probeClick = click;
            _probeTap = tap;
            _probeName = px + "%," + py + "%";
            _calls = _notOwn = 0;
        }

        private static double _probeAt;
        private static double _releaseAt;

        private static string DescribeMouseObject()
        {
            DXObject o = DXScene.Current?.CurrentObjectAtMouse;
            return o == null ? "nothing under the mouse" : "under the mouse: " + o.GetType().Name + (o is DXVision.GUI.DXTextButton b ? " '" + b.Text + "' pressed=" + b.Pressed : o is DXTextObject t ? " '" + t.Text + "'" : "");
        }
        private static bool _probeClick;
        private static bool _probeTap;
        private static string _probeName;

        private static void ProbeNow(DXGame game, Point p)
        {
            _probeAt = 0;
            DXObject o = DXScene.Current?.CurrentObjectAtMouse;
            var chain = new System.Text.StringBuilder();
            for (DXObject x = o; x != null && chain.Length < 1500; x = x.Parent)
            {
                string text = x is DXTextObject t ? t.Text : x is DXVision.GUI.DXTextButton b ? b.Text : null;
                chain.Append(" < ").Append(x.GetType().Name).Append(" [").Append(x.ID).Append(" ").Append(x.Area.ToString()).Append("]");
                if (!string.IsNullOrEmpty(text)) chain.Append(" '").Append(text.Length > 30 ? text.Substring(0, 30) : text).Append('\'');
            }
            Log.Info("UI probe at " + _probeName + " " + p + ": " + (o == null ? "nothing" : chain.ToString().Substring(3)));
            if (!_probeClick) return;
            // The game only passes a press on while the left button is down, and a release when it was down the frame before.
            game.InputState.Mouse.Buttons.Add(DXMouseState.TButton.Left);
            MouseDown(game, DXMouseState.TButton.Left, p);
            game.InputState.Mouse.Buttons.Remove(DXMouseState.TButton.Left);
            if (_probeTap)
            {
                game.InputStateLastFrame.Mouse.Buttons.Add(DXMouseState.TButton.Left);
                MouseUp(game, DXMouseState.TButton.Left, p);
                game.InputStateLastFrame.Mouse.Buttons.Remove(DXMouseState.TButton.Left);
                Log.Info("UI probe: tapped");
                return;
            }
            _releaseAt = Clock.Elapsed.TotalSeconds + 0.2; // released a few frames later, like a real click
            Log.Info("UI probe: pressed; " + DescribeMouseObject());
        }

        private static void CheckTrigger(DXGame game)
        {
            string path = Path.Combine(ModEntry.Mod.ModPath, "hovertest" + Instance.FileSuffix + ".trigger");
            if (!File.Exists(path) || !Determinism.DeterminismTest.LevelReady) return;
            string[] f = File.ReadAllText(path).Trim().Split(',');
            File.Delete(path);
            Rectangle area = game.ScreenParameters.RenderArea;
            float px = float.Parse(f[0], CultureInfo.InvariantCulture), py = float.Parse(f[1], CultureInfo.InvariantCulture);
            _at = new Point((int)(area.Width * px / 100f), (int)(area.Height * py / 100f));
            _until = Clock.Elapsed.TotalSeconds + 4;
            _calls = _notOwn = 0;
            Log.Info("HoverTest: mouse at " + px + "%," + py + "% = " + _at.Value + " for 4 s");
        }
    }
}
