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
                        Log.Info("HoverTest: done, " + _calls + " input passes, " + _notOwn + " of them with another settlement's economy loaded");
                        _at = null;
                        return;
                    }
                    _calls++;
                    int own = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
                    if (own > 0 && Settlements.Economy.Loaded != own) _notOwn++;
                    __instance.InputState.Mouse.Position = _at.Value;
                    UpdateObjectCursor(__instance, _at.Value);
                }
                catch (Exception ex) { Log.Error("HoverTest failed", ex); _at = null; }
            }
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
