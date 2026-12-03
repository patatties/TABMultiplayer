using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using HarmonyLib;
using ZX;
using ZX.Entities;
using ZX.Systems;

namespace TABMultiplayer.Extras.Veterancy
{
    /// <summary>
    /// Expert Veterancy (user, 2026-12-03): army units climb 5 ranks with kills, each rank much harder to reach than the
    /// one before and with a big reward. The rank comes from the experience the game already keeps and saves
    /// (Human.Experience: the Power of every zombie the unit killed), so there is no new saved state, and every PC
    /// computes the same rank on the same tick. Rank 1 is the game's own veteran.
    /// </summary>
    internal static class ExpertVeterancy
    {
        /// <summary>Experience for rank 1..5 as a multiple of the unit's own veteran threshold (user: hard to obtain).</summary>
        internal static readonly int[] RankFactor = { 1, 4, 10, 25, 60 };

        /// <summary>
        /// Veteran threshold for unit types whose game data has none (they never become veteran in the game itself).
        /// Provisional, to be set from the game's real values (Power, cost).
        /// </summary>
        private static readonly Dictionary<string, int> FallbackThreshold = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Lucifer"] = 300, ["Thanatos"] = 300, ["Titan"] = 600, ["Mutant"] = 400,
        };

        public static void Patch(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(Human), nameof(Human.AddExperience)),
                prefix: new HarmonyMethod(typeof(ExpertVeterancy), nameof(AddExperiencePrefix)),
                postfix: new HarmonyMethod(typeof(ExpertVeterancy), nameof(AddExperiencePostfix)));
            RankBonuses.Patch(harmony);
        }

        /// <summary>A new game with the rule on (statics of this rule start fresh).</summary>
        public static void Reset()
        {
            if (_dumped) return;
            _dumped = true;
            // Once per process: the real values of the army units, to tune the ranks against (log only).
            try
            {
                foreach (var pair in ZXGame.get_Current().DicDefaultParamsPerTemplate)
                {
                    ZXEntityDefaultParams p = pair.Value;
                    if (p == null || p.ExperienceNeededToVeteran <= 0 && !FallbackThreshold.ContainsKey(pair.Key)) continue;
                    string Attack(ZX.Commands.ZXCommand c)
                    {
                        var a = c?.get_Params();
                        return a == null ? "-" : "damage " + a.Damage + ", range " + a.ActionRange + ", time " + a.TimePreAction + "+" + a.TimeAction + "+" + a.TimePostAction + " ms";
                    }
                    ExtrasEntry.Info("ExpertVeterancy: " + pair.Key + ": life " + p.Life + ", armor " + p.Armor + ", walk " + p.WalkSpeed + ", power " + p.Power
                        + ", veteran at " + p.ExperienceNeededToVeteran + " xp; attack " + Attack(p.AttackCommandBasic) + "; veteran attack " + Attack(p.AttackCommandVeteran));
                }
                ExtrasEntry.Info("ExpertVeterancy: experience per kill (Power): " + string.Join(", ", ZXGame.get_Current().DicDefaultParamsPerTemplate
                    .Where(kv => kv.Value != null && kv.Value.Power > 0 && (kv.Key.StartsWith("Zombie") || kv.Key.StartsWith("Harpy") || kv.Key.StartsWith("Venom") || kv.Key.StartsWith("Giant") || kv.Key.StartsWith("Mutant") || kv.Key.StartsWith("Executor") || kv.Key.StartsWith("Chubby")))
                    .OrderBy(kv => kv.Value.Power).Select(kv => kv.Key + " " + kv.Value.Power)));
            }
            catch (Exception ex) { ExtrasEntry.Error("ExpertVeterancy: unit dump failed", ex); }
        }

        private static bool _dumped;

        public static int RankOf(object entity) => entity is Human h ? Rank(h) : 0;

        /// <summary>The unit's veteran threshold (the game's own, or the fallback for types that have none).</summary>
        internal static int Threshold(Human h)
        {
            int own = h.get_Params()?.ExperienceNeededToVeteran ?? 0;
            if (own > 0) return own;
            return FallbackThreshold.TryGetValue(h.GetType().Name, out int t) ? t : 0;
        }

        internal static int Rank(Human h)
        {
            int v = Threshold(h);
            if (v <= 0) return 0;
            int xp = h.Experience, rank = 0;
            while (rank < RankFactor.Length && xp >= RankFactor[rank] * v) rank++;
            return rank;
        }

        private static void AddExperiencePrefix(Human __instance, out int __state) => __state = Rank(__instance);

        /// <summary>Logic tick: a rank above the game's own veteran was reached (message and sound, as the game does for rank 1).</summary>
        private static void AddExperiencePostfix(Human __instance, int __state)
        {
            try
            {
                int now = Rank(__instance);
                if (now <= __state || now < 2) return;
                string name = __instance.get_Params()?.Name ?? __instance.GetType().Name;
                ZXSystem_GameLevel.get_Current()?.ShowEventMessage(__instance.Cell, name + " reached rank " + now + (now == 5 ? " (elite)!" : "!"),
                    Color.Gold, __instance.GetPortraitImage());
                SysSoundSystem.Current.PlaySoundFile(ZXSoundCategory.Interface, Sounds.Interface.get_VeteranLevelUp(), false);
            }
            catch (Exception ex) { ExtrasEntry.Error("ExpertVeterancy: rank up failed", ex); }
        }
    }
}
