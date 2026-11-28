using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace TABMultiplayer
{
    /// <summary>
    /// Settings from Mods\TABMultiplayer\TABMultiplayer.ini (key = value, # comments).
    /// Re-read on every level load, so you can change it between two test runs without restarting.
    /// </summary>
    internal sealed class Config
    {
        public const string FileName = "TABMultiplayer.ini";

        /// <summary>Switch the game into its built-in multiplayer mode (DXGame.IsIADeterministic).</summary>
        public bool DeterministicMode { get; private set; }

        /// <summary>Record a checksum for this many logic ticks after a level loads (30 ticks = 1 s game time). 0 = off.</summary>
        public int RecordTicks { get; private set; } = 1800;

        /// <summary>Write a full per-entity dump every N ticks (for finding what diverged). 0 = never.</summary>
        public int DumpEvery { get; private set; } = 30;

        /// <summary>Pause the game when recording finishes.</summary>
        public bool PauseWhenDone { get; private set; } = true;

        private const string DefaultFile =
@"# TABMultiplayer settings. Re-read every time a level/savegame loads.

# false = normal singleplayer simulation, true = the game's built-in multiplayer/deterministic mode
DeterministicMode = false

# Determinism test: record a state checksum for N logic ticks after load (30 ticks = 1 second). 0 = off
RecordTicks = 1800

# Full per-entity dump every N ticks, used to see what diverged. 0 = never
DumpEvery = 30

# Pause the game when the recording is finished
PauseWhenDone = true
";

        public static Config Load(string modPath)
        {
            var config = new Config();
            string path = Path.Combine(modPath, FileName);
            try
            {
                if (!File.Exists(path))
                {
                    File.WriteAllText(path, DefaultFile);
                }
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
                config.DeterministicMode = GetBool(values, "DeterministicMode", config.DeterministicMode);
                config.RecordTicks = GetInt(values, "RecordTicks", config.RecordTicks);
                config.DumpEvery = GetInt(values, "DumpEvery", config.DumpEvery);
                config.PauseWhenDone = GetBool(values, "PauseWhenDone", config.PauseWhenDone);
            }
            catch (Exception ex)
            {
                Log.Error("Could not read " + path + ", using defaults", ex);
            }
            return config;
        }

        public override string ToString() =>
            $"DeterministicMode={DeterministicMode}, RecordTicks={RecordTicks}, DumpEvery={DumpEvery}, PauseWhenDone={PauseWhenDone}";

        private static bool GetBool(Dictionary<string, string> v, string key, bool fallback) =>
            v.TryGetValue(key, out var s) && bool.TryParse(s, out var b) ? b : fallback;

        private static int GetInt(Dictionary<string, string> v, string key, int fallback) =>
            v.TryGetValue(key, out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : fallback;
    }
}
