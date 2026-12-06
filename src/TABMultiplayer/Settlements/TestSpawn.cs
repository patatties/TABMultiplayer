using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using DXVision;
using ZX;
using ZX.Entities;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// Test only (ini TestSpawnUnits, e.g. "Lucifer*2,Thanatos,Mutant*2%40,Titan@200"; "%40": spawned with 40% life): at that tick, army units appear next to
    /// the first Command Center of player 1's settlement (the lowest-ID Command Center when there are no settlements), for
    /// tests of units a save does not have (Expert Veterancy: Lucifer, Thanatos, Mutant, Titan). The names are the game's
    /// unit templates (EntityTemplates.Units: Ranger, SoldierRegular, Sniper, Lucifer, Thanatos, Titan, Mutant, ...).
    /// The units are made on the logic tick in the order written (their IDs drawn there, the same on every PC), on the
    /// first free cells of a fixed ring search, and added to the scene at the next frame start, the way the game's own
    /// unit generator does it. Settlements gives them the settlement of the nearest start.
    /// </summary>
    internal static class TestSpawn
    {
        /// <summary>Units spawned with a life share ("Mutant%40"): their life is set 2 ticks later, once they are in the scene.</summary>
        private static readonly List<(DXEntity unit, int percent, long at)> LifeLater = new List<(DXEntity, int, long)>();

        public static void OnTickEnd(long tick)
        {
            for (int i = 0; i < LifeLater.Count; i++)
            {
                var (unit, percent, due) = LifeLater[i];
                if (tick < due) continue;
                LifeLater.RemoveAt(i--);
                ZX.Components.CLife life = (unit as ZXEntity)?.get_CLife();
                if (unit.Disposed || life == null || !life.IsAlive) continue;
                life.Life = Math.Max(1, (unit as ZXEntity).get_Params().Life * percent / 100);
                Log.Info("Test: " + (unit.Template?.Name ?? unit.GetType().Name) + " #" + unit.ID + " set to " + percent + "% life (" + life.Life + ") at tick " + tick);
            }
            string spec = Determinism.DeterminismTest.CurrentConfig?.TestSpawnUnits;
            if (string.IsNullOrWhiteSpace(spec)) return;
            int at = spec.LastIndexOf('@');
            if (at < 0 || !long.TryParse(spec.Substring(at + 1).Trim(), out long when) || when != tick) return;
            try { Spawn(spec.Substring(0, at), tick); }
            catch (Exception ex) { Log.Error("TestSpawn: failed", ex); }
        }

        /// <summary>
        /// Groups separated by '|'; a group ending in "#S" spawns next to settlement S's first Command Center (default:
        /// player 1's), e.g. "Ranger*8,SoldierRegular*8#1|Ranger*8,SoldierRegular*8#2@60". Groups run in the order written.
        /// </summary>
        private static void Spawn(string spec, long tick)
        {
            foreach (string group in spec.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string list = group;
                int settlement = 0, hash = group.LastIndexOf('#');
                bool neutral = false;
                if (hash >= 0)
                {
                    string where = group.Substring(hash + 1).Trim();
                    neutral = where.Equals("neutral", StringComparison.OrdinalIgnoreCase);
                    if (!neutral) int.TryParse(where, out settlement);
                    list = group.Substring(0, hash);
                }
                SpawnGroup(list, settlement, tick, neutral);
            }
        }

        private static void SpawnGroup(string list, int settlement, long tick, bool neutral = false)
        {
            DXEntity cc;
            if (neutral)
            {
                // "#neutral": next to the lowest-ID neutral joinable building (NeutralJoin test: the unit makes it join).
                var all = DXGame.Current.Entities.OfType<ZXEntity>().Where(e => !e.Disposed && e._Team == ZXTeamType.NeutralJoinable).OrderBy(e => e.ID).ToList();
                Log.Info("TestSpawn: " + all.Count + " neutral joinable building(s): " + string.Join(", ", all.Take(10).Select(e => (e.Template?.Name ?? e.GetType().Name) + " #" + e.ID + " at " + e.Cell)));
                cc = all.FirstOrDefault();
                if (cc == null) return;
            }
            else cc = settlement > 0 ? CommandCenterOfSettlement(settlement) : CommandCenterOfPlayer1();
            if (cc == null) { Log.Info("TestSpawn: no Command Center found at tick " + tick + (settlement > 0 ? " for settlement " + settlement : "")); return; }
            var cells = FreeCellsAround(cc).GetEnumerator();
            var made = new List<DXEntity>();
            foreach (string part in list.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = part.Trim();
                int count = 1, percent = 0;
                int pc = name.IndexOf('%');
                if (pc >= 0) { int.TryParse(name.Substring(pc + 1).Trim(), out percent); name = name.Substring(0, pc).Trim(); }
                int star = name.IndexOf('*');
                if (star >= 0) { int.TryParse(name.Substring(star + 1).Trim(), out count); name = name.Substring(0, star).Trim(); }
                MethodInfo getter = typeof(EntityTemplates.Units).GetMethod("get_" + name, BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                if (getter == null || !(getter.Invoke(null, null) is DXEntityTemplate template)) { Log.Info("TestSpawn: unknown unit template " + name); continue; }
                for (int i = 0; i < Math.Max(1, Math.Min(count, 50)); i++)
                {
                    if (!cells.MoveNext()) { Log.Info("TestSpawn: no free cell left"); break; }
                    DXEntity unit = template.CreateInstance();
                    unit.Cell = cells.Current;
                    made.Add(unit);
                    if (percent > 0 && percent < 100) LifeLater.Add((unit, percent, tick + 2));
                }
            }
            if (made.Count == 0) return;
            DXGame.Current.InvokeOnStartFrame(() => { foreach (DXEntity u in made) u.AddToScene(); });
            Log.Info("Test: spawned " + string.Join(", ", made.Select(u => (u.Template?.Name ?? u.GetType().Name) + " #" + u.ID + " at " + u.Cell))
                + " next to Command Center #" + cc.ID + " at tick " + tick);
        }

        private static DXEntity CommandCenterOfPlayer1() =>
            CommandCenterOfSettlement(Settlements.SettlementOfPlayer(1)) ?? AllCommandCenters().FirstOrDefault();

        private static DXEntity CommandCenterOfSettlement(int s) =>
            s > 0 ? AllCommandCenters().FirstOrDefault(c => Settlements.OwnerOf(c) == s) : null;

        private static List<CommandCenter> AllCommandCenters() =>
            DXGame.Current.Entities.OfType<CommandCenter>().Where(c => !c.Disposed).OrderBy(c => c.ID).ToList();

        /// <summary>Free walkable cells around the Command Center, nearest rings first, in a fixed order.</summary>
        private static IEnumerable<Point> FreeCellsAround(DXEntity cc)
        {
            Rectangle a = cc.CellArea;
            var used = new HashSet<Point>();
            for (int r = 1; r <= 12; r++)
                for (int x = a.Left - r; x < a.Right + r; x++)
                    for (int y = a.Top - r; y < a.Bottom + r; y++)
                    {
                        if (x > a.Left - r && x < a.Right + r - 1 && y > a.Top - r && y < a.Bottom + r - 1) continue; // only the ring's edge
                        var p = new Point(x, y);
                        if (!DXWorldGrid.ExistCell(p) || !used.Add(p)) continue;
                        if (DXWorldGrid.IsCellAvailable(p, (uint)ZXBlockMask.All)) yield return p;
                    }
        }
    }
}
