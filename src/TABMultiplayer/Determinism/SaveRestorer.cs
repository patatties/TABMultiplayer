using System;
using System.IO;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Puts a pinned copy of a savegame back on game start, so every determinism run
    /// starts from exactly the same state. The game overwrites the save when it exits.
    /// </summary>
    internal static class SaveRestorer
    {
        public static string SavesFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "They Are Billions", "Saves");

        /// <summary>
        /// Test windows (TestSaveFolder in the ini, set at game start): saves go to Saves.tests instead of Saves. Steam Cloud
        /// syncs Saves, and test saves there caused cloud conflicts that block the next game start.
        /// </summary>
        public static bool UseTestFolder { get; set; }

        /// <summary>
        /// Added to the game's save folder name: ".tests" for test windows, then ".i2", ".i3", ... for test instances 2+.
        /// Only test/dev windows (TestSaveFolder, set by run-tests, play-two and ui-check) get an instance suffix. A normal
        /// player's game that got instance slot 2 (an old game process still holds slot 1, e.g. after a hanging exit or an
        /// update restart) always uses the plain Saves folder: before 2026-12-05 it used Saves.i2, so the campaign screen
        /// showed no progress and new progress went into Saves.i2 (CampaignGuard recovers those).
        /// </summary>
        public static string FolderSuffix => UseTestFolder ? ".tests" + Instance.FileSuffix : "";

        /// <summary>Save folder of this instance: Saves in normal play, Saves.tests[.iN] in test windows.</summary>
        public static string InstanceSavesFolder => SavesFolder + FolderSuffix;

        public static void RestoreIfConfigured(string modPath, Config config)
        {
            string name = config.RestoreSaveOnStart?.Trim();
            if (string.IsNullOrEmpty(name)) return;
            try
            {
                string pinned = Path.Combine(modPath, "pinned-saves");
                string[] extensions = { ".zxsav", ".zxcheck" };
                foreach (string ext in extensions)
                {
                    if (!File.Exists(Path.Combine(pinned, name + ext)))
                    {
                        Log.Error("RestoreSaveOnStart: " + Path.Combine(pinned, name + ext) + " not found, nothing restored");
                        return;
                    }
                }
                foreach (string ext in extensions)
                {
                    // Each instance gets its own copy in its own folder (Saves, Saves.i2, ...; see SharedGameFiles):
                    // the game saves on exit, and a save's password depends on its file name, so no renaming.
                    Directory.CreateDirectory(InstanceSavesFolder);
                    File.Copy(Path.Combine(pinned, name + ext), Path.Combine(InstanceSavesFolder, name + ext), overwrite: true);
                }
                // Phase C: a settlement game's owners (optional); never keep a stale one from an earlier run.
                string sidecar = Path.Combine(InstanceSavesFolder, name + Settlements.Settlements.SidecarExtension);
                if (File.Exists(Path.Combine(pinned, name + Settlements.Settlements.SidecarExtension)))
                    File.Copy(Path.Combine(pinned, name + Settlements.Settlements.SidecarExtension), sidecar, overwrite: true);
                else if (File.Exists(sidecar))
                    File.Delete(sidecar);
                Log.Info("Restored savegame '" + name + "' into " + InstanceSavesFolder);
            }
            catch (Exception ex)
            {
                Log.Error("RestoreSaveOnStart failed", ex);
            }
        }
    }
}
