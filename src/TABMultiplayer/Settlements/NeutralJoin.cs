using System;
using System.Drawing;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// A neutral building that joins the colony gets a settlement (user, 2026-12-06: "We konden nu een gecapturde tower
    /// niet slopen voor resources"). The game's CNeutralJoinable.OnUpdate only flips the building's Team field from
    /// NeutralJoinable to Player when any unit stands within 1 cell (every 20th AI frame), with no event and without
    /// remembering whose unit it was. Settlements only gives owners to player entities when they are added (or at the next
    /// frame start), so a building taken over later stayed without a settlement: view only for everyone, and MayCommand
    /// refused its orders (Destroy for resources, too) on every PC.
    ///
    /// Here, right after the flip, the building gets the settlement of the nearest player unit of a settlement inside the
    /// same area the game checked (CellArea.Enlarge(1); ties by entity ID), else that of the nearest start. Simulation:
    /// runs in the building's own update on the logic tick, reads only the grid and the owner table, so every PC picks the
    /// same settlement. Single player or one settlement: Settlements.Active is false, nothing happens.
    /// Saves from before this fix: an owner-less player building gets the nearest start when the save loads (ProcessPending).
    /// </summary>
    [HarmonyPatch(typeof(CNeutralJoinable), nameof(CNeutralJoinable.OnUpdate))]
    internal static class NeutralJoin
    {
        [HarmonyPrefix]
        private static void Prefix(CNeutralJoinable __instance, out bool __state)
        {
            __state = false;
            if (!Settlements.Active) return;
            __state = __instance.Entity is ZXEntity z && z._Team == ZXTeamType.NeutralJoinable;
        }

        [HarmonyPostfix]
        private static void Postfix(CNeutralJoinable __instance, bool __state)
        {
            if (!__state) return;
            try
            {
                if (!(__instance.Entity is ZXEntity z) || z.Disposed || z._Team != ZXTeamType.Player) return; // not joined on this update
                if (Settlements.OwnerOf(z) > 0) return;
                string how;
                int s = ByNearestUnit(z);
                if (s > 0) how = "a unit of that settlement took it";
                else { s = Settlements.NearestStartOf(z.Cell); how = "nearest start"; }
                if (s <= 0) return;
                Settlements.AssignJoined(z, s, how);
                // The game recoloured it while it had no settlement yet: again, now in its settlement's colour.
                try { z.get_CSelectable()?.UpdateColor(); z.get_CLife()?.UpdateColor(); } catch { }
            }
            catch (Exception ex) { Log.Error("NeutralJoin: giving the joined building a settlement failed", ex); }
        }

        /// <summary>The settlement of the nearest player unit inside the area the game checked (0 = none).</summary>
        private static int ByNearestUnit(ZXEntity building)
        {
            Rectangle area = building.CellArea.Enlarge(1);
            Point c = building.Cell;
            int best = 0;
            long bestD = long.MaxValue;
            ulong bestId = ulong.MaxValue;
            foreach (DXEntity item in DXWorldGrid.EntitiesAtCellArea(area, 32u))
            {
                if (!(item is Unit u) || u.Disposed || u._Team != ZXTeamType.Player) continue;
                int s = Settlements.OwnerOf(u);
                if (s <= 0) continue;
                long dx = u.Cell.X - c.X, dy = u.Cell.Y - c.Y, d = dx * dx + dy * dy;
                if (d < bestD || (d == bestD && u.ID < bestId)) { bestD = d; bestId = u.ID; best = s; }
            }
            return best;
        }
    }
}
