using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Entities;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Desync fix (2026-12-05). <c>Building.UnderEnhancerBuilding</c> (the markets and banks that cover a building) is a
    /// cache that the game rebuilds when <c>DXScene.Render_Iteration &gt;&gt; 4</c> changes: every 16 drawn frames, a
    /// different moment on every PC. The production getters (TotalFood/Wood/Stone/Iron/Oil/GoldSupply, TotalFoodNeeded)
    /// multiply by it, and those feed the stock directly (CResourceGenerator adds TotalWoodSupply and so on at every
    /// payout) and the economy totals (ZXLevelState.UpdateResourcesStats). So after an enhancer or a covered building was
    /// built, upgraded or destroyed, the PCs paid out with the new factor from different ticks on.
    ///
    /// In a multiplayer game the list now lives in a table of our own (never saved, gone with the level):
    /// - simulation code (logic tick, frame queues, network orders, the economy totals the mod computes at the end of a
    ///   tick and before the orders) rebuilds it when <c>DeterministicClock.Ticks &gt;&gt; 4</c> changes (every 16 ticks,
    ///   the same tick on every PC);
    /// - every other reader (tooltips, HUD, the totals the game itself computes at every drawn frame) only reads it and
    ///   never rebuilds it, so drawing cannot change what the simulation sees. Between two ticks the state is the same on
    ///   every PC, so those reads give the same numbers everywhere too.
    /// Single player keeps the game's own cache.
    /// </summary>
    internal static class EnhancerCache
    {
        private sealed class Entry
        {
            public long Key = long.MinValue;
            public List<Building> List = new List<Building>(); // replaced, never changed in place: a reader on another thread keeps a whole list
        }

        private static readonly ConditionalWeakTable<Building, Entry> Table = new ConditionalWeakTable<Building, Entry>();

        /// <summary>Set around the economy totals the mod computes in simulation order (tick end, before the orders).</summary>
        [ThreadStatic] internal static int SimStats;

        private static bool MayRebuild => EnergyPreviewGuard.InSimulation || SimStats > 0;

        [HarmonyPatch(typeof(Building), nameof(Building.UnderEnhancerBuilding), MethodType.Getter)]
        private static class GetterPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(Building __instance, ref IEnumerable<Building> __result)
            {
                if (!DXGame.IsIADeterministic) return true;
                ZXLevelState level = ZXLevelState.get_Current();
                if (level == null) return true;
                Entry entry = Table.GetOrCreateValue(__instance);
                long key = DeterministicClock.Ticks >> 4;
                if (entry.Key != key && MayRebuild)
                {
                    entry.List = Rebuild(__instance, level);
                    entry.Key = key;
                }
                __result = entry.List;
                return false;
            }
        }

        /// <summary>The game's own rebuild (decompiled Building.UnderEnhancerBuilding): one enhancer of each type that covers the building.</summary>
        private static List<Building> Rebuild(Building building, ZXLevelState level)
        {
            var list = new List<Building>(2);
            Rectangle cellArea = building.CellArea;
            List<Building> enhancers = level.get_CurrentEnhancerBuildings();
            for (int i = 0; i < enhancers.Count; i++)
            {
                Building enhancer = enhancers[i];
                if (!enhancer.EnhancerCellArea.Contains(cellArea)) continue;
                Type type = enhancer.GetType();
                bool have = false;
                for (int j = 0; j < list.Count; j++)
                    if (list[j].GetType() == type) { have = true; break; }
                if (!have) list.Add(enhancer);
            }
            return list;
        }
    }
}
