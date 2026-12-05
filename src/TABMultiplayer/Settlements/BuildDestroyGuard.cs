using System;
using System.Drawing;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Commands;
using ZX.Entities;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// A build order may never remove another settlement's building (testing agent, 2026-12-05). Build.PerformBuild first
    /// looks for a structure in the target cells: when it finds one that CanBeDestroyed it queues "Destroy it, then
    /// PerformBuild again" for the next frame start and returns. Only that second PerformBuild checks the cells
    /// (Structure.CanBePlacedAtSubCell, where EnergyAreas answers). So an order inside another settlement's energy area,
    /// on top of that settlement's building, first destroyed the building and was refused only afterwards, and that
    /// refusal was not refunded either (the order's Execute had ended; BuildRefund only sees refusals inside it).
    ///
    /// Here, before PerformBuild destroys anything, in every game with more than one settlement and for a build with a
    /// settlement context (Settlements.Context: the ordering player's settlement, also kept for the deferred second call):
    ///  1. a structure in the target cells that belongs to another settlement refuses the build;
    ///  2. when something stands in the way (the destroy path), the whole placement is checked against EnergyAreas
    ///     (every cell, and the overlap of an energy building's own area), as the second PerformBuild would.
    /// A refusal is like an occupied cell: nothing is destroyed or built, and the order is refunded (BuildRefund.MarkRefused,
    /// when it is an applied order). The cursor already refuses such placements, so only a racing or forged order gets here.
    /// Simulation code: runs where PerformBuild runs (order application, the frame-start queue), reads only simulation data
    /// (the grid, owners, energy grids, the build's own type) and gives a yes/no, so every PC refuses the same build.
    /// One settlement and single player: Settlements.Active is false, vanilla behaviour.
    /// </summary>
    [HarmonyPatch(typeof(Build), nameof(Build.PerformBuild))]
    internal static class BuildDestroyGuard
    {
        /// <summary>Builds refused here (tests).</summary>
        public static long Refused;

        /// <summary>Every game start (Settlements.Configure).</summary>
        public static void Reset() => Refused = 0;

        [HarmonyPrefix]
        private static bool Prefix(ZXCommandTarget target, Type type, ref ZXEntity __result, bool __runOriginal)
        {
            if (!__runOriginal) return false; // another prefix (BuildOverlapGuard) refused already
            if (!Settlements.Active || type == null || type == typeof(TheGreatTelescope)) return true;
            int own = Settlements.Context;
            if (own <= 0) return true;
            string why;
            try { why = Why(target.get_CellArea(), type, own); }
            catch (Exception ex)
            {
                Log.Error("BuildDestroyGuard: check failed for a " + type.Name + " of settlement " + own, ex);
                return true;
            }
            if (why == null) return true;
            Refused++;
            Determinism.BuildRefund.MarkRefused(); // the order paid already: refunded when its Execute ends
            Log.Info("BuildDestroyGuard: refused a " + type.Name + " of settlement " + own + " at " + target.get_CellArea() + ": " + why
                     + " (tick " + Determinism.DeterministicClock.Ticks + ")");
            try { ZX.Systems.SysSoundSystem.Current.PlayInvalidSound(); } catch { }
            __result = null;
            return false;
        }

        /// <summary>Null = the build may go on as in the game; otherwise why it is refused.</summary>
        internal static string Why(Rectangle area, Type type, int own)
        {
            // What PerformBuild would find in the way (the same query). Only a yes/no comes out: the list order does not matter.
            bool inTheWay = false;
            foreach (DXEntity item in DXWorldGrid.EntitiesAtCellArea(area, 2048u))
            {
                if (!(item is ZXEntity z) || z.Disposed) continue;
                inTheWay = true;
                int owner = Settlements.OwnerOf(z);
                if (owner > 0 && owner != own)
                    return "a " + z.GetType().Name + " of settlement " + owner + " stands there (#" + z.ID + ")";
            }
            if (!inTheWay) return null; // nothing to destroy: the game's own cell check (with EnergyAreas) decides and BuildRefund refunds

            // The placement as PerformBuild makes it: the building's own size at the target's corner when the sizes differ.
            ZXEntity proto = Build.For(type)?.Entity;
            if (proto == null) return null;
            Size size = proto.CellSize;
            Rectangle cells = size.Width * size.Height != area.Width * area.Height ? new Rectangle(area.X, area.Y, size.Width, size.Height) : area;
            // Its cell as DXEntity.CellArea sets it: the integer centre of the area.
            var cell = new Point(cells.X + cells.Width / 2, cells.Y + cells.Height / 2);
            bool cc = typeof(CommandCenter).IsAssignableFrom(type);
            int radius = proto.get_Params().EnergyTransferRadius;
            for (int x = cells.Left; x < cells.Right; x++)
                for (int y = cells.Top; y < cells.Bottom; y++)
                    if (EnergyAreas.Check(0, cell, cc, x, y, own) == 1)
                        return "cell " + x + "," + y + " lies in another settlement's energy area (checked before destroying what stands there)";
            if (radius > 0 && EnergyAreas.Check(radius, cell, cc, -1, -1, own) == 2)
                return "its energy area would overlap another settlement's (checked before destroying what stands there)";
            return null;
        }
    }
}
