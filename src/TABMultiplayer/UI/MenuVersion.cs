using System;
using System.Drawing;
using System.Globalization;
using DXVision;
using HarmonyLib;
using ZX;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// The mod's version, small, next to the game's own version text in the main menu ("@Version", which the mod loader
    /// already extends with its own line): "TAB Multiplayer build-20261205-2117" for a released build, else
    /// "TAB Multiplayer dev build 9F5A292A125F". For troubleshooting and tests (user base rule, 2026-12-05).
    /// UI only: it never touches simulation state. It is a child of the start screen clip, so it lives exactly as long as
    /// the start screen and is there again every time the player returns to the menu.
    /// </summary>
    internal static class MenuVersion
    {
        private static DXTextObject _text;

        internal static string Text() =>
            "TAB Multiplayer " + (BuildInfo.Release is string r ? r : "dev build " + BuildInfo.Id);

        [HarmonyPatch(typeof(ZXSystem_StartScreen), nameof(ZXSystem_StartScreen.OnLoad))]
        private static class OnLoadPatch
        {
            [HarmonyPostfix]
            private static void Postfix(ZXSystem_StartScreen __instance)
            {
                try { Create(__instance); }
                catch (Exception ex) { Log.Error("MenuVersion: could not show the mod version in the main menu", ex); }
            }
        }

        /// <summary>The game fades its version text in 2 s after the menu appears; ours does the same, so it never shows alone.</summary>
        [HarmonyPatch(typeof(ZXSystem_StartScreen), nameof(ZXSystem_StartScreen.ShowScene))]
        private static class ShowScenePatch
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                DXTextObject t = _text;
                if (t == null) return;
                try
                {
                    t.Visible = false;
                    t.Opacity = 0f;
                    DXHelper_Task.ExecuteWithDelay(2000, () =>
                    {
                        t.Opacity = 0f;
                        t.Animation.MakeObjectVisible = true;
                        t.Animation.NewClip().NewTransition(500).RangeOpacity = new DXRange<float?>(1f);
                    });
                }
                catch (Exception ex) { Log.Error("MenuVersion: fade-in failed", ex); }
            }
        }

        private static void Create(ZXSystem_StartScreen screen)
        {
            _text = null;
            DXObject_ProjectClip clip = screen._OStartScreen;
            if (clip == null) return;
            DXObject version = clip.ObjectByID("@Version");
            DXObject parent = version?.Parent ?? clip;
            string text = Text();
            float u = DXScene.ScreenVirtualUnit;

            // The game's own version font and alignment when we can read them; otherwise the small interface font, bottom-right.
            var vt = version as DXTextObject;
            ContentAlignment valign = vt?.TextRenderer?.TextAlign ?? ContentAlignment.BottomRight;
            ContentAlignment halign = Horizontal(valign);
            DXTextRenderer renderer = (vt?.TextRenderer ?? TextTemplates.Interface.get_Normal()).GetNewStyle(null, halign);

            var t = new DXTextObject
            {
                TextRenderer = renderer,
                Text = text,
                Clip = false,
                MouseClickInteractionEnabled = false,
                ColorHue = Color.LightGray,
            };

            string where;
            if (version != null)
            {
                RectangleF a = version.Area;
                t.Width = Math.Max(a.Width, u * 300f);
                t.SetHeightAutomatically();
                float h = t.Height;
                // Where the version text really is: the loader doubled the area's height for its own line (half = one line), and an
                // "update available" hint adds a third line that can run past the area, depending on the vertical alignment.
                int lines = string.IsNullOrEmpty(vt?.Text) ? 2 : vt.Text.Trim('\r', '\n').Split('\n').Length;
                float lineH = a.Height / 2f;
                float textTop, textBottom;
                switch (valign)
                {
                    case ContentAlignment.TopLeft: case ContentAlignment.TopCenter: case ContentAlignment.TopRight:
                        textTop = a.Top; textBottom = Math.Max(a.Bottom, a.Top + lines * lineH); break;
                    case ContentAlignment.BottomLeft: case ContentAlignment.BottomCenter: case ContentAlignment.BottomRight:
                        textBottom = a.Bottom; textTop = Math.Min(a.Top, a.Bottom - lines * lineH); break;
                    default:
                        float mid = a.Top + a.Height / 2f;
                        textTop = Math.Min(a.Top, mid - lines * lineH / 2f); textBottom = Math.Max(a.Bottom, mid + lines * lineH / 2f); break;
                }
                // Under the game's version if there is room on screen, else just above it.
                float gap = u * 2f;
                float y = textBottom + gap + h <= parent.Height ? textBottom + gap : textTop - gap - h;
                float x = halign == ContentAlignment.MiddleRight ? a.Right - t.Width
                        : halign == ContentAlignment.MiddleCenter ? a.Left + a.Width / 2f - t.Width / 2f
                        : a.Left;
                t.Location = new PointF(x, y);
                where = (y >= textBottom ? "below" : "above") + " the game's version";
            }
            else
            {
                // No version text found (another clip layout): the bottom-right corner of the start screen.
                t.Width = u * 400f;
                t.SetHeightAutomatically();
                t.Location = new PointF(parent.Width - t.Width - u * 10f, parent.Height - t.Height - u * 6f);
                where = "bottom-right corner";
            }
            parent.AddObject(t);
            _text = t;

            DXObject changes = clip.ObjectByID("@ViewChanges");
            string overlap = changes != null && changes.Area.IntersectsWith(t.Area) ? " OVERLAPS @ViewChanges " + Rect(changes.Area) : "";
            Log.Info("MenuVersion: shown '" + text + "' at " + F(t.Location.X) + "," + F(t.Location.Y)
                     + " (" + where + ", size " + F(t.Width) + "x" + F(t.Height) + ", @Version " + (version != null ? Rect(version.Area) : "missing")
                     + ", align " + valign + ", screen " + F(parent.Width) + "x" + F(parent.Height) + ")" + overlap);
        }

        private static ContentAlignment Horizontal(ContentAlignment a)
        {
            switch (a)
            {
                case ContentAlignment.TopLeft: case ContentAlignment.MiddleLeft: case ContentAlignment.BottomLeft: return ContentAlignment.MiddleLeft;
                case ContentAlignment.TopCenter: case ContentAlignment.MiddleCenter: case ContentAlignment.BottomCenter: return ContentAlignment.MiddleCenter;
                default: return ContentAlignment.MiddleRight;
            }
        }

        private static string F(float v) => v.ToString("0", CultureInfo.InvariantCulture);
        private static string Rect(RectangleF r) => F(r.X) + "," + F(r.Y) + " " + F(r.Width) + "x" + F(r.Height);
    }
}
