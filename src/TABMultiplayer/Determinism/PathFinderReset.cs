using System;
using System.Drawing;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Desync fix (2026-12-03, found with 4 windows playing the same long replay): the engine's A* (PathFinderFast) marks
    /// the cells of a search with a one-byte counter (open/close value += 2 per search) and never clears its cell grid. After
    /// ~128 searches the counter wraps and marks left by an older search count again, so a path depends on which searches
    /// that pathfinder ran before. With one shared pathfinder in a fixed order that was the same on every PC, but
    /// ParallelZombies gives every worker thread its own pathfinder, and which zombie runs on which thread differs per PC:
    /// zombies now and then took a slightly different path (4 windows drifted apart after 3,300-5,100 ticks).
    /// Here the grid is cleared just before the counter wraps (what the original PathFinderFast by Gustavo Franco did), so
    /// every search gives the same path whatever ran before it. Fewer than one search per tick in the zombie phase: the
    /// clear (once per ~125 searches) costs nothing measurable.
    /// </summary>
    [HarmonyPatch(typeof(Algorithms.PathFinderFast), nameof(Algorithms.PathFinderFast.FindPath), new[] { typeof(Point), typeof(Point), typeof(uint) })]
    internal static class PathFinderReset
    {
        private static readonly AccessTools.FieldRef<Algorithms.PathFinderFast, byte> OpenValue =
            AccessTools.FieldRefAccess<Algorithms.PathFinderFast, byte>("mOpenNodeValue");
        private static readonly AccessTools.FieldRef<Algorithms.PathFinderFast, byte> CloseValue =
            AccessTools.FieldRefAccess<Algorithms.PathFinderFast, byte>("mCloseNodeValue");
        private static readonly AccessTools.FieldRef<Algorithms.PathFinderFast, Array> CalcGrid =
            AccessTools.FieldRefAccess<Algorithms.PathFinderFast, Array>("mCalcGrid");

        public static long Resets;

        [HarmonyPrefix]
        private static void Prefix(Algorithms.PathFinderFast __instance)
        {
            lock (__instance) // the same lock the search takes
            {
                // Values in use: open 1, 3, ..., 251 and close 2, 4, ..., 252 (one pair per search). Before the counter would
                // reach a value an older search left in the grid, clear the grid and start again at 1 / 2 (the search adds 2).
                if (OpenValue(__instance) < 251) return;
                Array grid = CalcGrid(__instance);
                if (grid != null) Array.Clear(grid, 0, grid.Length);
                OpenValue(__instance) = 255; // + 2 = 1 (byte)
                CloseValue(__instance) = 0;  // + 2 = 2
                Resets++;
            }
        }
    }
}
