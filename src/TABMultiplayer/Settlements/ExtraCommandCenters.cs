using System;
using System.Drawing;
using System.Linq;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Entities;
using ZX.GameSystems;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// A new map with several settlements: one Command Center (plus the game's start army of 4 Rangers and 1 Soldier)
    /// per extra settlement. ZXLevelGenerator.Create places one Command Center near the centre and keeps a map of free
    /// cells ("wAccesible"). Our hook is its first GetCellNearPoint call, where it puts the start army next to that
    /// Command Center: villages, resources and ruins are on the map by then, the zombies are not yet. There we place
    /// the extra Command Centers on free cells reachable from the first one (the generator already zeroed unreachable
    /// cells), mark them taken, and clear a circle around them the way the generator keeps weak zombies away from its
    /// own Command Center. Runs in level-load scope (seeded), so every player gets the same map.
    /// </summary>
    internal static class ExtraCommandCenters
    {
        private static bool _generating;
        private static int _settlements;
        private static int _seed;
        private static ZXMapThemeType _theme;
        private static ZXMapDrawer _drawer;
        private static int _nCells;
        private static bool _placed, _inside;

        public static void Begin(int settlements, int seed, ZXMapThemeType theme)
        {
            _generating = settlements > 1;
            _settlements = settlements;
            _seed = seed;
            _theme = theme;
            _drawer = null;
        }

        public static void End()
        {
            _generating = false;
            _drawer = null;
        }

        /// <summary>A new ZXMapDrawer = a new attempt of the generator (it starts over with another seed when the map is bad).</summary>
        [HarmonyPatch(typeof(ZXMapDrawer), MethodType.Constructor, new[] { typeof(int) })]
        private static class DrawerPatch
        {
            [HarmonyPostfix]
            private static void Postfix(ZXMapDrawer __instance, int nCells)
            {
                if (!_generating) return;
                _drawer = __instance;
                _nCells = nCells;
                _placed = false;
            }
        }

        [HarmonyPatch(typeof(DXNoyseLayer), nameof(DXNoyseLayer.GetCellNearPoint))]
        private static class FirstCellNearPointPatch
        {
            [HarmonyPrefix]
            private static void Prefix(DXNoyseLayer __instance)
            {
                if (!_generating || _placed || _inside || _drawer == null) return;
                _placed = true;
                _inside = true;
                try { Place(__instance); }
                catch (Exception ex) { Log.Error("Settlements: placing the extra Command Centers failed", ex); }
                finally { _inside = false; }
            }
        }

        private static void Place(DXNoyseLayer free)
        {
            DXEntity first = _drawer.ExtraEntities.FirstOrDefault(e => e is CommandCenter);
            if (first == null)
            {
                Log.Error("Settlements: the generator's Command Center was not found; no extra settlements");
                return;
            }
            Settlements.SetStart(1, first.Cell);
            int minDistance = 28;
            try { minDistance = ZXMapTheme.get_AllThemes()[_theme].MinDistanceForWeakInfected; } catch { }
            float distance = _nCells >= 512 ? 72f : 44f;
            double baseAngle = (uint)_seed % 360u;
            int margin = 24;

            for (int s = 2; s <= _settlements; s++)
            {
                DXEntity cc = EntityTemplates.Buildings.get_CommandCenter().CreateInstance();
                Size size = cc.CellSize;
                Point? spot = null;
                double slice = 360.0 / (_settlements - 1);
                for (int attempt = 0; attempt < 24 && spot == null; attempt++)
                {
                    // Around the wanted direction first (+-15 degrees per step), then closer or farther away.
                    int step = (attempt % 8 + 1) / 2 * (attempt % 2 == 0 ? 1 : -1);
                    float factor = attempt < 8 ? 1f : attempt < 16 ? 0.8f : 1.25f;
                    double angle = (baseAngle + (s - 2) * slice + step * 15.0) * Math.PI / 180.0;
                    int tx = first.CellX + (int)Math.Round(Math.Cos(angle) * distance * factor);
                    int ty = first.CellY + (int)Math.Round(Math.Sin(angle) * distance * factor);
                    if (tx < margin || ty < margin || tx > _nCells - margin || ty > _nCells - margin) continue;
                    Rectangle? area = free.GetAreaNearPoint(tx, ty, size.Width + 4, size.Height + 4, 1.0);
                    if (!area.HasValue) continue;
                    Point centre = new Point(area.Value.X + area.Value.Width / 2, area.Value.Y + area.Value.Height / 2);
                    if (Settlements.StartCells.Any(c => Distance(c, centre) < distance * 0.6f)) continue;
                    spot = centre;
                }
                if (spot == null)
                {
                    Log.Error("Settlements: no room for settlement " + s + "'s Command Center on this map");
                    continue;
                }
                cc.Cell = spot.Value;
                _drawer.ExtraEntities.Add(cc);
                free.SetRectangle(cc.CellArea, 0.0);
                Settlements.SetStart(s, cc.Cell);
                StartArmy(free, cc);
                ClearCircle(free, cc.Cell, minDistance);
                Log.Info("Settlements: settlement " + s + "'s Command Center at " + cc.Cell + " (first at " + first.Cell + ", map " + _nCells + ")");
            }
        }

        /// <summary>The generator's start army for its Command Center: 4 Rangers and 1 Soldier at its bottom right.</summary>
        private static void StartArmy(DXNoyseLayer free, DXEntity cc)
        {
            for (int i = 0; i < 5; i++)
            {
                DXEntity unit = (i < 4 ? EntityTemplates.Units.get_Ranger() : EntityTemplates.Units.get_SoldierRegular()).CreateInstance();
                Point? cell = free.GetCellNearPoint(cc.CellArea.Right, cc.CellArea.Bottom, 1.0);
                if (!cell.HasValue) continue;
                unit.Cell = cell.Value;
                free[unit.CellX, unit.CellY] = 0.0;
                _drawer.ExtraEntities.Add(unit);
            }
        }

        /// <summary>No weak zombies near a start: the generator multiplies its zombie map with the free-cell map.</summary>
        private static void ClearCircle(DXNoyseLayer free, Point centre, int radius)
        {
            for (int x = Math.Max(0, centre.X - radius); x < Math.Min(_nCells, centre.X + radius + 1); x++)
                for (int y = Math.Max(0, centre.Y - radius); y < Math.Min(_nCells, centre.Y + radius + 1); y++)
                    if ((x - centre.X) * (x - centre.X) + (y - centre.Y) * (y - centre.Y) <= radius * radius) free[x, y] = 0.0;
        }

        private static float Distance(Point a, Point b) => (float)Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    }
}
