using System;
using System.Collections.Generic;
using System.Text;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Components;
using ZX.Entities;
using ZX.GUI;

namespace TABMultiplayer.Extras.Veterancy
{
    /// <summary>
    /// The unit panel shows the rank and the progress to the next one (display only: it reads the selected unit's
    /// experience on the main thread and writes nothing of the simulation). The game's own veteran field (its icon with
    /// the % to veteran, or "VET") becomes "R2 34%": rank 2, 34% of the way to rank 3. Its tooltip gives the numbers and
    /// the whole ladder: every rank with its threshold and what it adds (stats and ability), the ranks reached marked
    /// (user, 2026-12-06: "zorg ervoor dat deze rangen ook ergens te lezen zijn in de UI").
    /// The big units (Lucifer, Thanatos, Titan, Mutant) have no veteran field in the game: it is added after their
    /// attack speed.
    /// </summary>
    internal static class RankPanel
    {
        private static readonly ZXHelp Help = new ZXHelp("Expert veterancy", "");

        public static void Patch(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(ZXFeaturesManager), nameof(ZXFeaturesManager.AddFeature)),
                prefix: new HarmonyMethod(typeof(RankPanel), nameof(AddFeaturePrefix)),
                postfix: new HarmonyMethod(typeof(RankPanel), nameof(AddFeaturePostfix)));
        }

        private static HumanArmyUnit Selected()
        {
            if (CSelectable.AllSelected.Count > 1) return null; // the game shows no veteran field for a group either
            return CSelectable.get_CurrentEntitySelected() as HumanArmyUnit;
        }

        /// <summary>The game's veteran field: rank and progress instead.</summary>
        private static void AddFeaturePrefix(DXProjectImage pi, ref ZXFeatureControl.TMode mode, ref string text, ref IZXHelp help)
        {
            try
            {
                if (pi == null || !ReferenceEquals(pi, Images.Icons.get__IconFVeteran())) return;
                HumanArmyUnit u = Selected();
                if (u == null || ExpertVeterancy.Threshold(u) <= 0) return;
                Describe(u, out mode, out text);
                help = Help;
            }
            catch (Exception ex) { ExtrasEntry.Error("RankPanel: veteran field failed", ex); }
        }

        /// <summary>A big unit (no veteran field of the game's own): add one after its attack speed.</summary>
        private static void AddFeaturePostfix(ZXFeaturesManager __instance, DXProjectImage pi)
        {
            try
            {
                if (pi == null || !ReferenceEquals(pi, Images.Icons.get__IconFAttackSpeed())) return;
                HumanArmyUnit u = Selected();
                if (u == null || (u.get_Params()?.ExperienceNeededToVeteran ?? 0) > 0 || ExpertVeterancy.Threshold(u) <= 0) return;
                __instance.AddFeature(ZXFeatureControl.TMode.Yellow, Images.Icons.get__IconFVeteran(), "", Help); // the prefix fills it in
            }
            catch (Exception ex) { ExtrasEntry.Error("RankPanel: big unit field failed", ex); }
        }

        /// <summary>
        /// The abilities per unit type and rank (rank 1..5; null = nothing new at that rank), as the player reads them.
        /// Keep in step with RankBonuses.Table and Abilities.cs.
        /// </summary>
        private static readonly Dictionary<string, string[]> AbilityText = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Ranger"] = new[] { "Veteran attack", null, "Ghost: 30% of zombie hits only graze it", "Double shot: every shot hits twice", "Deadeye: 15% of its shots kill a small zombie outright" },
            ["SoldierRegular"] = new[] { "Veteran attack", null, null, "Piercing: bullets go on to 1 zombie behind (60%)", "Grenade launcher: 60 damage around a zombie within 6 cells, every 6 s" },
            ["Sniper"] = new[] { "Veteran attack", null, null, "Piercing: through up to 3 zombies behind (75%)", "Executioner: a kill gives a free shot at once" },
            ["Lucifer"] = new[] { null, null, "Burning ground: its flames leave fire for 5 s", null, "Napalm: bigger fire for 10 s, everything hit burns" },
            ["Thanatos"] = new[] { null, null, "Double salvo", null, "Bombardment: 6 rockets on the densest group, every 10 s" },
            ["Titan"] = new[] { null, null, "Self repair", "Heavy cannons", "Earthshaker: 150 damage to all zombies within 5 cells, every 8 s" },
            ["Mutant"] = new[] { null, "Life steal: a quarter of its damage heals it", "Cleave: also hits up to 3 zombies next to the target (60%)", null, "Berserker: below half life +100% damage, +60% attack speed" },
        };

        /// <summary>The stat bonus as text ("+30% damage, -33% damage taken"); empty when there is none.</summary>
        private static string Stats(RankBonuses.Bonus b)
        {
            var parts = new List<string>();
            if (b.Damage > 0) parts.Add("+" + b.Damage + "% damage");
            if (b.Speed > 0) parts.Add("+" + b.Speed + "% attack speed");
            if (b.Range > 0) parts.Add("+" + b.Range + " range");
            if (b.Toughness > 0) parts.Add("-" + b.Toughness + "% damage taken");
            if (b.Regen > 0) parts.Add("+" + b.Regen + " life/s");
            if (b.Move > 0) parts.Add("+" + b.Move + "% walk speed");
            return string.Join(", ", parts);
        }

        /// <summary>The bonus gained from <paramref name="from"/> to <paramref name="to"/> (only what grew).</summary>
        private static RankBonuses.Bonus Gain(RankBonuses.Bonus from, RankBonuses.Bonus to) => new RankBonuses.Bonus
        {
            Damage = Math.Max(0, to.Damage - from.Damage), Speed = Math.Max(0, to.Speed - from.Speed), Range = Math.Max(0, to.Range - from.Range),
            Toughness = Math.Max(0, to.Toughness - from.Toughness), Regen = Math.Max(0, to.Regen - from.Regen), Move = Math.Max(0, to.Move - from.Move),
        };

        /// <summary>What a rank adds to this unit type: its stat gain and its new ability.</summary>
        private static string Adds(string type, int rank)
        {
            var parts = new List<string>();
            if (RankBonuses.TryRanks(type, out RankBonuses.Bonus[] ranks) && rank < ranks.Length)
            {
                string st = Stats(Gain(ranks[rank - 1], ranks[rank]));
                if (st.Length > 0) parts.Add(st);
            }
            if (AbilityText.TryGetValue(type, out string[] ab) && rank - 1 < ab.Length && ab[rank - 1] != null) parts.Add(ab[rank - 1]);
            return parts.Count == 0 ? "-" : string.Join("; ", parts);
        }

        private static void Describe(HumanArmyUnit u, out ZXFeatureControl.TMode mode, out string text)
        {
            int xp = u.Experience, rank = ExpertVeterancy.Rank(u), max = ExpertVeterancy.RankFactor.Length;
            string type = u.GetType().Name;
            string name = u.get_Params()?.Name ?? type;
            var sb = new StringBuilder();
            string title;
            if (rank >= max)
            {
                mode = ZXFeatureControl.TMode.Green;
                text = "ELITE";
                title = "Rank 5 of 5: elite";
                sb.Append(name).Append(" has reached the highest rank (").Append(xp).Append(" experience).");
            }
            else
            {
                int from = rank == 0 ? 0 : ExpertVeterancy.Needed(u, rank), to = ExpertVeterancy.Needed(u, rank + 1);
                int pct = to > from ? Math.Max(0, Math.Min(99, (xp - from) * 100 / (to - from))) : 0;
                mode = rank == 0 ? ZXFeatureControl.TMode.Yellow : ZXFeatureControl.TMode.Green;
                text = "R" + rank + " " + pct + "%";
                title = rank == 0 ? "No rank yet (Expert veterancy)" : "Rank " + rank + " of 5";
                sb.Append(name).Append(": ").Append(xp).Append(" / ").Append(to).Append(" experience to rank ").Append(rank + 1)
                  .Append(". Every killed zombie gives its strength as experience.");
            }

            // Every rank with its threshold and what it gives; the ranks reached are marked.
            for (int r = 1; r <= max; r++)
            {
                sb.Append('\n').Append(r <= rank ? "[x] " : "[ ] ").Append("Rank ").Append(r).Append(" (").Append(ExpertVeterancy.Needed(u, r)).Append(" xp): ").Append(Adds(type, r));
            }
            if (rank > 0 && RankBonuses.TryRanks(type, out RankBonuses.Bonus[] all))
            {
                string now = Stats(all[Math.Min(rank, all.Length - 1)]);
                if (now.Length > 0) sb.Append('\n').Append("Now: ").Append(now);
            }
            string description = sb.ToString();
            // The open tooltip holds this same ZXHelp object, and OToolTip only redraws when IsEqualTo fails: comparing
            // the object with itself never does, so a new rank or another selected unit would keep the old text.
            if (description != Help.Description || title != Help.Title) Help.Modified = true;
            Help.Title = title;
            Help.Description = description;
        }
    }
}
