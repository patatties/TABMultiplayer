using System;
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
    /// the % to veteran, or "VET") becomes "R2 34%": rank 2, 34% of the way to rank 3; its tooltip gives the numbers.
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

        private static void Describe(HumanArmyUnit u, out ZXFeatureControl.TMode mode, out string text)
        {
            int xp = u.Experience, rank = ExpertVeterancy.Rank(u);
            string name = u.get_Params()?.Name ?? u.GetType().Name;
            if (rank >= ExpertVeterancy.RankFactor.Length)
            {
                mode = ZXFeatureControl.TMode.Green;
                text = "ELITE";
                Help.Title = "Rank 5 of 5: elite";
                Help.Description = name + " has reached the highest rank (" + xp + " experience).";
                return;
            }
            int from = rank == 0 ? 0 : ExpertVeterancy.Needed(u, rank), to = ExpertVeterancy.Needed(u, rank + 1);
            int pct = to > from ? Math.Max(0, Math.Min(99, (xp - from) * 100 / (to - from))) : 0;
            mode = rank == 0 ? ZXFeatureControl.TMode.Yellow : ZXFeatureControl.TMode.Green;
            text = "R" + rank + " " + pct + "%";
            Help.Title = rank == 0 ? "No rank yet (Expert veterancy)" : "Rank " + rank + " of 5";
            Help.Description = name + ": " + xp + " / " + to + " experience to rank " + (rank + 1)
                + ". Every killed zombie gives its strength as experience.";
        }
    }
}
