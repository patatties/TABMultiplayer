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
    /// What each rank gives (user, 2026-12-03: "a high threshold but big upgrades"). Phase 1: stat bonuses, applied per
    /// unit at the moment of use (the game's params are shared per unit type). The unique rank-5 abilities (grenades,
    /// shockwave, ...) come in phase 2; until then the bonuses marked "stand-in" take their place.
    ///
    /// Determinism: everything is derived from the unit's saved experience; the hooks run on the logic tick, possibly on
    /// several entity threads at once, so they only read shared tables and write the unit's own state. Integer math
    /// where the game uses integers.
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

        /// <summary>Per unit type the total bonus at rank 0..5 (rank 1 = the game's own veteran attack, nothing extra).</summary>
        private static readonly Dictionary<string, Bonus[]> Table = new Dictionary<string, Bonus[]>(StringComparer.Ordinal)
        {
            ["Ranger"] = new[] { B(), B(),
                B(damage: 30, move: 20),
                B(damage: 30, move: 20, toughness: 25),                    // Ghost (stand-in for 25% dodge)
                B(damage: 90, move: 20, toughness: 25),                    // Double shot (stand-in)
                B(damage: 90, move: 20, toughness: 25, range: 2, speed: 25) },// Deadeye (stand-in)
            ["SoldierRegular"] = new[] { B(), B(),
                B(speed: 35),
                B(speed: 35, toughness: 33, regen: 4),                     // +50% life and recovery
                B(speed: 35, toughness: 33, regen: 4, damage: 40),         // Piercing (stand-in)
                B(speed: 35, toughness: 33, regen: 4, damage: 90) },       // Grenade launcher (stand-in)
            ["Sniper"] = new[] { B(), B(),
                B(damage: 50),
                B(damage: 50, range: 3),
                B(damage: 120, range: 3),                                  // Piercing (stand-in)
                B(damage: 120, range: 3, speed: 60) },                     // Executioner (stand-in)
            ["Lucifer"] = new[] { B(), B(),
                B(damage: 40),
                B(damage: 80),                                             // Burning ground (stand-in)
                B(damage: 80, toughness: 30),
                B(damage: 80, toughness: 50, range: 2) },                  // Napalm
            ["Thanatos"] = new[] { B(), B(),
                B(damage: 30),                                             // bigger blast (stand-in)
                B(damage: 30, speed: 100),                                 // double salvo
                B(damage: 30, speed: 100, range: 3),
                B(damage: 100, speed: 100, range: 3) },                    // Bombardment (stand-in)
            ["Titan"] = new[] { B(), B(),
                B(toughness: 33),
                B(toughness: 33, regen: 25),                               // self repair
                B(toughness: 33, regen: 25, damage: 50),                   // piercing cannons (stand-in)
                B(toughness: 33, regen: 25, damage: 50, speed: 50) },      // Earthshaker (stand-in)
            ["Mutant"] = new[] { B(), B(),
                B(regen: 15),                                              // life steal (stand-in)
                B(regen: 15, damage: 50),                                  // cleave (stand-in)
                B(regen: 15, damage: 50, toughness: 50),                   // +100% life
                B(regen: 15, damage: 50, toughness: 50, speed: 60, move: 30) }, // Berserker
        };

        internal static Bonus Of(ZXEntity e)
        {
            if (!(e is HumanArmyUnit h) || !Table.TryGetValue(h.GetType().Name, out Bonus[] ranks)) return default;
            int rank = ExpertVeterancy.Rank(h);
            return rank <= 0 ? default : ranks[Math.Min(rank, ranks.Length - 1)];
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

        /// <summary>Every hit of a ranked unit (direct, area, projectile) does more damage.</summary>
        private static void DamagePrefix(ZXEntity actor, ZXEntity zxEntity, ref int damage)
        {
            if (damage <= 0 || !(actor is HumanArmyUnit unit) || Abilities.Dealing) return; // an ability's damage is fixed
            int extra = Of(actor).Damage;
            if (extra > 0) damage = damage * (100 + extra) / 100;
            int rank = ExpertVeterancy.Rank(unit);
            // Ranger rank 5, Deadeye: 15% of its shots kill a small zombie (Power 5 or less) outright. No random number: a
            // hash of the shooter, the target and the shooter's own experience (never the target's life: other shooters
            // change that on other entity threads at the same time), the same on every PC.
            if (unit is Ranger && rank >= 5 && zxEntity is Zombie && (zxEntity.get_Params()?.Power ?? 99) <= 5)
            {
                ulong h = (actor.ID * 2654435761UL) ^ (zxEntity.ID * 40503UL) ^ ((ulong)unit.Experience * 97UL);
                h ^= h >> 29;
                if (h % 100 < 15) damage = Math.Max(damage, 100000); // through any armour
            }
            // Mutant rank 2+, life steal: a quarter of the damage dealt comes back as its own life.
            if (unit is Mutant && rank >= 2) unit.get_CLife()?.AddLife(Math.Max(1, damage / 4));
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
