using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using DXVision;
using HarmonyLib;
using TABMultiplayer.Net;
using ZX;
using ZX.Commands;
using ZX.Entities;
using ZX.GUI;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// A placed building shows at once (user, 2026-12-02: "in pauze plaats je een gebouw, maar er komt geen ghost"). In a
    /// multiplayer game a placement is an order that the lockstep applies on a later tick, and during the pause no tick
    /// comes, so nothing showed until unpausing. Pending placements are drawn with the game's own placement cursor
    /// (OCellAreaCursor: the building's cells) until the order is applied (then the real building takes over), or the
    /// level ends. Display only: no entity is created, nothing of the simulation changes.
    /// Teammates' placements too (user, 2026-12-03): their order reaches us through lockstep before it is applied; it shows
    /// as a ghost in their lobby colour (and ours in our colour) once it arrives. Never another settlement's (versus).
    /// </summary>
    internal static class PendingBuildGhosts
    {
        private sealed class Ghost
        {
            public OCellAreaCursor Cursor;
            public int Player;
            public int CommandId;
            public PointF Mouse;
            public Rectangle Area;
            public System.Diagnostics.Stopwatch Unpaused = new System.Diagnostics.Stopwatch();
        }

        private static readonly List<Ghost> Ghosts = new List<Ghost>();
        private static readonly ConcurrentQueue<(int Player, int CommandId, PointF Mouse)> Incoming = new ConcurrentQueue<(int, int, PointF)>();
        private static bool _hooked;
        public static long RemoteShown;

        /// <summary>A placement was just deferred to the lockstep (main thread, input time).</summary>
        public static void Placed(ZXSystem_GameLevel level, int commandId, PointF mouse)
        {
            try
            {
                // (No LogicOverlapping check any more: the placement cursor only moves the command's preview entity, a template
                // outside the simulation, which the game's own cursor moves every frame too. The check dropped ghosts.)
                if (level == null) return;
                if (!(level._CurrentCommand is EntityCommand ec) || ec.Entity == null || !(ec is Build || ec is EntityBonusCreation)) return;
                Add(Lockstep.LocalPlayer, ec.Entity, level._MouseCell, commandId, mouse, level._CurrentTarget.get_CellArea());
                if (ec is Build) Session.SendGhost(commandId, mouse); // the others see it at once, also while paused
            }
            catch (Exception ex) { Log.Error("PendingBuildGhosts: could not show a ghost", ex); }
        }

        /// <summary>Network thread: a teammate placed a building (Session S.GHOST, sent at their click).</summary>
        private static void RemoteGhost(int player, int commandId, PointF mouse)
        {
            if (player != Lockstep.LocalPlayer && commandId != -1) Incoming.Enqueue((player, commandId, mouse));
        }

        private static void ShowIncoming()
        {
            while (Incoming.TryDequeue(out var item))
            {
                try
                {
                    int player = item.Player;
                    if (Settlements.Settlements.Active
                        && Settlements.Settlements.SettlementOfPlayer(player) != Settlements.Settlements.SettlementOfPlayer(Lockstep.LocalPlayer)) continue;
                    Build build = FindBuild(item.CommandId);
                    if (build?.Entity == null) continue; // not a building (a unit's order with a target)
                    Point cell = DXWorldGrid.CellFromPoint(item.Mouse);
                    Add(player, build.Entity, cell, item.CommandId, item.Mouse, Rectangle.Empty);
                    RemoteShown++;
                    Log.Info("PendingBuildGhosts: player " + player + "'s " + build.Entity.GetType().Name + " shows as a ghost at " + cell + " (not applied yet)");
                    if (Determinism.DeterminismTest.CurrentConfig?.TestCenterOnRemoteGhost == true) ZXSystem_GameLevel.get_Current()?.CenterCameraAtCell(cell, 14);
                }
                catch (Exception ex) { Log.Error("PendingBuildGhosts: could not show a teammate's ghost", ex); }
            }
        }

        /// <summary>The build command with this ID (the same on every PC: a hash of the building type), from a Command Center.</summary>
        private static Build FindBuild(int id)
        {
            foreach (DXEntity d in DXGame.Current.Entities)
            {
                if (!(d is CommandCenter cc) || cc.Disposed || cc.Team != ZXTeamType.Player) continue;
                Build b = cc.get_CCommandable()?.AvailableCommands?.OfType<Build>().FirstOrDefault(x => x.ID == id);
                if (b != null) return b;
            }
            return null;
        }

        private static void Add(int player, ZXEntity entity, Point cell, int commandId, PointF mouse, Rectangle area)
        {
            var cursor = new OCellAreaCursor();
            cursor.Show(entity, cell); // the building's cells, as the game's own placement cursor shows them
            cursor.Opacity = 0.6f;
            if (area.IsEmpty) area = Rectangle.Truncate(cursor.Area);
            // Several players: the cells take the player's colour (the game's cells are green; turn their hue).
            if (Session.Slots.Count(s => s.Taken) > 1)
            {
                Color c = Settlements.Colors.PlayerColor(player);
                float turn = c.GetHue() - 120f; // 120 = green
                for (int i = 0; i < 10; i++)
                    for (int j = 0; j < 10; j++)
                    {
                        DXObject o = cursor._Cells[i, j];
                        if (o != null && o.Visible) o.HueRotation = turn;
                    }
            }
            Ghosts.Add(new Ghost { Cursor = cursor, Player = player, CommandId = commandId, Mouse = mouse, Area = area });
        }

        /// <summary>An order was applied on its tick (ours or a teammate's): its ghost goes (the building is real now).</summary>
        public static void Applied(int commandId, PointF mouse)
        {
            // The order went through text (network, replay): compare the position with a small margin.
            int i = Ghosts.FindIndex(g => g.CommandId == commandId && Math.Abs(g.Mouse.X - mouse.X) < 0.01f && Math.Abs(g.Mouse.Y - mouse.Y) < 0.01f);
            if (i >= 0) Remove(i);
        }

        /// <summary>Every frame: new teammates' ghosts; a ghost whose order never came (refused, or lost) goes after 10 s of running game.</summary>
        public static void Frame()
        {
            if (!_hooked) { _hooked = true; Session.RemoteGhost += RemoteGhost; }
            if (!Incoming.IsEmpty && Determinism.DeterminismTest.LevelReady && DXIsometricGridObject.Current != null) ShowIncoming();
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
        public static int CountOf(int player) => Ghosts.Count(g => g.Player == player);

        /// <summary>Test: let one placement through although a ghost stands there (to test BuildOverlapGuard).</summary>
        public static bool SkipOverlapCheck;

        /// <summary>
        /// A placement on cells where a placement (ours or a teammate's) is still on its way (user, 2026-12-03: walls on top
        /// of each other): refused at the click, as the game refuses an occupied cell. UI only; the simulation has its own
        /// check (Determinism.BuildOverlapGuard) for placements in the same tick.
        /// </summary>
        public static bool Overlaps(Rectangle area)
        {
            if (SkipOverlapCheck) { SkipOverlapCheck = false; return false; }
            foreach (Ghost g in Ghosts) if (g.Area.IntersectsWith(area)) return true;
            return false;
        }

        public static void Clear()
        {
            for (int i = Ghosts.Count - 1; i >= 0; i--) Remove(i);
            while (Incoming.TryDequeue(out _)) { }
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
