using System.Collections.Generic;
using System.Drawing;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Diagnostic (TraceEntity + ProbeFromTick): the answers of the path and physics questions the traced entity's own
    /// update asks (FindPath, IsFreePath, IsFreePhysicPath), to compare two PCs when its decision differs.
    /// </summary>
    internal static class QueryProbe
    {
        /// <summary>Before the traced entity's own update: the entity lists of the cells around it, in list order.</summary>
        [HarmonyPatch(typeof(DXGame), "UpdateEntityIsolated")]
        private static class CellsPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.Last)]
            private static void Prefix(DXEntity entity)
            {
                if (EntityProbe.EntityId == 0 || entity == null || entity.ID != EntityProbe.EntityId || SimRandom.ProbeFrom <= 0 || DeterministicClock.Ticks < SimRandom.ProbeFrom) return;
                List<DXEntity>[,] grid = DeterministicClock.EntitiesAtCell();
                if (grid == null) return;
                var sb = new System.Text.StringBuilder("QueryProbe tick " + DeterministicClock.Ticks + ": cells around " + entity.Cell + ":");
                for (int x = entity.Cell.X - 2; x <= entity.Cell.X + 2; x++)
                    for (int y = entity.Cell.Y - 2; y <= entity.Cell.Y + 2; y++)
                    {
                        if (x < 0 || y < 0 || x >= grid.GetLength(0) || y >= grid.GetLength(1) || grid[x, y] == null || grid[x, y].Count == 0) continue;
                        sb.Append(" (").Append(x).Append(',').Append(y).Append(')');
                        foreach (DXEntity o in grid[x, y]) sb.Append(' ').Append(o == null ? 0 : o.ID % 100000);
                    }
                Log.Info(sb.ToString());
            }
        }

        private static bool On(out DXEntity e)
        {
            e = null;
            if (EntityProbe.EntityId == 0) return false;
            e = SimRandom.CurrentEntity;
            return e != null && EntityProbe.EntityId != 0 && e.ID == EntityProbe.EntityId
                   && SimRandom.ProbeFrom > 0 && DeterministicClock.Ticks >= SimRandom.ProbeFrom;
        }

        [HarmonyPatch(typeof(DXWorldGrid), nameof(DXWorldGrid.FindPath),
            new[] { typeof(int), typeof(Point), typeof(Point), typeof(uint), typeof(bool), typeof(int?) })]
        private static class FindPathPatch
        {
            [HarmonyPostfix, HarmonyPriority(Priority.Last)]
            private static void Postfix(int cellSize, Point p1, Point p2, uint mask, bool nearPath, List<Point> __result)
            {
                if (!On(out _)) return;
                Log.Info("QueryProbe tick " + DeterministicClock.Ticks + ": FindPath " + p1 + "->" + p2 + " mask " + mask + " near " + nearPath
                         + " = " + (__result == null ? "null" : __result.Count + " [" + string.Join(" ", __result) + "]"));
            }
        }

        [HarmonyPatch(typeof(DXPhysicWorld), nameof(DXPhysicWorld.IsFreePath), new[] { typeof(PointF), typeof(PointF), typeof(float), typeof(uint) })]
        private static class FreePathPatch
        {
            [HarmonyPostfix, HarmonyPriority(Priority.Last)]
            private static void Postfix(PointF a, PointF b, float radius, uint mask, bool __result)
            {
                if (!On(out _)) return;
                Log.Info("QueryProbe tick " + DeterministicClock.Ticks + ": IsFreePath " + a + "->" + b + " r " + radius + " mask " + mask + " = " + __result);
            }
        }

        [HarmonyPatch(typeof(DXEntity), nameof(DXEntity.IsFreePhysicPath))]
        private static class FreePhysicPathPatch
        {
            [HarmonyPostfix, HarmonyPriority(Priority.Last)]
            private static void Postfix(DXEntity __instance, PointF destiny, uint mask, bool __result)
            {
                if (!On(out _)) return;
                Log.Info("QueryProbe tick " + DeterministicClock.Ticks + ": IsFreePhysicPath #" + __instance.ID + " -> " + destiny + " mask " + mask + " = " + __result);
            }
        }
    }
}
