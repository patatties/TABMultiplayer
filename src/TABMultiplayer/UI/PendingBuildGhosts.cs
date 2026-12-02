using System;
using System.Collections.Generic;
using System.Drawing;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Commands;
using ZX.Entities;
using ZX.GUI;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// A placed building shows at once (user, 2026-12-02: "in pauze plaats je een gebouw, maar er komt geen ghost"). In a
    /// multiplayer game a placement is an order that the lockstep applies on a later tick, and during the pause no tick
    /// comes, so nothing showed until unpausing. Now the local player's pending placements are drawn with the game's own
    /// placement cursor (OCellAreaCursor) at their cell, a little transparent, until that order is applied (then the real
    /// building takes over), or the level ends. Display only: no entity is created, nothing of the simulation changes.
    /// </summary>
    internal static class PendingBuildGhosts
    {
        private sealed class Ghost
        {
            public OCellAreaCursor Cursor;
            public int CommandId;
            public PointF Mouse;
            public System.Diagnostics.Stopwatch Unpaused = new System.Diagnostics.Stopwatch();
        }

        private static readonly List<Ghost> Ghosts = new List<Ghost>();

        /// <summary>A placement was just deferred to the lockstep (main thread, input time).</summary>
        public static void Placed(ZXSystem_GameLevel level, int commandId, PointF mouse)
        {
            try
            {
                if (level == null || Determinism.DeterministicClock.LogicOverlapping) return;
                if (!(level._CurrentCommand is EntityCommand ec) || ec.Entity == null || !(ec is Build || ec is EntityBonusCreation)) return;
                var cursor = new OCellAreaCursor();
                cursor.Show(ec.Entity, level._MouseCell); // the building's cells, as the game's own placement cursor shows them
                cursor.Opacity = 0.6f;
                Ghosts.Add(new Ghost { Cursor = cursor, CommandId = commandId, Mouse = mouse });
            }
            catch (Exception ex) { Log.Error("PendingBuildGhosts: could not show a ghost", ex); }
        }

        /// <summary>The local player's order was applied on its tick: its ghost goes (the building is real now).</summary>
        public static void Applied(int commandId, PointF mouse)
        {
            // The order went through text (network, replay): compare the position with a small margin.
            int i = Ghosts.FindIndex(g => g.CommandId == commandId && Math.Abs(g.Mouse.X - mouse.X) < 0.01f && Math.Abs(g.Mouse.Y - mouse.Y) < 0.01f);
            if (i >= 0) Remove(i);
        }

        /// <summary>Every frame: a ghost whose order never came (refused, or lost) goes after 10 s of running game.</summary>
        public static void Frame()
        {
            if (Ghosts.Count == 0) return;
            bool paused = DXGame.Current?.Paused == true;
            for (int i = Ghosts.Count - 1; i >= 0; i--)
            {
                Ghost g = Ghosts[i];
                if (paused) g.Unpaused.Stop(); else g.Unpaused.Start();
                if (g.Unpaused.Elapsed.TotalSeconds > 10) Remove(i);
            }
        }

        public static int Count => Ghosts.Count;

        public static void Clear()
        {
            for (int i = Ghosts.Count - 1; i >= 0; i--) Remove(i);
        }

        private static void Remove(int i)
        {
            try { Ghosts[i].Cursor.Hide(); } catch { }
            Ghosts.RemoveAt(i);
        }

        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.UnLoadLevel))]
        private static class UnloadPatch
        {
            [HarmonyPrefix]
            private static void Prefix() => Clear();
        }
    }
}
