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
                    // Each instance gets its own copy (alphabeta12, alphabeta12_i2, ...): the game saves on exit.
                    File.Copy(Path.Combine(pinned, name + ext), Path.Combine(SavesFolder, name + Instance.SaveSuffix + ext), overwrite: true);
                }
                Log.Info("Restored savegame '" + name + Instance.SaveSuffix + "' from " + pinned);
            }
            catch (Exception ex)
            {
                Log.Error("RestoreSaveOnStart failed", ex);
            }
        }
    }
}
