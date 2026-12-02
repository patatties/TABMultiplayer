using System;
using System.Drawing;
using System.IO;
using System.Linq;
using DXVision;
using DXVision.GUI;
using HarmonyLib;
using TABMultiplayer.Net;
using ZX;
using ZX.GUI;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// "Save" in the Esc menu of a session game, for the host: saves without leaving (user's request 2026-11-30;
    /// survival itself only has "Save and Exit"). Only the host saves, because the host is the one who continues the
    /// game later (Host game, that save) and sends it to the others; the clients see a message.
    ///
    /// The save runs at the end of a frame (InvokeOnFinishFrame, like the game's own 20-minute _Backup), so between two
    /// logic ticks: the file holds a consistent state. The game itself keeps running (lockstep pause rules).
    /// </summary>
    internal static class SaveButton
    {
        private static ZXButtonLink _button;
        private static DXObject _menu;

        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.ShowGameMenu))]
        private static class GameMenuPatch
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                _button = null;
                _menu = null;
                try
                {
                    if (!Lockstep.Active) return;
                    DXObject menu = DXModalScreen.CurrentModalObject;
                    DXGridLayout layout = menu?.DescendantsZAscending.OfType<DXGridLayout>().FirstOrDefault();
                    if (layout == null) { Log.Error("SaveButton: game menu layout not found"); return; }
                    AddExitButton(menu, layout);
                    if (!Lockstep.IsHost || Lockstep.PeerGone) return;
                    var button = new ZXButtonLink("Save (keep playing)");
                    button.MinTimeBetweenActivations = 5000;
                    ZXButtonLink like = layout.DescendantsZAscending.OfType<ZXButtonLink>().LastOrDefault();
                    if (like != null) button.TextRenderer = like.TextRenderer;
                    button.Activated += _ => SaveNow(menu);
                    layout.AddRow(button);
                    _button = button;
                    _menu = menu;
                }
                catch (Exception ex)
                {
                    Log.Error("SaveButton: could not add the button", ex);
                }
            }
        }

        /// <summary>
        /// "Exit (no save)" for every player of a session game (user, 2026-12-02: Save and Exit filled the save folder). After a
        /// yes, back to the main menu the way the game's own Save and Exit leaves, only without the save.
        /// </summary>
        private static void AddExitButton(DXObject menu, DXGridLayout layout)
        {
            var exit = new ZXButtonLink("Exit (no save)");
            ZXButtonLink like = layout.DescendantsZAscending.OfType<ZXButtonLink>().LastOrDefault();
            if (like != null) exit.TextRenderer = like.TextRenderer;
            exit.Activated += _ =>
            {
                try
                {
                    ZXMessageBox.AskYesNo("Exit without saving?", Lockstep.IsHost
                            ? "The game is not saved. The other players go back to the lobby."
                            : "The game is not saved by you. The host and the others play on without your colony's orders.",
                        () =>
                        {
                            Log.Info("SaveButton: exit without saving at tick " + Determinism.DeterministicClock.Ticks);
                            try { DXModalScreen.RemoveModal(menu); } catch { }
                            ZXGame.get_Current().ShowStartScreen(null, showLoadScreen: true);
                        }, () => { });
                }
                catch (Exception ex) { Log.Error("SaveButton: exit failed", ex); }
            };
            layout.AddRow(exit);
        }

        private static void SaveNow(DXObject menu)
        {
            try
            {
                DXModalScreen.RemoveModal(menu);
                _button = null;
                _menu = null;
                string name = ZXGameState.get_Current()?.Name;
                if (string.IsNullOrEmpty(name)) { Show("Could not save: this game has no name."); return; }
                Log.Info("SaveButton: saving as '" + name + "' at tick " + Determinism.DeterministicClock.Ticks);
                DXGame.Current.InvokeOnFinishFrame(() =>
                {
                    try
                    {
                        ZXGame.get_Current().SaveGame(name, null, withWaitWindow: false, readGameState: true);
                        Log.Info("SaveButton: saved at tick " + Determinism.DeterministicClock.Ticks);
                        Show("Game saved as '" + name + "'.");
                    }
                    catch (Exception ex)
                    {
                        Log.Error("SaveButton: save failed", ex);
                        Show("Saving failed: " + ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                Log.Error("SaveButton: save failed", ex);
            }
        }

        private static void Show(string message)
        {
            try { ZXSystem_GameLevel.get_Current()?.ShowMessage(message, Color.Gold, 6000); }
            catch (Exception ex) { Log.Error("SaveButton: could not show a message", ex); }
        }

        // ---------------- test hook ----------------

        private static readonly System.Diagnostics.Stopwatch Poll = System.Diagnostics.Stopwatch.StartNew();
        private static int _testStep;

        private static int _diagMessage;

        /// <summary>Test diagnostics: is the menu / message really on screen?</summary>
        internal static void LogUi(string what)
        {
            var level = ZXSystem_GameLevel.get_Current();
            var msg = Traverse.Create(level).Field("_OMessage").GetValue<DXObject>();
            string Desc(DXObject o) => o == null ? "null" : o.GetType().Name + " visible=" + o.Visible + " opacity=" + o.Opacity
                + " area=" + o.Area + " parent=" + (o.Parent?.GetType().Name ?? "none") + " inScene=" + (o.Scene != null)
                + " hiddenAncestors=" + string.Join("/", o.Ascendants.Where(a => !a.Visible || a.Opacity < 0.01f).Select(a => a.GetType().Name + "#" + a.ID));
            Log.Info("UiDiag " + what + ": level.Enabled=" + level?.Enabled + " modal=" + DXModalScreen.IsInModal
                + " | message: " + Desc(msg) + " text='" + (msg as DXTextObject)?.Text + "'"
                + " | menu: " + Desc(_menu) + " | button: " + Desc(_button));
        }

        /// <summary>
        /// run-tests.ps1 -Actions "..:1:SaveTest": the file savetest[.iN].trigger opens the Esc menu and presses our
        /// button a moment later, the same way a player does.
        /// </summary>
        private static int _escStep;
        private static long _escTick;

        [HarmonyPatch(typeof(DXGame), "SetCamera")]
        private static class FramePatch
        {
            [HarmonyPrefix] // before the logic tick starts (it runs next to the drawing)
            private static void Postfix()
            {
                if (Poll.ElapsedMilliseconds < 500) return;
                Poll.Restart();
                try
                {
                    if (_testStep == 3) LogUi("menu");
                    if (_diagMessage > 0 && --_diagMessage == 0) LogUi("message");
                    if (_testStep > 0 && ++_testStep >= 6) // about 2.5 s with the menu open (time for a screenshot)
                    {
                        _testStep = 0;
                        if (_button == null) { Log.Info("SaveTest: FAIL, no Save button in the game menu"); return; }
                        Log.Info("SaveTest: pressing '" + _button.Text + "'");
                        _button.Activate();
                        _diagMessage = 3;
                        return;
                    }
                    // EscTest: the game menu stays open for 10 s; the game must keep running (multiplayer).
                    if (_escStep > 0 && ++_escStep >= 21)
                    {
                        _escStep = 0;
                        Log.Info("EscTest: " + (Determinism.DeterministicClock.Ticks - _escTick) + " ticks ran in 10 s with the game menu open (modal "
                                 + DXModalScreen.IsInModal + ", paused " + DXGame.Current.Paused + ")");
                        DXObject open = DXModalScreen.CurrentModalObject;
                        if (open != null) DXModalScreen.RemoveModal(open);
                        return;
                    }
                    string esc = Path.Combine(ModEntry.Mod.ModPath, "esctest" + Instance.FileSuffix + ".trigger");
                    if (File.Exists(esc) && Determinism.DeterminismTest.LevelReady)
                    {
                        File.Delete(esc);
                        _escTick = Determinism.DeterministicClock.Ticks;
                        Log.Info("EscTest: opening the game menu at tick " + _escTick);
                        ZXSystem_GameLevel.get_Current()?.ShowGameMenu();
                        _escStep = 1;
                        return;
                    }
                    string path = Path.Combine(ModEntry.Mod.ModPath, "savetest" + Instance.FileSuffix + ".trigger");
                    if (!File.Exists(path) || !Determinism.DeterminismTest.LevelReady) return;
                    File.Delete(path);
                    Log.Info("SaveTest: opening the game menu");
                    ZXSystem_GameLevel.get_Current()?.ShowGameMenu();
                    _testStep = 1;
                }
                catch (Exception ex)
                {
                    _testStep = 0;
                    Log.Error("SaveTest failed", ex);
                }
            }
        }
    }
}
