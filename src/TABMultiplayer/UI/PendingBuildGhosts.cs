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
    /// comes, so nothing showed until unpausing. Now the local player's pending placements are drawn on the order's target
    /// cells, until that order is applied (then the real building takes over), or the level ends. Display only: no entity
    /// is created, nothing of the simulation changes.
    ///
    /// Teammates' placements too (user, 2026-12-03/04: "in co-op, also while paused"). A placement sends a side message at
    /// the click (Session S.GHOST, like a ping; never through the lockstep), and the teammates draw it in the placer's
    /// colour until the order is applied on its tick, or 10 s of running game passed (a refused placement). Strictly display
    /// only, built on 2026-12-04 to avoid every hazard of the first try (2c9aeaf, reverted):
    /// - no OCellAreaCursor for any ghost (ours too since the second test round): that cursor writes the shared command
    ///   template's position and cell, reads the simulation grid (CanBeBuiltAtCell) and adds an energy preview. A ghost is
    ///   a plain container of the cursor's cell tiles with a pulsing outline in the player's colour, in the layer above
    ///   buildings, plus the building's picture made from the template's gallery image (the template never had a scene
    ///   object: the game draws no building under its own cursor);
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
            public DXObject Cells;          // a container of cell tiles plus a coloured outline, above buildings
            public List<DXObject> Pictures = new List<DXObject>(); // the building's picture(s), in the object layer
            public DXObject Label;          // a teammate's name over the ghost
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
        private static readonly ConcurrentQueue<(int Player, int CommandId, PointF Mouse, Rectangle Area)> Incoming = new ConcurrentQueue<(int, int, PointF, Rectangle)>();

        /// <summary>Orders applied in the last seconds (player, command, mouse): a teammate's hint that arrives after its order is not shown.</summary>
        private static readonly List<(int Player, int CommandId, PointF Mouse, long At)> RecentlyApplied = new List<(int, int, PointF, long)>();
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

        private static bool _hooked;

        /// <summary>Test counters (RemoteGhostTest): teammates' ghosts shown, taken over by their applied order, expired, cleared by a level load.</summary>
        public static long RemoteShown, RemoteApplied, RemoteExpired, RemoteCleared;

        /// <summary>A placement was just deferred to the lockstep (main thread, input time).</summary>
        public static void Placed(ZXSystem_GameLevel level, int commandId, PointF mouse)
        {
            try
            {
                if (level == null) return;
                if (!(level._CurrentCommand is EntityCommand ec) || ec.Entity == null || !(ec is Build || ec is EntityBonusCreation)) return;
                // Where the building will stand: the order's own target cell area (the game's cursor centred it on the clicked
                // cell, turned or not). 2026-12-04: our ghost used a fresh OCellAreaCursor shown once, which keeps the left edge
                // of its first 1x1 size, so a 3x1 gate showed one cell off; and that cursor wrote the shared template's cell.
                Rectangle area = level._CurrentTarget.get_CellArea();
                if (area.Width <= 0 || area.Height <= 0) area = AreaAround(ec.Entity, level._MouseCell);
                Ghost ghost = Draw(Lockstep.LocalPlayer, ec.Entity, area, commandId, mouse, level._MouseCell);
                Ghosts.Add(ghost);
                Log.Info("PendingBuildGhosts: own " + ghost.What + " ghost on " + area + ": cells " + Describe(ghost.Cells) + "; picture " + PictureText(ghost));
                if (ec is Build) Session.SendGhost(commandId, mouse, area); // the teammates see it at once, also while paused
            }
            catch (Exception ex) { Log.Error("PendingBuildGhosts: could not show a ghost", ex); }
        }

        /// <summary>Network: a teammate placed a building (Session S.GHOST, sent at their click). Only queued here.</summary>
        private static void OnRemoteGhost(int player, int commandId, PointF mouse, Rectangle area)
        {
            if (player == Lockstep.LocalPlayer || commandId == -1) return;
            // During a (re)load the hint belongs to the game being replaced: dropped (a resync reloads the host's save).
            if (!Determinism.DeterminismTest.LevelReady) { Log.Info("PendingBuildGhosts: player " + player + "'s placement hint dropped (level loading)"); return; }
            Incoming.Enqueue((player, commandId, mouse, area));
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
                    Point cell = DXWorldGrid.CellFromPoint(item.Mouse);
                    Rectangle area = item.Area.Width > 0 && item.Area.Height > 0 ? item.Area : AreaAround(template, cell); // older builds send no area
                    Ghost ghost = Draw(player, template, area, item.CommandId, item.Mouse, cell);
                    Ghosts.Add(ghost);
                    RemoteShown++;
                    Log.Info("PendingBuildGhosts: player " + player + "'s " + ghost.What + " shows as a ghost on " + area + " (clicked " + cell + ", not applied yet" + (DXGame.Current?.Paused == true ? ", paused" : "") + ")");
                    Log.Info("PendingBuildGhosts: teammate ghost objects: cells " + Describe(ghost.Cells) + "; picture " + PictureText(ghost));
                    if (Determinism.DeterminismTest.CurrentConfig?.TestCenterOnRemoteGhost == true) ZXSystem_GameLevel.get_Current()?.CenterCameraAtCell(cell, 14);
                }
                catch (Exception ex) { Log.Error("PendingBuildGhosts: could not show a teammate's ghost", ex); }
            }
        }

        /// <summary>
        /// The cells a building of this size covers when the game's placement cursor stands on <paramref name="cell"/>
        /// (OCellAreaCursor.SetCell with the cursor already at the building's size): centred, half a cell further for even sizes.
        /// </summary>
        private static Rectangle AreaAround(ZXEntity template, Point cell)
        {
            int w = Math.Max(1, (int)Math.Round(template.Width)), h = Math.Max(1, (int)Math.Round(template.Height));
            PointF c = DXWorldGrid.PointFromCell_Center(cell);
            if (!template.IsOneCellSize)
            {
                if (w % 2 == 0) c.X += 0.5f;
                if (h % 2 == 0) c.Y += 0.5f;
            }
            return new Rectangle((int)Math.Round(c.X - w / 2f), (int)Math.Round(c.Y - h / 2f), w, h);
        }

        /// <summary>
        /// One ghost, display only: cell tiles in the player's colour with a pulsing outline, in the layer above buildings
        /// (so it shows on top of a Command Center and never looks like the game's own green cursor), plus the building's
        /// picture standing where it will stand. Nothing of the template is changed; no entity is made.
        /// </summary>
        private static Ghost Draw(int player, ZXEntity template, Rectangle area, int commandId, PointF mouse, Point cell)
        {
            Color color = Settlements.Colors.PlayerColor(player);
            var ghost = new Ghost { Player = player, CommandId = commandId, Mouse = mouse, Area = area, What = template.GetType().Name, Cell = cell, DescribeNextFrame = true };
            ghost.Cells = CellTiles(area, color);
            try { ghost.Pictures = Pictures(template, area); }
            catch (Exception ex) { Log.Error("PendingBuildGhosts: the building's picture failed (cells only)", ex); }
            if (player != Lockstep.LocalPlayer)
            {
                try { ghost.Label = NameLabel(player, area, color); }
                catch (Exception ex) { Log.Error("PendingBuildGhosts: the name label failed", ex); }
            }
            return ghost;
        }

        private static DXObject CellTiles(Rectangle area, Color color)
        {
            int w = area.Width, h = area.Height;
            var box = new DXObject();
            box.InheritImageAttributes = false;
            box.X = area.X;
            box.Y = area.Y;
            box.Width = w;
            box.Height = h;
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
                    tile.Opacity = 0.45f;
                    tile.Saturation = 2f;
                    tile.HueRotation = turn;
                    box.AddObject(tile);
                }
            // A coloured outline around the whole building, pulsing: tells a ghost from the game's own placement cursor.
            var outline = new DXObject("TABMP-ghost-outline", DXImage.FromColor(Color.FromArgb(70, color)));
            outline.InheritImageAttributes = false;
            outline.X = 0;
            outline.Y = 0;
            outline.Width = w;
            outline.Height = h;
            outline.Border = new DXShaderEffect_Border(color, 8, DXShaderEffect_Border.TBorderUnit.InPixels, DXShaderEffect_Border.TBorderType.Frame);
            DXClip pulse = outline.Animation.NewClip(loop: true);
            pulse.NewTransition(700).RangeOpacity = new DXRange<float?>(1f, 0.35f);
            pulse.NewTransition(700).RangeOpacity = new DXRange<float?>(0.35f, 1f);
            box.AddObject(outline);
            DXIsometricGridObject.Current.IsometricTop.AddObject(box); // above buildings (the layer the game's birds fly in)
            return box;
        }

        /// <summary>
        /// The building's picture without an entity: the template's visual components (an image or a clip) hold the picture
        /// in the project's gallery; a plain scene object gets that picture, sized and anchored the way
        /// DXComponentVisual.UpdateArea does for a real building on these cells. Read only: nothing of the template changes.
        /// </summary>
        private static List<DXObject> Pictures(ZXEntity template, Rectangle area)
        {
            var list = new List<DXObject>();
            DXEntityTemplate t = template.Template;
            if (t == null || template.Components == null || DXIsometricGridObject.Current == null) return list;
            if (t.PerspectiveType != DXEntityTemplate.TypeOfPerspective.Isometric) return list;
            DumpComponents(template);
            foreach (DXComponent c in template.Components.ToList())
            {
                if (list.Count >= 4) break;
                if (c is DXComponentAtlasClip atlasClip)
                {
                    DXObject a = AtlasPicture(atlasClip, t, area);
                    if (a != null) list.Add(a);
                    continue;
                }
                if (!(c is DXComponentVisual visual)) continue;
                DXComponentVisual.SceneResourceTemplateConfiguration config = visual.TemplateConfiguration;
                if (config == null) continue;
                DXImage image;
                SizeF aspect;
                try
                {
                    image = visual.GetGalleryImage();
                    aspect = visual.GetAspectRatio() ?? new SizeF(1f, 1f);
                }
                catch { continue; } // a clip component without its clip
                if (image == null || image == DXImage.Empty) continue;
                if (aspect.Width <= 0 || aspect.Height <= 0) aspect = new SizeF(1f, 1f);
                var o = new DXObject("TABMP-ghost-picture", image);
                o.InheritImageAttributes = false;
                if (t.DrawingLayer == DXEntityTemplate.TypeOfDrawingLayer.Object && config.SceneArrange == DXComponentVisual.TypeOfCellArrange.BottomCenterToCellCorner)
                {
                    float width = area.Width * 1.4142135f * config.SceneScalingFactor;
                    float height = aspect.Height / aspect.Width * width;
                    o.Width = width;
                    o.Height = height;
                    PointF bottom = DXWorldGrid.ScenePointFromWorldPoint(new PointF(area.Right, area.Bottom));
                    bottom.X += config.SceneOffsetFactorX * width;
                    bottom.Y += config.SceneOffsetFactorY * height;
                    o.BottomCenter = bottom;
                }
                else continue; // other arrangements (ground decals) are not a building's picture
                PointF centre = new PointF(area.X + area.Width / 2f, area.Y + area.Height / 2f);
                o.Z = DXWorldGrid.GetZ(t.LevelZ, centre, 0f, t.LevelZ_Offset, t.Z_Offset); // sorted among the buildings like a real one
                o.Opacity = 0.6f;
                DXIsometricGridObject.Current.AddObject(o);
                list.Add(o);
            }
            return list;
        }

        /// <summary>
        /// An atlas clip (the sprite sheet most buildings are drawn from): its first frame, placed the way
        /// DXComponentAtlasClip.OnUpdateSceneObjectParallel places a building's frame. The atlas is the game's shared,
        /// cached sprite sheet: only read.
        /// </summary>
        private static DXObject AtlasPicture(DXComponentAtlasClip clip, DXEntityTemplate t, Rectangle area)
        {
            try
            {
                DXComponentAtlasClip.TTemplateConfiguration cfg = clip.TemplateConfiguration;
                if (cfg == null || string.IsNullOrWhiteSpace(cfg.File) || t.DrawingLayer != DXEntityTemplate.TypeOfDrawingLayer.Object) return null;
                DXAtlas atlas = DXAtlas.GetAtlas(cfg.File);
                List<DXAtlasImageInfo> frames = atlas?.GetFrames(cfg.Name);
                if (atlas?.FullImage == null || frames == null || frames.Count == 0) return null;
                DXAtlasImageInfo frame = atlas.GetFrame(frames, 0f);
                if (frame == null) return null;
                var o = new DXObject("TABMP-ghost-picture");
                o.InheritImageAttributes = false;
                o.Image = atlas.FullImage;
                frame.SetImageFor(o);
                float width = area.Width * 1.4142135f * cfg.SceneScalingFactor;
                float height = frame.OriginalRatioY * width;
                o.Width = width;
                o.Height = height;
                PointF bottom = DXWorldGrid.ScenePointFromWorldPoint(new PointF(area.Right, area.Bottom));
                bottom.X += cfg.SceneOffsetFactor.X * width;
                bottom.Y += cfg.SceneOffsetFactor.Y * height;
                o.BottomCenter = bottom;
                o.Z = DXWorldGrid.GetZ(t.LevelZ, new PointF(area.X + area.Width / 2f, area.Y + area.Height / 2f), 0f, t.LevelZ_Offset, t.Z_Offset);
                o.Opacity = 0.6f;
                DXIsometricGridObject.Current.AddObject(o);
                return o;
            }
            catch (Exception ex) { Log.Error("PendingBuildGhosts: atlas picture of " + t?.Name + " failed", ex); return null; }
        }

        private static readonly HashSet<string> Dumped = new HashSet<string>();

        /// <summary>Once per building type: which components it has (to see what draws its sprite).</summary>
        private static void DumpComponents(ZXEntity template)
        {
            string name = template.GetType().Name;
            if (!Dumped.Add(name)) return;
            try
            {
                Log.Info("PendingBuildGhosts: " + name + " components: " + string.Join(", ", template.Components.Select(c =>
                {
                    string s = c.GetType().Name;
                    if (c is DXComponentAtlasClip ac && ac.TemplateConfiguration != null) s += "(atlas " + ac.TemplateConfiguration.File + " / " + ac.TemplateConfiguration.Name + ")";
                    else if (c is DXComponentVisual) s += "(visual " + c.TemplateConfiguration?.GetType().Name + ")";
                    return s;
                })) + "; layer " + template.Template?.DrawingLayer + ", perspective " + template.Template?.PerspectiveType);
            }
            catch (Exception ex) { Log.Error("PendingBuildGhosts: component dump failed", ex); }
        }

        private static string PictureText(Ghost g) =>
            g.Pictures.Count == 0 ? "none (no image, clip or atlas component with a picture; see the components line)" : g.Pictures.Count + ": " + string.Join(", ", g.Pictures.Select(Describe));

        /// <summary>
        /// A teammate's name over their ghost, in their colour (2026-12-04: a green teammate's ghost looked just like the
        /// game's own green placement cursor; the cursor never carries a name). Built like the cursor's own text.
        /// </summary>
        private static DXObject NameLabel(int player, Rectangle area, Color color)
        {
            if (DXScene.Current == null) return null;
            string name = player >= 1 && player <= Session.Slots.Length ? Session.Slots[player - 1].Name : null;
            var label = new DXTextObject();
            label.TextRenderer = (DXTextRenderer)TextTemplates.Interface.get_TitleSmall().Clone();
            label.State.AreaStyle = DXObjectState.TAreaStyle.CenterInParentCoordinates_SizeInPixels;
            label.Size = new SizeF(320f, 50f).Scale(DXScene.ScreenVirtualUnit);
            label.Z = 399999999;
            label.TextRenderer.TextAlign = ContentAlignment.MiddleCenter;
            label.InheritImageAttributes = false;
            label.ColorHue = color;
            DXScene.Current.AddObject(label);
            label.Center = DXWorldGrid.ScenePointFromWorldPoint(new PointF(area.X, area.Y)); // the ghost's top corner
            label.Text = (string.IsNullOrWhiteSpace(name) ? "" : name + " ") + "(P" + player + ")";
            return label;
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
                    Log.Info("PendingBuildGhosts: player " + g.Player + "'s " + g.What + " ghost 0.5 s later: cells " + Describe(g.Cells) + "; picture " + PictureText(g)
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
            RemoteCleared += RemoteCount;
            for (int i = Ghosts.Count - 1; i >= 0; i--) Remove(i);
            while (Incoming.TryDequeue(out _)) { }
            RecentlyApplied.Clear();
        }

        private static void Remove(int i)
        {
            try { Ghosts[i].Cells?.RemoveFromScene(); } catch { }
            try { Ghosts[i].Label?.RemoveFromScene(); } catch { }
            foreach (DXObject p in Ghosts[i].Pictures) { try { p.RemoveFromScene(); } catch { } }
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
