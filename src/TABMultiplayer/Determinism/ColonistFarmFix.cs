using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using DXVision;
using HarmonyLib;
using ZX.Behaviours;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// A farmer colonist picks a random farm cell to walk to (ZXBehaviour.ColonistGetRandomFarmPosition). The game
    /// collects the candidates from the world grid: every wheat entity near the farm. But a wheat entity leaves the grid
    /// at a moment that depends on frames, not ticks: when a building covers it, CFarmer starts a 1 s fade-out animation
    /// and the entity is removed when that animation ends, and CInvisibleUnderBuilding does the same when the cell is
    /// drawn. Until then one player still counted the cell and another did not, the colonist walked elsewhere and the
    /// shared scene random sequence shifted (found 2026-11-30 by the TestBot fuzz test: one extra scene draw at one
    /// player, later unit position differences).
    /// In deterministic mode the candidates come from the farms' own lists (CFarmer._FarmEntities), which only change
    /// on the logic tick: the same wheat cells, without the ones that are fading out. One scene draw, like the game.
    /// </summary>
    [HarmonyPatch]
    internal static class ColonistFarmFix
    {
        public static long Calls;

        private static MethodBase TargetMethod()
        {
            MethodInfo template = AccessTools.Method(typeof(CFarmer), nameof(CFarmer.get_FarmCellEntityTemplate));
            MethodInfo area = AccessTools.Method(typeof(DXWorldGrid), nameof(DXWorldGrid.EntitiesAtCellArea));
            // The lambda lives in the compiler-generated closure class of ZXBehaviour (static field initialiser).
            foreach (Type nested in typeof(ZXBehaviour).GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
            {
                foreach (MethodInfo m in nested.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    if (m.ReturnType != typeof(IARes)) continue;
                    List<KeyValuePair<System.Reflection.Emit.OpCode, object>> il;
                    try { il = PatchProcessor.ReadMethodBody(m).ToList(); }
                    catch { continue; }
                    bool usesTemplate = il.Any(i => Equals(i.Value, template));
                    bool usesArea = il.Any(i => i.Value is MethodInfo mi && mi.Name == area.Name && mi.DeclaringType == typeof(DXWorldGrid));
                    if (usesTemplate && usesArea)
                    {
                        Log.Info("ColonistFarmFix: patching " + nested.Name + "." + m.Name);
                        return m;
                    }
                }
            }
            Log.Error("ColonistFarmFix: the farm position node was not found; farmers stay frame dependent");
            return null;
        }

        private static bool Prepare() => TargetMethod() != null;

        [HarmonyPrefix]
        private static bool Prefix(BData d, ref IARes __result)
        {
            if (!SimRandom.Enabled || !DXGame.IsIADeterministic) return true;
            Calls++;
            Building owner = (d.get_This() as Colonist)?.RefBuildingOwner.Entity;
            if (owner == null) { d.TargetPosition = null; __result = IARes.Fail; return false; }
            Rectangle area = owner.CellArea.Enlarge(owner.get_Params().ResourceCollectionRadius);
            var cells = new List<Point>();
            foreach (CFarmer farmer in DXGame.Current.ComponentsOfType<CFarmer>())
            {
                if (farmer?.Entity == null || farmer.Entity.Disposed || farmer._FarmEntities == null) continue;
                foreach (KeyValuePair<Point, DXEntity> cell in farmer._FarmEntities)
                    if (cell.Value != null && !cell.Value.Disposed && area.Contains(cell.Key)) cells.Add(cell.Key);
            }
            if (cells.Count == 0) { d.TargetPosition = null; __result = IARes.Fail; return false; }
            cells = cells.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
            d.TargetPosition = DXWorldGrid.PointFromCell_Center(cells.RandomElement(SimRandom.SceneRandom()));
            __result = IARes.Success;
            return false;
        }
    }
}
