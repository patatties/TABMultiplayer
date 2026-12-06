using System;
using System.Drawing;
using System.Drawing.Imaging;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Systems;
using TABMultiplayer.Settlements;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// Other settlements' energy areas, each in that settlement's colour, whenever the game shows the own one (user,
    /// 2026-12-06: "als je je eigen energy gebied ziet, bijv bij bouwen van iets, dan is het ook handig als je in de kleur
    /// van je coop of VS mensen hun gebied ziet"). Display only: nothing here writes simulation state.
    ///
    /// How the game draws the own area: one scene object, ZXSystem_GameLevel._OMapEnergy, in the world's middle layer
    /// under the buildings. It tiles the cell picture (Images.Tiles._Cell) over the whole map and hides every cell that is
    /// black in its mask image, the minimap's energy image (one pixel per cell: white = powered, from
    /// SysMiniMapUpdater.LayerEnergy, the local player's grid via EnergyGrids.DisplayLayer). The map theme styles it
    /// (ApplyStyleToEnergyMap: opacity, hue). OnStartFrame makes it visible while placing a building, while the "show
    /// energy" key is held, or while an energy building (not the Command Center) is selected.
    ///
    /// We add the same object once per other settlement, with its own mask built from that settlement's grid
    /// (EnergyGrids.LayerOf, read only) and a cell picture in the settlement's colour, and follow the game's object: visible
    /// exactly when it is. A mask is only rebuilt when that grid changed (EnergyGrids.VersionOf), never next to a running
    /// tick (DeterministicClock.LogicOverlapping: the tick may be writing the grid). Fallen settlements are not shown.
    /// In versus an enemy's area shows only on cells the own fog of war has explored. "One settlement" and single player
    /// have one grid only: nothing is added.
    /// </summary>
    internal static class EnergyOverlays
    {
        private sealed class Overlay
        {
            public int Settlement;
            public DXObject Object;
            public DXImage Mask;
            public int Version = -1;
            public uint[,] Layer;
            public int Cells;
        }

        private static DXObject _gameObject;   // the game's _OMapEnergy the overlays belong to (a new level makes a new one)
        private static Overlay[] _overlays;
        private static bool _shown;
        private static int _frame;
        private static int _errors;

        /// <summary>Test/log: settlements whose area is on screen now, and their powered cells.</summary>
        public static string Describe()
        {
            Overlay[] list = _overlays;
            if (list == null) return "none";
            var parts = new System.Collections.Generic.List<string>();
            foreach (Overlay o in list)
                if (o != null && o.Object != null) parts.Add("s" + o.Settlement + (o.Object.Visible ? " shown " : " hidden ") + o.Cells + " cells");
            return parts.Count == 0 ? "none" : string.Join(", ", parts);
        }

        public static int VisibleCount
        {
            get
            {
                int n = 0;
                Overlay[] list = _overlays;
                if (list != null) foreach (Overlay o in list) if (o?.Object != null && o.Object.Visible) n++;
                return n;
            }
        }

        [HarmonyPatch(typeof(DXGame), "RenderFrame")]
        private static class FramePatch
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                if (_errors > 3) return;
                try { Frame(); }
                catch (Exception ex) { if (++_errors <= 3) Log.Error("EnergyOverlays: frame failed", ex); }
            }
        }

        private static void Frame()
        {
            ZXSystem_GameLevel level = Determinism.DeterminismTest.LevelReady ? ZXSystem_GameLevel.get_Current() : null;
            DXObject game = level?._OMapEnergy;
            if (game == null || game.Scene == null || !Settlements.Settlements.Active)
            {
                Drop();
                return;
            }
            if (!ReferenceEquals(game, _gameObject) || _overlays == null || _overlays.Length != Settlements.Settlements.Count + 1)
            {
                Drop();
                _gameObject = game;
                _overlays = new Overlay[Settlements.Settlements.Count + 1];
            }

            bool show = game.Visible;
            int own = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            bool fog = VersusFog.Active;
            bool refreshFog = fog && ++_frame % 30 == 0;
            int visible = 0;
            for (int s = 1; s < _overlays.Length; s++)
            {
                Overlay o = _overlays[s];
                bool wanted = show && s != own && !Defeat.HasFallen(s);
                if (!wanted)
                {
                    if (o?.Object != null) o.Object.Visible = false;
                    continue;
                }
                if (o == null) o = _overlays[s] = Create(s, game);
                if (o == null) continue;
                uint[,] layer = EnergyGrids.LayerOf(s);
                int version = EnergyGrids.VersionOf(s);
                if (layer != null && !Determinism.DeterministicClock.LogicOverlapping
                    && (version != o.Version || !ReferenceEquals(layer, o.Layer) || refreshFog))
                {
                    Fill(o, layer, fog);
                    o.Version = version;
                    o.Layer = layer;
                }
                // Not the theme's opacity (0.1 to 0.6): a faint colour would not tell the settlements apart.
                o.Object.Opacity = 0.7f;
                o.Object.Visible = o.Version >= 0;
                if (o.Object.Visible) visible++;
            }
            if ((visible > 0) != _shown)
            {
                _shown = visible > 0;
                if (_shown) Log.Info("EnergyOverlays: showing the other settlements' energy areas (" + Describe() + ")");
                else Log.Info("EnergyOverlays: hidden");
            }
        }

        private static Overlay Create(int s, DXObject game)
        {
            DXIsometricGridObject world = DXIsometricGridObject.Current;
            int n = DXWorldGrid.NCells;
            if (world == null || n <= 0) return null;
            var o = new Overlay { Settlement = s };
            o.Mask = new Bitmap(n, n, PixelFormat.Format32bppArgb);
            Color color = Colors.MapColor(s);
            var obj = new DXObject("TABMP-energy-s" + s, CellPicture(color));
            obj.ImageStyle = game.ImageStyle;
            obj.TileSize = game.TileSize;
            obj.Area = game.Area;
            obj.Z = game.Z + 1;
            obj.MaskImage = o.Mask;
            obj.MaskImageFilter = DXObject.TImageFilter.Point;
            obj.InheritImageAttributes = false;
            obj.ImageFilter = DXObject.TImageFilter.Point;
            obj.BlendMode = DXObject.TBlendMode.Normal;
            obj.PixelVisibilityMode = DXObject.TPixelVisibilityMode.Invisible;
            obj.Visible = false;
            world.IsometricMiddle.AddObject(obj);
            o.Object = obj;
            Log.Info("EnergyOverlays: overlay for settlement " + s + " in " + color.Name + " (" + n + "x" + n + " cells)");
            return o;
        }

        /// <summary>
        /// One cell in the settlement's colour: a light fill and a solid edge, so the cells read as a grid like the game's
        /// own area. Drawn in the colour itself (a tint of the game's cell picture through ColorHue/HueRotation did not show:
        /// the tiled object came out grey).
        /// </summary>
        private static DXImage CellPicture(Color color)
        {
            const int size = 20;
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(80, color));
                using (var pen = new Pen(Color.FromArgb(230, color), 2f) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset })
                    g.DrawRectangle(pen, 0, 0, size, size);
            }
            return bmp;
        }

        /// <summary>The mask: white where settlement s's grid is powered (and, in versus, explored by the own fog).</summary>
        private static int[] _pixels;

        private static void Fill(Overlay o, uint[,] layer, bool fog)
        {
            Bitmap bitmap = o.Mask.GetBitmap();
            int w = bitmap.Width, h = bitmap.Height;
            int nx = Math.Min(w, layer.GetLength(0)), ny = Math.Min(h, layer.GetLength(1));
            SysMiniMapUpdater mm = fog ? SysMiniMapUpdater.Current : null;
            if (_pixels == null || _pixels.Length != w * h) _pixels = new int[w * h];
            int[] px = _pixels;
            int white = Color.White.ToArgb(), black = Color.Black.ToArgb();
            int cells = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    // Same layout as the game's mask (OMiniMap.UpdateLayerEnergy): pixel (x, y) = cell [x, y].
                    bool on = x < nx && y < ny && layer[x, y] != 0 && (mm == null || VersusFog.IsCellExplored(mm, x, y));
                    px[y * w + x] = on ? white : black;
                    if (on) cells++;
                }
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (data.Stride == w * 4) System.Runtime.InteropServices.Marshal.Copy(px, 0, data.Scan0, w * h);
                else for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(px, y * w, data.Scan0 + y * data.Stride, w);
            }
            finally { bitmap.UnlockBits(data); }
            o.Mask.ReLoadInGPU();
            o.Cells = cells;
        }

        private static void Drop()
        {
            Overlay[] list = _overlays;
            _overlays = null;
            _gameObject = null;
            _shown = false;
            if (list == null) return;
            foreach (Overlay o in list)
            {
                if (o == null) continue;
                try { o.Object?.RemoveFromScene(); } catch { }
                try { o.Mask?.Dispose(); } catch { }
            }
        }
    }
}
