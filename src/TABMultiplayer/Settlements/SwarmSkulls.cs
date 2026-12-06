using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Components;
using ZX.Entities;
using ZX.GUI;
using ZX.Systems;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// One skull per horde on the minimap (user, 2026-12-06). The game shows one skull per wave generator
    /// (ZXMiniMapIndicatorInfectedSwarn, at the average cell of its zombies). With settlements a wave is split over the
    /// standing settlements (SwarmTargets), so that average lies between the hordes. Here the zombies of every skull
    /// are grouped by their target settlement, and every group gets its own skull at its own average cell.
    /// Display only: the game's indicator list is level state (it goes into the save), so it is left as it is; the
    /// groups are computed at the game's own indicator update (a safe point between logic and drawing) into a mod
    /// table, and the minimap draws extra copies of the skull. Versus: a horde heading for another settlement is only
    /// shown where the own settlement sees it (VersusFog).
    /// </summary>
    internal static class SwarmSkulls
    {
        private struct Group
        {
            public int Settlement; // the target settlement (0 = no settlement target)
            public Point Cell;
            public int Count;
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<ZXMiniMapIndicatorInfectedSwarn, Group[]> Groups = new Dictionary<ZXMiniMapIndicatorInfectedSwarn, Group[]>();

        /// <summary>Extra skull objects on the minimap, per indicator (index 0 is the game's own object).</summary>
        private static readonly Dictionary<ZXMiniMapIndicatorInfectedSwarn, List<DXObject>> Extras = new Dictionary<ZXMiniMapIndicatorInfectedSwarn, List<DXObject>>();
        private static OMiniMap _owner;

        private static readonly Stopwatch LogClock = Stopwatch.StartNew();
        private static string _lastLog;
        private static int _logs;

        public static void Reset()
        {
            lock (Gate) Groups.Clear();
            Extras.Clear();
            _owner = null;
            _lastLog = null;
            _logs = 0;
        }

        /// <summary>The game's indicator update (safe point): group the indicator's zombies by target settlement.</summary>
        [HarmonyPatch(typeof(ZXMiniMapIndicatorInfectedSwarn), nameof(ZXMiniMapIndicatorInfectedSwarn.Update))]
        private static class GroupPatch
        {
            [HarmonyPostfix]
            private static void Postfix(ZXMiniMapIndicatorInfectedSwarn __instance)
            {
                try { Regroup(__instance); }
                catch (Exception ex) { Log.Error("SwarmSkulls: grouping failed", ex); }
            }
        }

        private static void Regroup(ZXMiniMapIndicatorInfectedSwarn mi)
        {
            Group[] result = null;
            List<CommandCenter> standing = SwarmTargets.LastStanding;
            List<Unit> units = mi._Units;
            if (Settlements.Active && units != null && standing != null && standing.Count >= 2)
            {
                var sums = new SortedDictionary<int, long[]>(); // settlement -> x, y, n
                lock (units)
                {
                    foreach (Unit u in units)
                    {
                        if (u == null || u.Disposed) continue;
                        CLife life = u.get_CLife();
                        if (life == null || !life.IsAlive) continue;
                        CommandCenter cc = u is Zombie ? SwarmTargets.Pick(u, standing) : null;
                        int s = cc != null ? Settlements.OwnerOf(cc) : 0;
                        if (!sums.TryGetValue(s, out long[] sum)) sums[s] = sum = new long[3];
                        Point c = u.Cell;
                        sum[0] += c.X;
                        sum[1] += c.Y;
                        sum[2]++;
                    }
                }
                if (sums.Count >= 2)
                    result = sums.Select(p => new Group { Settlement = p.Key, Cell = new Point((int)(p.Value[0] / p.Value[2]), (int)(p.Value[1] / p.Value[2])), Count = (int)p.Value[2] }).ToArray();
            }
            lock (Gate)
            {
                if (result != null) Groups[mi] = result;
                else Groups.Remove(mi);
            }
        }

        /// <summary>The minimap's indicator pass (main thread, every drawn frame): one skull per group.</summary>
        [HarmonyPatch(typeof(OMiniMap), nameof(OMiniMap.UpdateIndicators))]
        private static class DrawPatch
        {
            [HarmonyPostfix]
            private static void Postfix(OMiniMap __instance)
            {
                try { Draw(__instance); }
                catch (Exception ex) { Log.Error("SwarmSkulls: drawing failed", ex); }
            }
        }

        private static readonly HashSet<ZXMiniMapIndicatorInfectedSwarn> Used = new HashSet<ZXMiniMapIndicatorInfectedSwarn>();
        private static readonly List<string> Shown = new List<string>();

        private static void Draw(OMiniMap map)
        {
            if (!ReferenceEquals(map, _owner))
            {
                Extras.Clear(); // the old minimap's objects went with its scene
                _owner = map;
            }
            Used.Clear();
            Shown.Clear();
            int skulls = 0;
            bool fog = VersusFog.Active && !VersusFog.Spectating;
            int own = Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            foreach (DXObject o in map._OIndicators)
            {
                if (!(o.Tag is ZXMiniMapIndicatorInfectedSwarn mi)) continue;
                Group[] groups;
                lock (Gate) Groups.TryGetValue(mi, out groups);
                if (groups == null)
                {
                    if (o.Visible) { skulls++; Shown.Add("all@" + mi.Cell.X + "," + mi.Cell.Y); }
                    continue;
                }
                var visible = new List<Group>();
                foreach (Group g in groups)
                    if (!fog || g.Settlement == own || VersusFog.IsCellWatched(SysMiniMapUpdater.Current, g.Cell.X, g.Cell.Y)) visible.Add(g);
                if (visible.Count == 0)
                {
                    o.Visible = false;
                    continue;
                }
                Used.Add(mi);
                if (!Extras.TryGetValue(mi, out List<DXObject> extra)) Extras[mi] = extra = new List<DXObject>();
                Place(map, o, mi, visible[0].Cell);
                for (int i = 1; i < visible.Count; i++)
                {
                    if (extra.Count < i) extra.Add(NewSkull(map, mi));
                    DXObject x = extra[i - 1];
                    x.Visible = true;
                    Place(map, x, mi, visible[i].Cell);
                }
                for (int i = visible.Count - 1; i < extra.Count; i++) extra[i].Visible = false;
                foreach (Group g in visible) Shown.Add("s" + g.Settlement + "@" + g.Cell.X + "," + g.Cell.Y + " n=" + g.Count);
                skulls += visible.Count;
            }
            // Skulls of finished waves (every live indicator has its object by now: the game made it just before).
            lock (Gate)
            {
                if (Groups.Count > 0)
                {
                    var live = new HashSet<ZXMiniMapIndicatorInfectedSwarn>(map._OIndicators.Select(o => o.Tag).OfType<ZXMiniMapIndicatorInfectedSwarn>());
                    foreach (ZXMiniMapIndicatorInfectedSwarn gone in Groups.Keys.Where(k => !live.Contains(k)).ToList()) Groups.Remove(gone);
                }
            }
            foreach (ZXMiniMapIndicatorInfectedSwarn mi in Extras.Keys.Where(k => !Used.Contains(k)).ToList())
            {
                foreach (DXObject x in Extras[mi])
                {
                    x.RemoveFromScene();
                    DXPool.Free(x);
                }
                Extras.Remove(mi);
            }
            LogState(skulls);
        }

        private static DXObject NewSkull(OMiniMap map, ZXMiniMapIndicatorInfectedSwarn mi)
        {
            // As the game makes an indicator object (OMiniMap.UpdateIndicators); the Tag gives the same help text.
            DXObject o = DXPool.New<DXObject>();
            o.InheritImageAttributes = false;
            o.Tag = mi;
            mi.ProjectImage.SetImageFor(o);
            map.AddObject(o);
            mi.SetObjectStyle(o);
            o.MaxDimension = DXScene.ScreenVirtualUnit * 12f;
            o.Z = 2147483547;
            if (mi.Blink)
            {
                DXClip clip = o.Animation.NewClip(loop: true);
                clip.NewTransition(60).RangeContrast = new DXRange<float?>(1f, 1.5f);
                clip.NewTransition(60).RangeContrast = new DXRange<float?>(1.5f, 1f);
            }
            return o;
        }

        /// <summary>The game's placement: the skull at the cell, or an arrow at the minimap's edge when outside.</summary>
        private static void Place(OMiniMap map, DXObject o, ZXMiniMapIndicator mi, Point cell)
        {
            o.Center = map.MiniMapPointFromCell(cell);
            if (map.InnerArea.Contains(o.Center) || cell == Point.Empty)
            {
                o.Angle = 0f;
                mi.ProjectImage.SetImageFor(o);
                return;
            }
            Images.Interface.get__MinimapArrow().SetImageFor(o);
            if (o.X < 0f) o.Angle = 270f;
            else if (o.X > map.Width) o.Angle = 90f;
            else if (o.Y < 0f) o.Angle = 0f;
            else if (o.Y > o.Height) o.Angle = 180f;
            o.Center = DXHelper_Rectangle.RectConstrainedTo(o.Area, map.InnerArea).GetCenter();
        }

        /// <summary>For tests: "SwarmSkulls: N skull(s) ..." when the set changes, and every 5 s while a wave is on.</summary>
        private static void LogState(int skulls)
        {
            if (!Settlements.Active || (skulls == 0 && _lastLog == null)) return;
            string groups = string.Join("; ", Shown);
            string key = skulls + "|" + string.Join(";", Shown.Select(s => s.Split('@')[0]));
            bool changed = key != _lastLog;
            if (!changed && LogClock.ElapsedMilliseconds < 5000) return;
            if (_logs >= 300) return;
            _logs++;
            LogClock.Restart();
            _lastLog = skulls == 0 ? null : key;
            var sb = new StringBuilder("SwarmSkulls: ").Append(skulls).Append(" skull(s) on the minimap");
            if (skulls > 0) sb.Append(": ").Append(groups);
            sb.Append(" (tick ").Append(Determinism.DeterministicClock.Ticks).Append(')');
            Log.Info(sb.ToString());
        }
    }
}
