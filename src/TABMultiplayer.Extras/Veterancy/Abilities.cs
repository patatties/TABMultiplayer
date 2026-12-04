using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using DXVision;
using ZX;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.Extras.Veterancy
{
    /// <summary>
    /// The unique rank-5 abilities of Expert Veterancy (phase 2; user, 2026-12-03: "fat upgrades"). They run at the end of
    /// every logic tick on the logic thread, one unit after another in ID order, so every PC does the same: the same
    /// targets (sorted by ID), the same damage, on the same tick. Damage goes through the unit's own attack command
    /// (ZXCommand.PerformAttackEffectOnTarget), so kills, experience, blood and the game's bookkeeping are the game's own.
    /// Cooldowns live here (not saved): after a reload every PC starts them anew, the same way.
    /// </summary>
    internal static class Abilities
    {
        private const int Every = 15; // ticks between ability checks (half a second)

        /// <summary>Per unit: the tick its ability is ready again.</summary>
        private static readonly Dictionary<ulong, long> ReadyAt = new Dictionary<ulong, long>();

        /// <summary>True while an ability deals its damage: the rank's damage bonus is not added on top.</summary>
        [ThreadStatic] internal static bool Dealing;

        private static readonly Dictionary<string, int> Used = new Dictionary<string, int>();

        public static void Reset() { ReadyAt.Clear(); Used.Clear(); }

        /// <summary>End of a logic tick (logic thread, nothing else of the simulation running).</summary>
        public static void OnTickEnd(long tick)
        {
            if (tick % Every != 0) return;
            DXGame game = DXGame.Current;
            if (game == null) return;
            List<HumanArmyUnit> units = game.Entities.OfType<HumanArmyUnit>()
                .Where(u => !u.Disposed && u.get_CLife() != null && u.get_CLife().IsAlive && ExpertVeterancy.Rank(u) >= 5)
                .OrderBy(u => u.ID).ToList();
            foreach (HumanArmyUnit u in units)
            {
                if (ReadyAt.TryGetValue(u.ID, out long ready) && tick < ready) continue;
                int cooldown = 0;
                try
                {
                    if (u is Titan) cooldown = Earthshaker(u);
                    else if (u is SoldierRegular) cooldown = Grenade(u);
                    else if (u is Thanatos) cooldown = Bombardment(u);
                }
                catch (Exception ex) { ExtrasEntry.Error("Abilities: " + u.GetType().Name + " " + u.ID + " failed", ex); cooldown = 300; }
                if (cooldown > 0) { ReadyAt[u.ID] = tick + cooldown; string k = u.GetType().Name; Used.TryGetValue(k, out int c); Used[k] = c + 1; }
            }
            if (tick % 900 == 0 && Used.Count > 0)
            {
                ExtrasEntry.Info("Abilities at tick " + tick + ": " + units.Count + " rank-5 unit(s) (" + string.Join(", ", units.GroupBy(x => x.GetType().Name).OrderBy(g => g.Key).Select(g => g.Key + " " + g.Count())) + "); used in the last 30 s: " + string.Join(", ", Used.OrderBy(kv => kv.Key).Select(kv => kv.Key + " " + kv.Value)));
                Used.Clear();
            }
            if (tick % 9000 == 0) // forget units that are gone
                foreach (ulong id in ReadyAt.Keys.Where(id => !units.Any(u => u.ID == id)).ToList()) ReadyAt.Remove(id);
        }

        // ---------------- the abilities (return: cooldown in ticks, 0 = not used now) ----------------

        /// <summary>Titan: a shockwave around itself when zombies close in: heavy damage to every zombie within 5 cells (from 2 zombies on).</summary>
        private static int Earthshaker(HumanArmyUnit titan)
        {
            List<ZXEntity> near = ZombiesAround(titan.Position, 5f);
            if (near.Count < 2) return 0;
            VisualEffects.ShowExplosion(ZXExplosionType.WoodAndStoneBig, titan.Position, new SizeF(4f, 4f), 0f);
            VisualEffects.VibrateCamera(titan.Cell, 0.8f);
            foreach (ZXEntity z in near) Hit(titan, z, 150);
            return 240; // 8 s
        }

        /// <summary>Soldier: an under-barrel grenade on the nearest zombie within 6 cells: damage to everything within 1.5 cells of it.</summary>
        private static int Grenade(HumanArmyUnit soldier)
        {
            ZXEntity target = ZombiesAround(soldier.Position, 6f).OrderBy(z => Dist2(z.Position, soldier.Position)).ThenBy(z => z.ID).FirstOrDefault();
            if (target == null) return 0;
            Blast(soldier, target.Position, 1.5f, 60, ZXExplosionType.ExplosionSmallFire);
            return 180; // 6 s
        }

        /// <summary>Thanatos: a barrage of 6 rockets around the zombie with the most others near it within 9 cells.</summary>
        private static int Bombardment(HumanArmyUnit thanatos)
        {
            List<ZXEntity> inRange = ZombiesAround(thanatos.Position, 9f);
            if (inRange.Count < 5) return 0;
            ZXEntity center = inRange.OrderByDescending(z => inRange.Count(o => Dist2(o.Position, z.Position) <= 4f)).ThenBy(z => z.ID).First();
            PointF c = center.Position;
            // Fixed pattern (no random): the centre and five points on a circle of 1.5 cells.
            Blast(thanatos, c, 1.5f, 80, ZXExplosionType.FireMedium);
            for (int i = 0; i < 5; i++)
            {
                double a = i * Math.PI * 2 / 5;
                Blast(thanatos, new PointF(c.X + 1.5f * (float)Math.Cos(a), c.Y + 1.5f * (float)Math.Sin(a)), 1.5f, 80, ZXExplosionType.FireMedium);
            }
            return 300; // 10 s
        }

        // ---------------- helpers ----------------

        private static void Blast(HumanArmyUnit actor, PointF at, float radius, int damage, ZXExplosionType look)
        {
            VisualEffects.ShowExplosion(look, at, new SizeF(radius * 1.6f, radius * 1.6f), 0f);
            foreach (ZXEntity z in ZombiesAround(at, radius)) Hit(actor, z, damage);
        }

        private static void Hit(HumanArmyUnit actor, ZXEntity zombie, int damage)
        {
            var command = actor.CurrentAttackCommand;
            if (command == null || zombie.Disposed || !(zombie.get_CLife()?.IsAlive ?? false)) return;
            Dealing = true;
            try { command.PerformAttackEffectOnTarget(actor, zombie, damage); }
            finally { Dealing = false; }
        }

        /// <summary>Living zombies within the radius, in ID order (the same list on every PC).</summary>
        private static List<ZXEntity> ZombiesAround(PointF p, float radius)
        {
            List<DXEntity> found = DXWorldGrid.GetEntitiesInCircle(p, radius, (uint)ZXBodyMask.Zombie);
            var list = new List<ZXEntity>();
            foreach (DXEntity e in found)
                if (e is Zombie z && !z.Disposed && (z.get_CLife()?.IsAlive ?? false) && !list.Contains(z)) list.Add(z);
            list.Sort((a, b) => a.ID.CompareTo(b.ID));
            return list;
        }

        private static float Dist2(PointF a, PointF b) => (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);
    }
}
