using System;
using System.Drawing;
using DXVision;
using DXVision.GUI;
using HarmonyLib;
using ZX;
using ZX.GUI;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// A "Multiplayer" tab in the game's Options window (user, 2026-12-02): settings about how the game runs on this PC,
    /// not part of a lobby. Each one is written into TABMultiplayer.ini at once and applies from the next game.
    /// </summary>
    internal static class OptionsPage
    {
        private static ZXWindowTab _lastWindow;

        /// <summary>The newest tab window: the Options window right after ShowOptionsWindow made it.</summary>
        [HarmonyPatch(typeof(ZXWindowTab), MethodType.Constructor, typeof(string))]
        private static class WindowPatch
        {
            [HarmonyPostfix]
            private static void Postfix(ZXWindowTab __instance) => _lastWindow = __instance;
        }

        [HarmonyPatch(typeof(ZXGame), nameof(ZXGame.ShowOptionsWindow))]
        private static class OptionsPatch
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                try { if (_lastWindow != null) AddPage(_lastWindow); }
                catch (Exception ex) { Log.Error("OptionsPage: could not add the Multiplayer tab", ex); }
            }
        }

        /// <summary>ui-check command "options": opens the Options window on its last tab (Multiplayer).</summary>
        internal static void ShowForTest()
        {
            ZXGame.get_Current()?.ShowOptionsWindow();
            if (_lastWindow != null) _lastWindow.TabControl.SelectedIndex = 99; // clamped to the last page
        }

        private static void AddPage(ZXWindowTab window) => Build(window.AddPage("Multiplayer").Panel);

        /// <summary>The settings rows on a tab page: in the game's Options window and in the Multiplayer window (user, 2026-12-02).</summary>
        internal static void Build(DXScrollablePanel panel)
        {
            DXObject c = panel.Content;
            float u = DXScene.ScreenVirtualUnit, w = panel.ContentWidth, y = u * 5f;

            var title = new DXTextObject
            {
                TextRenderer = TextTemplates.Interface.get_TitleSmall().GetNewStyle(null, ContentAlignment.MiddleLeft),
                Text = "How multiplayer runs on this PC",
                MouseClickInteractionEnabled = false,
            };
            title.Width = w;
            title.SetHeightAutomatically();
            title.Location = new PointF(0, y);
            c.AddObject(title);
            y += u * 32f;

            float rowW = w * 0.75f, labelW = rowW * 0.38f, rowH = u * 22f, descH = u * 28f, step = rowH + descH + u * 10f;

            OptionBox drawing = null, smooth = null, update = null;
            void Refresh()
            {
                Config now = Config.Load(ModEntry.Mod.ModPath);
                drawing.Set(new[] { "Tied to the tick (stable)", "Apart from the tick (experimental)" }, now.DecoupledDrawing ? 1 : 0, true, true,
                    now.DecoupledDrawing
                        ? "Frames are drawn while a slow tick still runs: more frames per second on busy maps. Experimental: it can still desync now and then."
                        : "Every frame waits for its tick: frames per second follow the game's speed. The tested, safe setting.");
                smooth.Set(new[] { "On", "Off" }, now.SmoothDrawing ? 0 : 1, true, true,
                    now.SmoothDrawing ? "Units are drawn between two ticks, so they move smoothly at any frame rate."
                                      : "Units are drawn where the last tick left them (they move in small steps).");
                update.Set(new[] { "On", "Off" }, now.AutoUpdate ? 0 : 1, true, true,
                    now.AutoUpdate ? "At game start the mod installs a newer release by itself (friends stay on the same build)."
                                   : "No automatic updates: a game with friends on a newer build is refused.");
            }
            void Pick(string key, string value) { Config.SetValue(ModEntry.Mod.ModPath, key, value); Refresh(); }

            drawing = new OptionBox(c, 0, y, rowW, labelW, rowH, "Drawing", i => Pick("DecoupledDrawing", i == 1 ? "true" : "false"), descH);
            y += step;
            smooth = new OptionBox(c, 0, y, rowW, labelW, rowH, "Smooth units", i => Pick("SmoothDrawing", i == 0 ? "true" : "false"), descH);
            y += step;
            update = new OptionBox(c, 0, y, rowW, labelW, rowH, "Auto update", i => Pick("AutoUpdate", i == 0 ? "true" : "false"), descH);
            y += step;

            var note = new DXTextObject
            {
                TextRenderer = TextTemplates.Interface.get_Normal().GetNewStyle(null, ContentAlignment.TopLeft),
                Text = "Changes apply from the next game. Lobby settings (map, mode, resources, performance) are chosen by the host in the lobby.",
                MouseClickInteractionEnabled = false,
                ColorHue = Color.LightGray,
            };
            note.Width = w;
            note.SetHeightAutomatically();
            note.Location = new PointF(0, y);
            c.AddObject(note);

            Refresh();
        }
    }
}
