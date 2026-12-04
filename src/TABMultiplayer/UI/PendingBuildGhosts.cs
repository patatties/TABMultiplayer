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
    /// comes, so nothing showed until unpausing. Now the local player's pending placements are drawn with the game's own
    /// placement cursor (OCellAreaCursor) at their cell, a little transparent, until that order is applied (then the real
    /// building takes over), or the level ends. Display only: no entity is created, nothing of the simulation changes.
    ///
    /// Teammates' placements too (user, 2026-12-03/04: "in co-op, also while paused"). A placement sends a side message at
    /// the click (Session S.GHOST, like a ping; never through the lockstep), and the teammates draw it in the placer's
    /// colour until the order is applied on its tick, or 10 s of running game passed (a refused placement). Strictly display
    /// only, built on 2026-12-04 to avoid every hazard of the first try (2c9aeaf, reverted):
    /// - no OCellAreaCursor for a teammate's ghost: that cursor writes the shared command template's position and cell,
    ///   reads the simulation grid (CanBeBuiltAtCell) and adds an energy preview. A teammate's ghost is a plain container
    ///   of the cursor's own cell tiles plus a copy of the building's picture;
    /// - the building type comes from the game's fixed command list (ZXGame.Commands, made once at start), never from the
    ///   entity list;
    /// - the network only queues; everything is created and removed on the main thread in Frame() and Applied() (frame start);
    /// - shown for teammates (one settlement, co-op allies, the same settlement in versus), never an enemy's (the host does
    ///   not even send it to them).
    /// </summary>
    internal static class PendingBuildGhosts
    {
        private sealed class Ghost
        {
            public OCellAreaCursor Cursor;  // own ghosts: the game's placement cursor (cells, red where blocked)
            public DXObject Cells;          // teammates' ghosts: a container of plain cell tiles
            public DXObject Image;
            public int Player;
            public int CommandId;
            public PointF Mouse;
            public Rectangle Area;
            public string What;
            public Point Cell;
            public bool DescribeNextFrame;
            public System.Diagnostics.Stopwatch Unpaused = new System.Diagnostics.Stopwatch();
            public System.Diagnostics.Stopwatch Age = System.Diagnostics.Stopwatch.StartNew();
        }

        /// <summary>Bumped by every level load (also a resync's reload, which never calls UnLoadLevel); Frame() clears on a change.</summary>
        private static volatile int _loadGeneration;
        private static int _seenGeneration;

        private static readonly List<Ghost> Ghosts = new List<Ghost>();
        private static readonly ConcurrentQueue<(int Player, int CommandId, PointF Mouse)> Incoming = new ConcurrentQueue<(int, int, PointF)>();

        /// <summary>Orders applied in the last seconds (player, command, mouse): a teammate's hint that arrives after its order is not shown.</summary>
        private static readonly List<(int Player, int CommandId, PointF Mouse, long At)> RecentlyApplied = new List<(int, int, PointF, long)>();
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

        private static bool _hooked;

        /// <summary>Test counters (RemoteGhostTest): teammates' ghosts shown, taken over by their applied order, expired.</summary>
        public static long RemoteShown, RemoteApplied, RemoteExpired;

        /// <summary>A placement was just deferred to the lockstep (main thread, input time).</summary>
        public static void Placed(ZXSystem_GameLevel level, int commandId, PointF mouse)
        {
            try
            {
                // (No LogicOverlapping check any more: the placement cursor only moves the command's preview entity, a template
                // outside the simulation, which the game's own cursor moves every frame too. The check dropped ghosts.)
                if (level == null) return;
                if (!(level._CurrentCommand is EntityCommand ec) || ec.Entity == null || !(ec is Build || ec is EntityBonusCreation)) return;
                var cursor = new OCellAreaCursor();
                cursor.Show(ec.Entity, level._MouseCell); // the building's cells, as the game's own placement cursor shows them
                cursor.Opacity = 0.6f;
                // The building itself (user, 2026-12-03: "the ghosts of the buildings must show while paused"): the cells alone
                // were all that showed, because the game draws the building at its cursor with the command's one preview
                // entity, which follows the mouse. A copy of that picture stays on this ghost's cells.
                DXObject image = CopyPicture(ec.Entity, cursor.Center, 1f);
                var ghost = new Ghost { Cursor = cursor, Image = image, Player = Lockstep.LocalPlayer, CommandId = commandId, Mouse = mouse, Area = level._CurrentTarget.get_CellArea(), What = ec.Entity.GetType().Name };
                Ghosts.Add(ghost);
                // Diagnostics (2026-12-04): our own ghost is the visible reference for a teammate's ghost.
                Log.Info("PendingBuildGhosts: own " + ghost.What + " ghost at " + level._MouseCell + ": cells " + Describe(cursor) + "; picture " + (image == null ? "none (template has no scene object)" : Describe(image)));
                ghost.DescribeNextFrame = true;
                if (ec is Build) Session.SendGhost(commandId, mouse); // the teammates see it at once, also while paused
            }
            catch (Exception ex) { Log.Error("PendingBuildGhosts: could not show a ghost", ex); }
        }

        /// <summary>Network: a teammate placed a building (Session S.GHOST, sent at their click). Only queued here.</summary>
        private static void OnRemoteGhost(int player, int commandId, PointF mouse)
        {
            if (player == Lockstep.LocalPlayer || commandId == -1) return;
            // During a (re)load the hint belongs to the game being replaced: dropped (a resync reloads the host's save).
            if (!Determinism.DeterminismTest.LevelReady) { Log.Info("PendingBuildGhosts: player " + player + "'s placement hint dropped (level loading)"); return; }
            Incoming.Enqueue((player, commandId, mouse));
        }

        /// <summary>Main thread (Frame): the queued teammates' placements become ghosts.</summary>
        private static void ShowIncoming()
        {
            while (Incoming.TryDequeue(out var item))
            {
                try
                {
                    int player = item.Player;
                    if (!Session.SeesGhostsOf(Lockstep.LocalPlayer, player)) continue;
                    if (WasApplied(player, item.CommandId, item.Mouse)) continue; // the order was faster than its hint
                    // The building type from the game's fixed command list (the same IDs on every PC), not from any entity.
                    Build build = ZXGame.get_Current()?.Commands?.OfType<Build>().FirstOrDefault(c => c.ID == item.CommandId);
                    ZXEntity template = build?.Entity; // the command's preview entity (made in presentation scope: no simulation IDs)
                    if (template == null) continue;
                    Point cell = DXWorldGrid.CellFromPoint(item.Mouse); // as the game turns the mouse into its cursor cell
                    Size size = template.CellSize;
                    int w = Math.Max(1, size.Width), h = Math.Max(1, size.Height);
                    // The same centre as the game's placement cursor (OCellAreaCursor.SetCell), without touching the template.
                    PointF center = DXWorldGrid.PointFromCell_Center(cell);
                    if (!template.IsOneCellSize)
                    {
                        if (w % 2 == 0) center.X += 0.5f;
                        if (h % 2 == 0) center.Y += 0.5f;
                    }
                    var area = new Rectangle((int)Math.Floor(center.X - w / 2f + 0.001f), (int)Math.Floor(center.Y - h / 2f + 0.001f), w, h);
                    DXObject cells = CellTiles(w, h, center, Settlements.Colors.PlayerColor(player));
                    DXObject image = CopyPicture(template, center, 0.9f);
                    var ghost = new Ghost { Cells = cells, Image = image, Player = player, CommandId = item.CommandId, Mouse = item.Mouse, Area = area, What = template.GetType().Name, Cell = cell, DescribeNextFrame = true };
                    Ghosts.Add(ghost);
                    RemoteShown++;
                    Log.Info("PendingBuildGhosts: player " + player + "'s " + template.GetType().Name + " shows as a ghost at " + cell + " (" + w + "x" + h + ", not applied yet" + (DXGame.Current?.Paused == true ? ", paused" : "") + ")");
                    Log.Info("PendingBuildGhosts: teammate ghost objects: cells " + Describe(cells) + ", first tile " + (cells.HasChildren ? Describe(cells.Children.First()) : "none")
                        + "; picture " + (image == null ? "none (template.SceneObject is " + (template.SceneObject == null ? "null" : "set, no isometric grid") + ")" : Describe(image)));
                    if (Determinism.DeterminismTest.CurrentConfig?.TestCenterOnRemoteGhost == true) ZXSystem_GameLevel.get_Current()?.CenterCameraAtCell(cell, 14);
                }
                catch (Exception ex) { Log.Error("PendingBuildGhosts: could not show a teammate's ghost", ex); }
            }
        }

        /// <summary>The cursor's own cell tiles, w x h, turned from green to the player's colour. A plain picture in the scene.</summary>
        private static DXObject CellTiles(int w, int h, PointF center, Color color)
        {
            var box = new DXObject();
            box.InheritImageAttributes = false;
            box.Width = w;
            box.Height = h;
            box.Center = center;
            float turn = color.GetHue() - 120f; // the tile is green (hue 120)
            for (int i = 0; i < Math.Min(w, 10); i++)
                for (int j = 0; j < Math.Min(h, 10); j++)
                {
                    var tile = new DXObject();
                    Images.Interface.get__CellAvailable().SetImageFor(tile);
                    tile.X = i;
                    tile.Y = j;
                    tile.Size = new Size(1, 1);
                    tile.InheritImageAttributes = false;
                    tile.Opacity = 0.55f;
                    tile.Saturation = 2f;
                    tile.HueRotation = turn;
                    box.AddObject(tile);
                }
            DXIsometricGridObject.Current.IsometricMiddle.AddObject(box);
            return box;
        }

        /// <summary>A copy of the building's picture (its preview entity's scene object) standing at a world point.</summary>
        private static DXObject CopyPicture(ZXEntity template, PointF worldCenter, float alpha)
        {
            DXObject preview = template.SceneObject;
            if (preview == null || DXIsometricGridObject.Current == null) return null;
            var image = (DXObject)preview.Clone();
            image.Opacity = 0.55f * alpha;
            DXIsometricGridObject.Current.AddObject(image);
            image.Center = DXWorldGrid.ScenePointFromWorldPoint(worldCenter);
            return image;
        }

        /// <summary>
        /// An order was applied on its tick (main thread, frame start; ours or a teammate's): its ghost goes, the building is
        /// real now (or the game refused it). Display only: removes a picture, reads nothing of the simulation.
        /// </summary>
        public static void Applied(int player, int commandId, PointF mouse)
        {
            // The order went through text (network, replay): compare the position with a small margin.
            int i = Ghosts.FindIndex(g => g.Player == player && Same(g.CommandId, g.Mouse, commandId, mouse));
            if (i >= 0)
            {
                if (player != Lockstep.LocalPlayer)
                {
                    RemoteApplied++;
                    Log.Info("PendingBuildGhosts: player " + player + "'s " + Ghosts[i].What + " ghost: its order was applied (" + Ghosts[i].Unpaused.Elapsed.TotalSeconds.ToString("0.0") + " s unpaused)");
                }
                Remove(i);
            }
            else if (player != Lockstep.LocalPlayer)
            {
                RecentlyApplied.Add((player, commandId, mouse, Clock.ElapsedMilliseconds));
                if (RecentlyApplied.Count > 200) RecentlyApplied.RemoveRange(0, 100);
            }
        }

        private static bool Same(int idA, PointF a, int idB, PointF b) =>
            idA == idB && Math.Abs(a.X - b.X) < 0.01f && Math.Abs(a.Y - b.Y) < 0.01f;

        private static bool WasApplied(int player, int commandId, PointF mouse)
        {
            long now = Clock.ElapsedMilliseconds;
            RecentlyApplied.RemoveAll(r => now - r.At > 10000);
            return RecentlyApplied.Any(r => r.Player == player && Same(r.CommandId, r.Mouse, commandId, mouse));
        }

        /// <summary>Every frame (main thread): teammates' new ghosts; a ghost whose order never came (refused, or lost) goes after 10 s of running game.</summary>
        public static void Frame()
        {
            if (!_hooked) { _hooked = true; Session.RemoteGhost += OnRemoteGhost; }
            if (!Determinism.DeterminismTest.LevelReady) return; // a load runs: nothing is drawn, added or removed until it is done
            int generation = _loadGeneration;
            if (generation != _seenGeneration)
            {
                _seenGeneration = generation;
                if (Ghosts.Count > 0) Log.Info("PendingBuildGhosts: a level was loaded (resync or new game): " + Ghosts.Count + " ghost(s) cleared");
                Clear();
            }
            if (!Incoming.IsEmpty && DXIsometricGridObject.Current != null) ShowIncoming();
            if (Ghosts.Count == 0) return;
            bool paused = DXGame.Current?.Paused == true;
            // Test (screenshots): the camera stays on the newest teammate's ghost for 20 s, also while paused.
            if (Determinism.DeterminismTest.CurrentConfig?.TestCenterOnRemoteGhost == true)
            {
                Ghost follow = Ghosts.LastOrDefault(x => x.Player != Lockstep.LocalPlayer && x.Age.Elapsed.TotalSeconds < 20);
                if (follow != null) ZXSystem_GameLevel.get_Current()?.CenterCameraAtCell(follow.Cell, 14);
            }
            for (int i = Ghosts.Count - 1; i >= 0; i--)
            {
                Ghost g = Ghosts[i];
                if (g.DescribeNextFrame && g.Age.ElapsedMilliseconds > 500)
                {
                    // Half a second later, after the scene laid them out: on screen or not (pixel area), drawn or not.
                    g.DescribeNextFrame = false;
                    DXObject cells = (DXObject)g.Cells ?? g.Cursor;
                    Log.Info("PendingBuildGhosts: player " + g.Player + "'s " + g.What + " ghost 0.5 s later: cells " + Describe(cells) + "; picture " + (g.Image == null ? "none" : Describe(g.Image))
                        + "; camera centre " + DXScene.Current?.CameraCenter + " (scene) = cell " + (DXScene.Current == null ? "?" : DXWorldGrid.CellFromPoint(DXWorldGrid.WorldPointFromScenePoint(DXScene.Current.CameraCenter)).ToString()));
                }
                if (paused) g.Unpaused.Stop(); else g.Unpaused.Start();
                if (g.Unpaused.Elapsed.TotalSeconds > 10)
                {
                    if (g.Player != Lockstep.LocalPlayer)
                    {
                        RemoteExpired++;
                        Log.Info("PendingBuildGhosts: player " + g.Player + "'s " + g.What + " ghost expired (no order applied within 10 s unpaused: refused or lost)");
                    }
                    Remove(i);
                }
            }
        }

        public static int Count => Ghosts.Count;
        public static int CountOf(int player) => Ghosts.Count(g => g.Player == player);
        public static int RemoteCount => Ghosts.Count(g => g.Player != Lockstep.LocalPlayer);

        /// <summary>Test: let one placement through although a ghost stands there (to test BuildOverlapGuard).</summary>
        public static bool SkipOverlapCheck;

        /// <summary>
        /// A placement on cells where a placement (ours or a teammate's) is still on its way (user, 2026-12-03: walls on top
        /// of each other): refused at the click, as the game refuses an occupied cell. UI only; the simulation has its own
        /// check (Determinism.BuildOverlapGuard) for placements of several players in the same tick.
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
            RecentlyApplied.Clear();
        }

        private static void Remove(int i)
        {
            try { Ghosts[i].Cursor?.Hide(); } catch { }
            try { Ghosts[i].Cells?.RemoveFromScene(); } catch { }
            try { Ghosts[i].Image?.RemoveFromScene(); } catch { }
            Ghosts.RemoveAt(i);
        }

        /// <summary>Diagnostics: where a ghost object is and whether the scene draws it.</summary>
        private static string Describe(DXObject o)
        {
            if (o == null) return "null";
            try
            {
                return "[center " + o.Center + ", size " + o.Size + ", in scene " + (o.Scene != null) + ", parent " + (o.Parent == null ? "none" : o.Parent.GetType().Name + (o.Parent == DXIsometricGridObject.Current?.IsometricMiddle ? " (IsometricMiddle)" : o.Parent == DXIsometricGridObject.Current ? " (isometric grid)" : ""))
                    + ", visible " + o.Visible + ", clipped " + o.IsCliped + ", opacity " + o.Opacity + ", z " + o.Z + ", pixel area " + o._PixelArea + "]";
            }
            catch (Exception ex) { return "[describe failed: " + ex.Message + "]"; }
        }

        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.UnLoadLevel))]
        private static class UnloadPatch
        {
            [HarmonyPrefix]
            private static void Prefix() => Clear();
        }

        /// <summary>
        /// Every level load, also a resync's reload of the host's save (which never calls UnLoadLevel; 2026-12-04 test: a ghost
        /// survived a /resync and expired 10 s after unpausing). Only a counter and the thread-safe queue here, as the load may
        /// not run on the main thread; Frame() removes the ghosts.
        /// </summary>
        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.LoadLevel))]
        private static class LoadPatch
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                _loadGeneration++;
                while (Incoming.TryDequeue(out _)) { }
            }
        }
    }
}
