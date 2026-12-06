using System;
using System.Collections.Generic;
using HarmonyLib;
using ZX;
using ZX.Commands;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.Extras.Veterancy
{
    /// <summary>
    /// What each rank gives (user, 2026-12-03: "a high threshold but big upgrades"): stat bonuses applied per unit at the
    /// moment of use (the game's params are shared per unit type), plus the hooks that start the rank abilities (the
    /// abilities themselves are in Abilities.cs).
    ///
    /// Determinism: the hooks run on the logic tick, often on several entity threads at once (a zombie's claw on a
    /// Ranger runs on the zombie's thread while the Ranger itself runs on another). So no hook reads another entity's
    /// changing state: ranks come from Abilities' rank snapshot (written only at a tick end, read-only during the tick),
    /// a hook writes only its own unit's state, and anything that touches other entities (a second shot, piercing,
    /// cleave, fire) is queued and done at the tick end, in a sorted order (Abilities.Queue). Integer math where the game
    /// uses integers.
    /// </summary>
    internal static class RankBonuses
    {
        internal struct Bonus
        {
            public int Damage;      // % more damage per hit
            public int Speed;       // % faster attacks (shorter recovery after a shot)
            public int Range;       // cells more attack range (the game's own per-unit RangeBonus; at most +3)
            public int Toughness;   // % less damage taken
            public int Regen;       // life back per second, also in combat
            public int Move;        // % faster walking
        }

        private static Bonus B(int damage = 0, int speed = 0, int range = 0, int toughness = 0, int regen = 0, int move = 0) =>
            new Bonus { Damage = damage, Speed = speed, Range = range, Toughness = toughness, Regen = regen, Move = move };

        /// <summary>
        /// Per unit type the total stat bonus at rank 0..5. Rank 1 of the small units is the game's own veteran attack (nothing
        /// extra); the big units have no veteran attack, so their rank 1 gives a little. The abilities named in the comments
        /// come on top (Abilities.cs).
        /// </summary>
        private static readonly Dictionary<string, Bonus[]> Table = new Dictionary<string, Bonus[]>(StringComparer.Ordinal)
        {
            ["Ranger"] = new[] { B(), B(),
                B(damage: 30, move: 20),
                B(damage: 30, move: 20),                                   // + Ghost: 30% of zombie hits only graze (1 damage)
                B(damage: 30, move: 20),                                   // + Double shot: every shot hits twice
                B(damage: 30, move: 20, range: 2, speed: 25) },            // + Deadeye: 15% of shots kill a small zombie outright
            ["SoldierRegular"] = new[] { B(), B(),
                B(speed: 35),
                B(speed: 35, toughness: 33, regen: 4),
                B(speed: 35, toughness: 33, regen: 4),                     // + Piercing: bullets go through to 1 zombie behind
                B(speed: 35, toughness: 33, regen: 4, damage: 25) },       // + Grenade launcher
            ["Sniper"] = new[] { B(), B(),
                B(damage: 50),
                B(damage: 50, range: 3),
                B(damage: 80, range: 3),                                   // + Piercing: through up to 3 zombies behind
                B(damage: 80, range: 3, speed: 30) },                      // + Executioner: a kill gives a free shot at once
            ["Lucifer"] = new[] { B(), B(damage: 15, toughness: 10),
                B(damage: 40, toughness: 10),
                B(damage: 40, toughness: 10),                              // + Burning ground
                B(damage: 40, toughness: 30),
                B(damage: 60, toughness: 50, range: 2) },                  // + Napalm: bigger, longer fire; everything hit burns
            ["Thanatos"] = new[] { B(), B(damage: 15, toughness: 10),
                B(damage: 30, toughness: 10),
                B(damage: 30, toughness: 10, speed: 100),                  // double salvo
                B(damage: 30, toughness: 10, speed: 100, range: 3),
                B(damage: 30, toughness: 10, speed: 100, range: 3) },      // + Bombardment
            ["Titan"] = new[] { B(), B(damage: 15, toughness: 10),
                B(damage: 15, toughness: 33),
                B(damage: 15, toughness: 33, regen: 25),                   // self repair
                B(damage: 50, toughness: 33, regen: 25),                   // heavy cannons
                B(damage: 50, toughness: 33, regen: 25, speed: 25) },      // + Earthshaker
            ["Mutant"] = new[] { B(), B(damage: 15, toughness: 10),
                B(damage: 15, toughness: 10),                              // + Life steal (a quarter of its damage)
                B(damage: 15, toughness: 10),                              // + Cleave: up to 3 zombies next to the target
                B(damage: 15, toughness: 50),                              // +100% life
                B(damage: 15, toughness: 50, move: 15) },                  // + Berserker: below half life +100% damage, +60% attack speed, +30% walk
        };

        /// <summary>The stat bonus per rank (0..5) of a unit type, for the unit panel (read only).</summary>
        internal static bool TryRanks(string type, out Bonus[] ranks) => Table.TryGetValue(type, out ranks);

        /// <summary>A ranked unit's stat bonus (from the rank snapshot, safe on any entity thread).</summary>
        internal static Bonus Of(ZXEntity e)
        {
            if (!(e is HumanArmyUnit h) || !Table.TryGetValue(h.GetType().Name, out Bonus[] ranks)) return default;
            int rank = Abilities.RankNow(h.ID);
            if (rank <= 0) return default;
            Bonus b = ranks[Math.Min(rank, ranks.Length - 1)];
            if (h is Mutant && Abilities.IsBerserk(h.ID)) { b.Damage += 100; b.Speed += 60; b.Move += 30; }
            return b;
        }

        public static void Patch(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(ZXCommand), nameof(ZXCommand.PerformAttackEffectOnTarget)),
                prefix: new HarmonyMethod(typeof(RankBonuses), nameof(DamagePrefix)));
            harmony.Patch(AccessTools.Method(typeof(ZXCommand), nameof(ZXCommand.PerformEffect), new[] { typeof(ZXEntity), typeof(ZXCommandTarget) }),
                postfix: new HarmonyMethod(typeof(RankBonuses), nameof(AttackSpeedPostfix)));
            harmony.Patch(AccessTools.Method(typeof(CLife), "ComputeAppliedDamage"),
                postfix: new HarmonyMethod(typeof(RankBonuses), nameof(ToughnessPostfix)));
            harmony.Patch(AccessTools.Method(typeof(CLife), nameof(CLife.Entity_EventOnUpdate)),
                postfix: new HarmonyMethod(typeof(RankBonuses), nameof(LifeUpdatePostfix)));
            harmony.Patch(AccessTools.Method(typeof(CMovable), nameof(CMovable.GetCurrentSpeed)),
                postfix: new HarmonyMethod(typeof(RankBonuses), nameof(MovePostfix)));
        }

        /// <summary>A number from 0 to 99 from fixed inputs (no random generator: the same on every PC).</summary>
        internal static int Roll(ulong a, ulong b, ulong c)
        {
            ulong h = (a * 2654435761UL) ^ (b * 40503UL) ^ (c * 97UL);
            h ^= h >> 29; h *= 0xBF58476D1CE4E5B9UL; h ^= h >> 32;
            return (int)(h % 100);
        }

        /// <summary>Every hit: rank damage, Deadeye, life steal, Ghost (a Ranger dodging a zombie), and queued follow-ups.</summary>
        private static void DamagePrefix(ZXEntity actor, ZXEntity zxEntity, ref int damage)
        {
            if (damage <= 0 || actor == null || zxEntity == null) return;

            // Ranger rank 3+, Ghost: 30% of zombie hits only graze it (1 damage). Decided from the zombie, the Ranger and the
            // game time (the same tick on every PC), never from life values that other threads change.
            if (zxEntity is Ranger && actor is Zombie && Abilities.RankNow(zxEntity.ID) >= 3)
            {
                if (Roll(actor.ID, zxEntity.ID, (ulong)(DXVision.DXGame.Current?.GameTimeInt ?? 0)) < 30) damage = 1;
                return;
            }

            if (!(actor is HumanArmyUnit unit) || Abilities.Dealing) return; // an ability's damage is fixed
            int extra = Of(actor).Damage;
            if (extra > 0) damage = damage * (100 + extra) / 100;
            int rank = Abilities.RankNow(unit.ID);
            if (rank <= 0 || !(zxEntity is Zombie)) return;

            // Ranger rank 5, Deadeye: 15% of its shots kill a small zombie (Power 5 or less) outright. A hash of the shooter,
            // the target and the shooter's own experience (its own state, on its own thread).
            if (unit is Ranger && rank >= 5 && (zxEntity.get_Params()?.Power ?? 99) <= 5
                && Roll(actor.ID, zxEntity.ID, (ulong)unit.Experience) < 15)
                damage = Math.Max(damage, 100000); // through any armour

            // Mutant rank 2+, life steal: a quarter of the damage dealt comes back as its own life (its own state).
            if (unit is Mutant && rank >= 2) unit.get_CLife()?.AddLife(Math.Max(1, damage / 4));

            // Follow-ups that touch other zombies: done at the end of the tick, sorted (Abilities.Flush).
            if (unit is Sniper)
            {
                if (rank >= 4) Abilities.Queue(Abilities.Kind.SniperPierce, unit, zxEntity, damage);
                if (rank >= 5) Abilities.Queue(Abilities.Kind.Executioner, unit, zxEntity, damage);
            }
            else if (unit is SoldierRegular) { if (rank >= 4) Abilities.Queue(Abilities.Kind.SoldierPierce, unit, zxEntity, damage); }
            else if (unit is Ranger) { if (rank >= 4) Abilities.Queue(Abilities.Kind.DoubleShot, unit, zxEntity, damage); }
            else if (unit is Mutant) { if (rank >= 3) Abilities.Queue(Abilities.Kind.Cleave, unit, zxEntity, damage); }
            else if (unit is Lucifer) { if (rank >= 3) Abilities.Queue(rank >= 5 ? Abilities.Kind.Napalm : Abilities.Kind.BurningGround, unit, zxEntity, damage); }
        }

        /// <summary>After a ranked unit's attack, its recovery wait is shorter.</summary>
        private static void AttackSpeedPostfix(ZXCommand __instance, ZXEntity actor)
        {
            if (!(actor is HumanArmyUnit) || (__instance.get_Params()?.Damage ?? 0) <= 0) return;
            int speed = Of(actor).Speed;
            if (speed <= 0) return;
            var data = actor.get_CBehaviour()?.Behaviour?.Data;
            if (data != null && data.WaitDuration > 0) data.WaitDuration = data.WaitDuration * 100 / (100 + speed);
        }

        /// <summary>A ranked unit takes less damage (also fire and venom).</summary>
        private static void ToughnessPostfix(CLife __instance, ref int __result)
        {
            if (__result <= 1 || !(__instance.Entity is HumanArmyUnit u)) return;
            int t = Of(u).Toughness;
            if (t > 0) __result = Math.Max(1, __result * (100 - t) / 100);
        }

        /// <summary>Once a second per unit: recovery and the range bonus (the game's own per-unit field; a bunker resets it).</summary>
        private static void LifeUpdatePostfix(CLife __instance)
        {
            if (!(__instance.Entity is HumanArmyUnit u) || !__instance.IsIAFrameModule(60)) return;
            Bonus b = Of(u);
            if (b.Range > 0 && u.RangeBonus < b.Range) u.RangeBonus = b.Range;
            if (b.Regen > 0 && __instance.IsAlive && __instance.Life < (u.get_Params()?.Life ?? 0)) __instance.AddLife(b.Regen);
        }

        private static void MovePostfix(CMovable __instance, ref float __result)
        {
            if (!(__instance.Entity is HumanArmyUnit u)) return;
            int m = Of(u).Move;
            if (m > 0) __result *= (100 + m) / 100f;
        }
    }
}
