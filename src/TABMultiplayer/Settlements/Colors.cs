using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// Phase C step 7: every settlement has a colour (the lobby colour of its lowest slot; never red, that is the
    /// zombies). Looks only, nothing here touches the simulation:
    ///  - the minimap dots and selection circles of its units and buildings (ZXEntity.MinimapColor);
    ///  - a light tint on its units and buildings (SceneObject.ColorHue), unless the game is using that colour itself
    ///    (e.g. lime for a building being placed);
    ///  - veterans keep the settlement colour instead of the game's yellow veteran skin, and get a chevron floating
    ///    above them, as in C&C Generals (user, 2026-12-01).
    /// </summary>
    internal static class Colors
    {
        // Index = lobby colour (Session.ColorNames: Blue, Green, Yellow, Purple).
        private static readonly Color[] MapColors =
            { Color.FromArgb(70, 150, 255), Color.FromArgb(70, 225, 70), Color.FromArgb(255, 220, 40), Color.FromArgb(185, 95, 255) };
        private static readonly Color[] Tints =
            { Color.FromArgb(115, 160, 255), Color.FromArgb(135, 255, 135), Color.FromArgb(255, 230, 100), Color.FromArgb(195, 130, 255) }; // stronger (user, 2026-12-01)

        private static readonly Dictionary<ulong, Color> Applied = new Dictionary<ulong, Color>();
        private static readonly Dictionary<ulong, DXObject> Chevrons = new Dictionary<ulong, DXObject>();
        private static DXImage _chevron;
        private static int _frame;

        public static void Reset()
        {
            Applied.Clear();
            Chevrons.Clear();
        }

        /// <summary>Lobby colour index of a settlement: that of its lowest player slot.</summary>
        private static int ColorIndex(int settlement)
        {
            foreach (Net.Session.Slot slot in Net.Session.Slots)
                if (Settlements.SettlementOfPlayer(slot.Player) == settlement) return Math.Max(0, slot.Color) % MapColors.Length;
            return (settlement - 1) % MapColors.Length;
        }

        public static Color MapColor(int settlement) => MapColors[ColorIndex(settlement)];

        [HarmonyPatch(typeof(ZXEntity), nameof(ZXEntity.MinimapColor), MethodType.Getter)]
        private static class MinimapColorPatch
        {
            [HarmonyPostfix]
            private static void Postfix(ZXEntity __instance, ref Color? __result)
            {
                if (!Settlements.Active || !__result.HasValue || __instance._Team != ZXTeamType.Player) return;
                int s = Settlements.OwnerOf(__instance);
                if (s > 0) __result = MapColor(s);
            }
        }

        /// <summary>No yellow veteran skin in a settlement game: the chevron shows the rank.</summary>
        [HarmonyPatch(typeof(CVeteranUnit), "UpdateStyle")]
        private static class VeteranStylePatch
        {
            [HarmonyPrefix]
            private static bool Prefix() => !Settlements.Active;
        }

        /// <summary>Main thread, before drawing (no logic tick running): tints and chevrons, every 10th frame.</summary>
        [HarmonyPatch(typeof(DXGame), "RenderFrame")]
        private static class RenderFramePatch
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                if (!Settlements.Active || !Determinism.DeterminismTest.LevelReady || ++_frame % 10 != 0) return;
                try { Update(); }
                catch (Exception ex) { Log.Error("Settlements: colours failed", ex); }
            }
        }

        private static void Update()
        {
            var seen = new HashSet<ulong>();
            foreach (DXEntity d in DXGame.Current.Entities)
            {
                if (!(d is ZXEntity e) || e.Disposed || e._Team != ZXTeamType.Player) continue;
                DXObject o = e.SceneObject;
                if (o == null) continue;
                int s = Settlements.OwnerOf(e);
                if (s == 0) continue;
                seen.Add(e.ID);
                Color tint = Tints[ColorIndex(s)];
                Color now = o.ColorHue;
                bool ours = Applied.TryGetValue(e.ID, out Color before) && now.ToArgb() == before.ToArgb();
                if (ours || now.ToArgb() == Color.White.ToArgb())
                {
                    if (now.ToArgb() != tint.ToArgb()) o.ColorHue = tint;
                    Applied[e.ID] = tint;
                }
                UpdateChevron(e, o);
            }
            foreach (ulong gone in Applied.Keys.Where(id => !seen.Contains(id)).ToList()) Applied.Remove(gone);
            foreach (ulong gone in Chevrons.Keys.Where(id => !seen.Contains(id)).ToList()) RemoveChevron(gone);
        }

        // ---------------- veteran chevron ----------------

        private static void UpdateChevron(ZXEntity e, DXObject o)
        {
            bool veteran = e is Human h && h.IsVeteran;
            bool has = Chevrons.TryGetValue(e.ID, out DXObject chevron);
            if (!veteran) { if (has) RemoveChevron(e.ID); return; }
            if (has && chevron.Parent != o) { RemoveChevron(e.ID); has = false; }
            if (!has)
            {
                chevron = new DXObject { Image = ChevronImage(), InheritImageAttributes = false };
                o.AddObject(chevron);
                Chevrons[e.ID] = chevron;
            }
            // In the sprite's own (isometric screen) units: the frame is much bigger than the soldier in the middle of it.
            float w = o.Width * 0.34f;
            chevron.Width = w;
            chevron.Height = w * 0.75f;
            chevron.Center = new PointF(o.Width / 2f, o.Height * 0.13f);
        }

        private static void RemoveChevron(ulong id)
        {
            if (!Chevrons.TryGetValue(id, out DXObject chevron)) return;
            Chevrons.Remove(id);
            try { chevron.Parent?.RemoveObject(chevron); }
            catch (Exception ex) { Log.Error("Settlements: removing a chevron failed", ex); }
        }

        /// <summary>Two gold chevrons with a dark outline (drawn once).</summary>
        private static DXImage ChevronImage()
        {
            if (_chevron != null) return _chevron;
            _chevron = DXImage.FromFunction(() =>
            {
                var bmp = new Bitmap(64, 48);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    foreach (int top in new[] { 4, 22 })
                    {
                        PointF[] v = { new PointF(6, top + 18), new PointF(32, top), new PointF(58, top + 18) };
                        using (var outline = new Pen(Color.FromArgb(220, 30, 20, 0), 12f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLines(outline, v);
                        using (var gold = new Pen(Color.FromArgb(255, 255, 205, 60), 7f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLines(gold, v);
                    }
                }
                return bmp;
            });
            return _chevron;
        }
    }
}
