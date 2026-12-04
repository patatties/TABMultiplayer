using System;
using System.Collections.Concurrent;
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
    /// The rank abilities of Expert Veterancy (phase 2; user, 2026-12-03: "fat upgrades"), and the rank snapshot every
    /// hook reads.
    ///
    /// Everything that touches other entities runs here, at the end of every logic tick on the logic thread, with no
    /// other simulation work running: the rank-5 abilities (one unit after another in ID order), the follow-ups the
    /// damage hook queued during the tick (sorted, then done one after another) and the burning ground. Targets are always
    /// sorted (distance, then ID), so every PC does the same on the same tick. Damage goes through the unit's own attack
    /// command (ZXCommand.PerformAttackEffectOnTarget), so kills, experience, blood and burning are the game's own.
    /// Cooldowns, queued follow-ups and fire patches are not saved: after a load every PC starts them anew, the same way.
    /// </summary>
    internal static class Abilities
    {
        private const int Every = 15; // ticks between ability checks (half a second)

        // ---------------- rank snapshot (read on any thread during a tick, written only at a tick end) ----------------

        /// <summary>Rank per unit ID (units of rank 1+ only). Replaced or updated only at a tick end.</summary>
        private static Dictionary<ulong, int> _ranks = new Dictionary<ulong, int>();
        /// <summary>Mutants at rank 5 below half their life (Berserker), from the last check.</summary>
        private static HashSet<ulong> _berserk = new HashSet<ulong>();
        /// <summary>Units whose rank changed during the tick (AddExperience on entity threads).</summary>
        private static readonly ConcurrentQueue<Human> RankChanged = new ConcurrentQueue<Human>();
        private static bool _fullScan = true;

        internal static int RankNow(ulong id) => _ranks.TryGetValue(id, out int r) ? r : 0;
        internal static bool IsBerserk(ulong id) => _berserk.Contains(id);
        internal static void OnRankChanged(Human h) => RankChanged.Enqueue(h);

        // ---------------- queued follow-ups ----------------

        internal enum Kind { SniperPierce, Executioner, SoldierPierce, DoubleShot, Cleave, BurningGround, Napalm }

        private struct FollowUp
        {
            public Kind Kind; public HumanArmyUnit Actor; public ZXEntity Target; public int Damage;
        }

        private static readonly List<FollowUp> Pending = new List<FollowUp>();
        private static readonly object PendingLock = new object();

        /// <summary>From the damage hook (any entity thread): do this at the end of the tick.</summary>
        internal static void Queue(Kind kind, HumanArmyUnit actor, ZXEntity target, int damage)
        {
            lock (PendingLock)
            {
                if (Pending.Count < 20000) Pending.Add(new FollowUp { Kind = kind, Actor = actor, Target = target, Damage = damage });
            }
        }

        // ---------------- burning ground ----------------

        private sealed class FirePatch
        {
            public HumanArmyUnit Owner; public ulong OwnerId; public PointF At; public float Radius; public int Damage; public long Until; public bool Napalm;
        }

        private static readonly List<FirePatch> Patches = new List<FirePatch>();
        private const int MaxPatches = 80;

        // ---------------- state ----------------

        /// <summary>Per unit: the tick its ability is ready again (rank-5 abilities, Executioner, new fire patches).</summary>
        private static readonly Dictionary<ulong, long> ReadyAt = new Dictionary<ulong, long>();
        private static readonly Dictionary<ulong, long> PatchReadyAt = new Dictionary<ulong, long>();

        /// <summary>True while an ability deals its damage: no rank bonus on top, and no new follow-ups.</summary>
        [ThreadStatic] internal static bool Dealing;

        private static readonly Dictionary<string, int> Used = new Dictionary<string, int>();

        public static void Reset()
        {
            ReadyAt.Clear(); PatchReadyAt.Clear(); Used.Clear(); Patches.Clear();
            lock (PendingLock) Pending.Clear();
            while (RankChanged.TryDequeue(out _)) { }
            _ranks = new Dictionary<ulong, int>();
            _berserk = new HashSet<ulong>();
            _fullScan = true;
        }

        private static void Count(string what) { Used.TryGetValue(what, out int c); Used[what] = c + 1; }

        /// <summary>End of a logic tick (logic thread, nothing else of the simulation running).</summary>
        public static void OnTickEnd(long tick)
        {
            DXGame game = DXGame.Current;
            if (game == null) return;
            List<HumanArmyUnit> rank5 = null;
            if (_fullScan || tick % Every == 0) rank5 = Scan(game);
            else UpdateChangedRanks();

            Flush(tick);

            if (tick % Every == 0)
            {
                foreach (HumanArmyUnit u in rank5)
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
                    if (cooldown > 0) { ReadyAt[u.ID] = tick + cooldown; Count(u.GetType().Name); }
                }
                PulsePatches(tick);
            }

            if (tick % 900 == 0 && Used.Count > 0)
            {
                ExtrasEntry.Info("Abilities at tick " + tick + ": " + _ranks.Count + " ranked unit(s), " + (rank5?.Count ?? 0) + " at rank 5, " + _berserk.Count + " berserk, "
                    + Patches.Count + " fire patch(es); used in the last 30 s: " + string.Join(", ", Used.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + " " + kv.Value)));
                Used.Clear();
            }
            if (tick % 9000 == 0) // forget units that are gone
            {
                foreach (ulong id in ReadyAt.Keys.Where(id => !_ranks.ContainsKey(id)).ToList()) ReadyAt.Remove(id);
                foreach (ulong id in PatchReadyAt.Keys.Where(id => !_ranks.ContainsKey(id)).ToList()) PatchReadyAt.Remove(id);
            }
        }

        /// <summary>Rebuild the rank snapshot and the Berserker set from all army units; returns the rank-5 units in ID order.</summary>
        private static List<HumanArmyUnit> Scan(DXGame game)
        {
            _fullScan = false;
            while (RankChanged.TryDequeue(out _)) { } // the scan sees every rank anew
            var ranks = new Dictionary<ulong, int>();
            var berserk = new HashSet<ulong>();
            var rank5 = new List<HumanArmyUnit>();
            foreach (HumanArmyUnit u in game.Entities.OfType<HumanArmyUnit>())
            {
                if (u.Disposed) continue;
                CLife life = u.get_CLife();
                if (life == null || !life.IsAlive) continue;
                int r = ExpertVeterancy.Rank(u);
                if (r <= 0) continue;
                ranks[u.ID] = r;
                if (r >= 5)
                {
                    rank5.Add(u);
                    if (u is Mutant && life.Life * 2 < (u.get_Params()?.Life ?? 0)) berserk.Add(u.ID);
                }
            }
            rank5.Sort((a, b) => a.ID.CompareTo(b.ID));
            _ranks = ranks;
            _berserk = berserk;
            return rank5;
        }

        /// <summary>Ranks that changed during the tick (kills), into the snapshot. Per-key writes: order does not matter.</summary>
        private static void UpdateChangedRanks()
        {
            while (RankChanged.TryDequeue(out Human h))
            {
                if (h.Disposed) continue;
                int r = ExpertVeterancy.Rank(h);
                if (r > 0) _ranks[h.ID] = r; else _ranks.Remove(h.ID);
            }
        }

        // ---------------- follow-ups (queued by the damage hook) ----------------

        private static void Flush(long tick)
        {
            List<FollowUp> work;
            lock (PendingLock)
            {
                if (Pending.Count == 0) return;
                work = new List<FollowUp>(Pending);
                Pending.Clear();
            }
            // The queue's order depends on the threads; this sort makes it the same on every PC.
            work.Sort((a, b) =>
            {
                int c = a.Actor.ID.CompareTo(b.Actor.ID);
                if (c != 0) return c;
                c = a.Kind.CompareTo(b.Kind);
                if (c != 0) return c;
                c = a.Target.ID.CompareTo(b.Target.ID);
                return c != 0 ? c : a.Damage.CompareTo(b.Damage);
            });
            var executed = new HashSet<ulong>(); // Executioner: one free shot per Sniper per tick
            foreach (FollowUp f in work)
            {
                if (f.Actor.Disposed) continue;
                try
                {
                    switch (f.Kind)
                    {
                        case Kind.SniperPierce: Pierce(f, 4f, 3, 75, "SniperPierce"); break;
                        case Kind.SoldierPierce: Pierce(f, 2f, 1, 60, "SoldierPierce"); break;
                        case Kind.Executioner: if (!executed.Contains(f.Actor.ID) && Executioner(f)) executed.Add(f.Actor.ID); break;
                        case Kind.DoubleShot: DoubleShot(f); break;
                        case Kind.Cleave: Cleave(f); break;
                        case Kind.BurningGround: Fire(f, tick, napalm: false); break;
                        case Kind.Napalm: Fire(f, tick, napalm: true); break;
                    }
                }
                catch (Exception ex) { ExtrasEntry.Error("Abilities: " + f.Kind + " of " + f.Actor.ID + " failed", ex); }
            }
        }

        /// <summary>Sniper rank 4 / Soldier rank 4: the shot goes on through the target and hits up to <paramref name="max"/>
        /// zombies on the line behind it (within <paramref name="length"/> cells), each for a part of the shot's damage.</summary>
        private static void Pierce(FollowUp f, float length, int max, int percent, string name)
        {
            PointF a = f.Actor.Position, t = f.Target.Position;
            float dx = t.X - a.X, dy = t.Y - a.Y, d = (float)Math.Sqrt(dx * dx + dy * dy);
            if (d < 0.01f) return;
            dx /= d; dy /= d;
            var mid = new PointF(t.X + dx * length / 2, t.Y + dy * length / 2);
            var line = new List<(ZXEntity z, float along)>();
            foreach (ZXEntity z in ZombiesAround(mid, length / 2 + 0.6f))
            {
                if (z == f.Target) continue;
                float rx = z.Position.X - t.X, ry = z.Position.Y - t.Y;
                float along = rx * dx + ry * dy, across = Math.Abs(rx * dy - ry * dx);
                if (along > 0 && along <= length && across <= 0.6f) line.Add((z, along));
            }
            if (line.Count == 0) return;
            line.Sort((p, q) => p.along != q.along ? p.along.CompareTo(q.along) : p.z.ID.CompareTo(q.z.ID));
            int damage = Math.Max(1, f.Damage * percent / 100);
            for (int i = 0; i < line.Count && i < max; i++) Hit(f.Actor, line[i].z, damage);
            Count(name);
        }

        /// <summary>Sniper rank 5, Executioner: when its target is dead at the end of the tick, a free shot at once at the
        /// nearest other zombie in its range, with the same damage.</summary>
        private static bool Executioner(FollowUp f)
        {
            if (f.Target.get_CLife()?.IsAlive ?? false) return false;
            float range = (f.Actor.CurrentAttackCommand?.get_Params()?.ActionRange ?? 0f) + f.Actor.RangeBonus;
            if (range <= 0) return false;
            ZXEntity next = Nearest(ZombiesAround(f.Actor.Position, range), f.Actor.Position, f.Target);
            if (next == null) return false;
            VisualEffects.ShowExplosion(ZXExplosionType.MachineGun, next.Position, new SizeF(1f, 1f), 0f);
            Hit(f.Actor, next, f.Damage);
            Count("Executioner");
            return true;
        }

        /// <summary>Ranger rank 4, Double shot: every shot hits a second time; on the same zombie if it still lives, else on
        /// the nearest zombie within 2 cells of it.</summary>
        private static void DoubleShot(FollowUp f)
        {
            ZXEntity target = (f.Target.get_CLife()?.IsAlive ?? false) && !f.Target.Disposed ? f.Target
                : Nearest(ZombiesAround(f.Target.Position, 2f), f.Target.Position, f.Target);
            if (target == null) return;
            Hit(f.Actor, target, f.Damage);
            Count("DoubleShot");
        }

        /// <summary>Mutant rank 3, Cleave: each hit also hits up to 3 other zombies within 1.5 cells of the target, for 60%.</summary>
        private static void Cleave(FollowUp f)
        {
            PointF c = f.Target.Position;
            List<ZXEntity> near = ZombiesAround(c, 1.5f).Where(z => z != f.Target)
                .OrderBy(z => Dist2(z.Position, c)).ThenBy(z => z.ID).Take(3).ToList();
            if (near.Count == 0) return;
            int damage = Math.Max(1, f.Damage * 60 / 100);
            foreach (ZXEntity z in near) Hit(f.Actor, z, damage);
            Count("Cleave");
        }

        /// <summary>Lucifer rank 3, Burning ground: where its flame hits, the ground burns (at most one new patch per Lucifer a
        /// second): 25 fire damage every half second within 1.5 cells, for 5 s. Rank 5, Napalm: 45 damage within 2 cells for
        /// 10 s, and every zombie its flame or its fire hits starts burning.</summary>
        private static void Fire(FollowUp f, long tick, bool napalm)
        {
            if (napalm) Ignite(f.Target);
            if (PatchReadyAt.TryGetValue(f.Actor.ID, out long ready) && tick < ready) return;
            PatchReadyAt[f.Actor.ID] = tick + 30;
            if (Patches.Count >= MaxPatches) Patches.RemoveAt(0); // the oldest goes out
            Patches.Add(new FirePatch
            {
                Owner = f.Actor, OwnerId = f.Actor.ID, At = f.Target.Position, Napalm = napalm,
                Radius = napalm ? 2f : 1.5f, Damage = napalm ? 45 : 25, Until = tick + (napalm ? 300 : 150),
            });
            Count(napalm ? "Napalm" : "BurningGround");
        }

        private static void PulsePatches(long tick)
        {
            for (int i = 0; i < Patches.Count; i++)
            {
                FirePatch p = Patches[i];
                if (tick >= p.Until || p.Owner.Disposed || p.Owner.ID != p.OwnerId) { Patches.RemoveAt(i); i--; continue; }
                VisualEffects.ShowExplosion(ZXExplosionType.FireMedium, p.At, new SizeF(p.Radius * 1.4f, p.Radius * 1.4f), 0f);
                foreach (ZXEntity z in ZombiesAround(p.At, p.Radius))
                {
                    Hit(p.Owner, z, p.Damage);
                    if (p.Napalm) Ignite(z);
                }
            }
        }

        /// <summary>Sets a living zombie on fire (the game's own burning), if it can burn.</summary>
        private static void Ignite(ZXEntity z)
        {
            if (z == null || z.Disposed || !(z.get_CLife()?.IsAlive ?? false)) return;
            CInflamable burn = z.get_CInflamable();
            if (burn == null || (z.get_Params()?.FireDamageFactor ?? 0f) <= 0f) return;
            burn.StartBurning();
        }

        // ---------------- the rank-5 abilities (return: cooldown in ticks, 0 = not used now) ----------------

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
            ZXEntity target = Nearest(ZombiesAround(soldier.Position, 6f), soldier.Position, null);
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

        /// <summary>The living zombie nearest to <paramref name="from"/> (ties: lowest ID), other than <paramref name="except"/>.</summary>
        private static ZXEntity Nearest(List<ZXEntity> zombies, PointF from, ZXEntity except)
        {
            ZXEntity best = null; float bestD = float.MaxValue;
            foreach (ZXEntity z in zombies) // already in ID order: the first of equal distances wins
            {
                if (z == except) continue;
                float d = Dist2(z.Position, from);
                if (d < bestD) { best = z; bestD = d; }
            }
            return best;
        }

        /// <summary>Living zombies within the radius, in ID order (the same list on every PC).</summary>
        private static List<ZXEntity> ZombiesAround(PointF p, float radius)
        {
            List<DXEntity> found = DXWorldGrid.GetEntitiesInCircle(p, radius, (uint)ZXBodyMask.Zombie);
            var list = new List<ZXEntity>();
            var seen = new HashSet<ulong>();
            foreach (DXEntity e in found)
                if (e is Zombie z && !z.Disposed && (z.get_CLife()?.IsAlive ?? false) && seen.Add(z.ID)) list.Add(z);
            list.Sort((a, b) => a.ID.CompareTo(b.ID));
            return list;
        }

        private static float Dist2(PointF a, PointF b) => (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);
    }
}
