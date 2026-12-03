using System;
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

        /// <summary>Who changes the traced entity's movement target (with the calling code).</summary>
        [HarmonyPatch(typeof(ZX.Components.CMovable), nameof(ZX.Components.CMovable.TargetPosition), MethodType.Setter)]
        private static class TargetPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.Last)]
            private static void Prefix(ZX.Components.CMovable __instance, PointF? value)
            {
                if (EntityProbe.EntityId == 0 || __instance?.Entity == null || __instance.Entity.ID != EntityProbe.EntityId || SimRandom.ProbeFrom <= 0
                    || DeterministicClock.Ticks < SimRandom.ProbeFrom || value == __instance.TargetPosition) return;
                var st = new System.Diagnostics.StackTrace(1, false);
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < Math.Min(14, st.FrameCount); i++)
                {
                    var m = st.GetFrame(i).GetMethod();
                    if (m == null) continue;
                    sb.Append(i == 0 ? "" : " <- ").Append(m.DeclaringType?.Name).Append('.').Append(m.Name);
                }
                Log.Info("QueryProbe tick " + DeterministicClock.Ticks + ": TargetPosition " + __instance.TargetPosition + " -> " + value + " by " + sb);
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

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Diagnostic, only with TraceEntity: every leaf of the units' behaviour tree (the lambdas of ZXBehaviour) the traced
    /// entity runs, with its result, in order. Patched on demand (hundreds of methods; not in normal games).
    /// </summary>
    internal static class LeafProbe
    {
        private static bool _applied;

        public static void Apply()
        {
            if (_applied) return;
            _applied = true;
            int n = 0;
            var post = new HarmonyLib.HarmonyMethod(typeof(LeafProbe).GetMethod(nameof(Postfix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic));
            foreach (System.Type t in typeof(ZX.Behaviours.ZXBehaviour).GetNestedTypes(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
                foreach (System.Reflection.MethodInfo m in t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly))
                {
                    var p = m.GetParameters();
                    if (m.ReturnType != typeof(DXVision.IARes) || p.Length != 1 || p[0].ParameterType != typeof(ZX.Behaviours.BData)) continue;
                    try { ModEntry.Harmony.Patch(m, postfix: post); n++; } catch { }
                }
            Log.Info("LeafProbe: " + n + " behaviour leaves patched");
        }

        private static void Postfix(System.Reflection.MethodBase __originalMethod, object[] __args, DXVision.IARes __result)
        {
            if (!(__args[0] is ZX.Behaviours.BData d) || d.get_This() == null || d.get_This().ID != EntityProbe.EntityId) return;
            if (SimRandom.ProbeFrom <= 0 || DeterministicClock.Ticks < SimRandom.ProbeFrom) return;
            Log.Info("QueryProbe tick " + DeterministicClock.Ticks + ": leaf " + __originalMethod.Name + " = " + __result);
        }
    }
}
