using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TABMultiplayer.Setup
{
    // The install steps, without UI (the same as install.ps1):
    //   1. the mod loader: TABModLoader 1.1.9 from Codeberg (SHA256 checked) replaces TheyAreBillions.exe; the original
    //      is kept as TheyAreBillions.original.exe;
    //   2. the mod: when the player subscribed to our Workshop item, the loader installs that copy itself at game start
    //      (Mods\<item id>, updated by Steam); otherwise the latest GitHub release goes into Mods\TABMultiplayer
    //      (it updates itself at every game start).
    internal sealed class Installer
    {
        internal const string LoaderUrl = "https://codeberg.org/JKstring/TABModLoader/releases/download/v1.1.9/ModLoaderUpdate.zip";
        internal const string LoaderZipSha256 = "3B4A08605163AE4E5FEBB4726F98761A09CD05EB3148CF5ABFD56F7F2405C12B";
        internal const string LoaderExeName = "TheyAreBillions_ModLoaderUpdate.exe";
        internal const string GameVersion = "1.0.14.29";
        internal const string ReleaseApi = "https://api.github.com/repos/patatties/TABMultiplayer/releases/latest";
        internal const string WorkshopItem = "3850681319"; // tools\workshop-item.txt
        internal const string SteamAppId = "644930";

        private readonly Action<string> _log;
        internal string GameDir { get; }

        internal Installer(string gameDir, Action<string> log) { GameDir = gameDir; _log = log ?? (_ => { }); }

        private string GameExe => Path.Combine(GameDir, "TheyAreBillions.exe");
        private string OriginalExe => Path.Combine(GameDir, "TheyAreBillions.original.exe");
        private string ModsDir => Path.Combine(GameDir, "Mods");
        private string ModDir => Path.Combine(ModsDir, "TABMultiplayer");

        // ---------------------------------------------------------------- finding things

        // The game in any Steam library folder (registry, then libraryfolders.vdf), or null.
        internal static string FindGameDir()
        {
            foreach (string lib in SteamLibraries())
            {
                string dir = Path.Combine(lib, "steamapps", "common", "They Are Billions");
                if (File.Exists(Path.Combine(dir, "TheyAreBillions.exe"))) return dir;
            }
            return null;
        }

        private static string[] SteamLibraries()
        {
            var roots = new System.Collections.Generic.List<string>();
            foreach (var (hive, key) in new[] {
                (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam"), // InstallPath: properly cased (HKCU SteamPath is lower case)
                (Registry.LocalMachine, @"SOFTWARE\Valve\Steam"),
                (Registry.CurrentUser, @"Software\Valve\Steam") })
            {
                try
                {
                    using (RegistryKey k = hive.OpenSubKey(key))
                        foreach (string name in new[] { "SteamPath", "InstallPath" })
                            if (k?.GetValue(name) is string v && v.Length > 0) roots.Add(v.Replace('/', '\\'));
                }
                catch { }
            }
            var libs = new System.Collections.Generic.List<string>();
            foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                libs.Add(root);
                string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                try
                {
                    if (File.Exists(vdf))
                        foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                            libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
                }
                catch { }
            }
            return libs.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        // Steam downloads a subscribed item into <library>\steamapps\workshop\content\<app>\<item>, in the library of the game.
        internal bool WorkshopSubscribed()
        {
            try
            {
                DirectoryInfo steamapps = Directory.GetParent(GameDir)?.Parent; // ...\steamapps\common\They Are Billions
                if (steamapps == null) return false;
                return File.Exists(Path.Combine(steamapps.FullName, "workshop", "content", SteamAppId, WorkshopItem, "ModPackage.zip"));
            }
            catch { return false; }
        }

        internal static bool GameRunning() => Process.GetProcessesByName("TheyAreBillions").Length > 0;

        // Whether this process may write in the game folder (Program Files needs admin rights).
        internal bool CanWrite()
        {
            try
            {
                string probe = Path.Combine(GameDir, ".tabmp-setup-probe");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch (UnauthorizedAccessException) { return false; }
            catch (IOException) { return false; }
        }

        internal string InstalledGameVersion()
        {
            // The game's own program: the exe itself, unless a loader stands in its place (then the kept original).
            try { return FileVersionInfo.GetVersionInfo(IsLoader(GameExe) && File.Exists(OriginalExe) ? OriginalExe : GameExe).FileVersion; }
            catch { return "?"; }
        }

        // The loader is in place when the game exe is a loader (a Steam update or "verify files" puts the original back,
        // after which Setup simply installs the loader again).
        internal bool LoaderInstalled()
        {
            try { return File.Exists(GameExe) && IsLoader(GameExe); }
            catch { return false; }
        }

        // TABModLoader's exe carries its name ("...ModLoader...") in plain text; the original game program (same version
        // info, obfuscated) does not. So a loader, also another version of it, is never kept as "the original".
        internal static bool IsLoader(string path)
        {
            byte[] marker = System.Text.Encoding.ASCII.GetBytes("ModLoader");
            byte[] data = File.ReadAllBytes(path);
            for (int i = 0; i + marker.Length <= data.Length; i++)
            {
                if (data[i] != marker[0]) continue;
                int j = 1;
                while (j < marker.Length && data[i + j] == marker[j]) j++;
                if (j == marker.Length) return true;
            }
            return false;
        }

        internal bool ModInstalled() => File.Exists(Path.Combine(ModDir, "TABMultiplayer.dll"));

        // ---------------------------------------------------------------- install

        // askVersion: called when the game version differs from the one the loader is made for; false cancels.
        internal void Install(Func<string, bool> askVersion)
        {
            if (GameRunning()) throw new SetupException("They Are Billions is running. Close the game and try again.");
            string temp = Path.Combine(Path.GetTempPath(), "TABMultiplayer-setup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                InstallLoader(temp, askVersion);
                Directory.CreateDirectory(ModsDir);
                InstallMod(temp);
            }
            finally
            {
                try { Directory.Delete(temp, true); } catch { }
            }
        }

        private void InstallLoader(string temp, Func<string, bool> askVersion)
        {
            _log("Step 1 of 2: the mod loader (TABModLoader 1.1.9)");
            string zip = Path.Combine(temp, "ModLoaderUpdate.zip");
            Download(LoaderUrl, zip);
            if (Sha256(zip) != LoaderZipSha256)
                throw new SetupException("The downloaded mod loader is not the expected file (its checksum differs). Nothing was changed.");
            string unpacked = Path.Combine(temp, "loader");
            ZipFile.ExtractToDirectory(zip, unpacked);
            string loaderExe = Directory.GetFiles(unpacked, LoaderExeName, SearchOption.AllDirectories).FirstOrDefault();
            if (loaderExe == null) throw new SetupException("The mod loader download does not contain " + LoaderExeName + ".");

            if (File.Exists(GameExe) && Sha256(GameExe) == Sha256(loaderExe))
            {
                _log("  The mod loader is already installed.");
                return;
            }
            string version = InstalledGameVersion();
            if (version != GameVersion && askVersion != null && !askVersion(version))
                throw new SetupException("Cancelled. Nothing was changed.");
            // Keep the original: after a Steam update the exe is the (new) original again, so the backup is refreshed then.
            // Another loader version in its place is replaced, never kept as the original.
            if (!IsLoader(GameExe))
            {
                if (!File.Exists(OriginalExe) || Sha256(GameExe) != Sha256(OriginalExe))
                {
                    File.Copy(GameExe, OriginalExe, true);
                    _log("  Kept the original game program as TheyAreBillions.original.exe.");
                }
            }
            else if (!File.Exists(OriginalExe))
                _log("  Another mod loader version was in place and no original was kept; Steam's \"Verify integrity of game files\" restores the game if ever needed.");
            File.Copy(loaderExe, GameExe, true);
            _log("  Mod loader installed.");
        }

        private void InstallMod(string temp)
        {
            _log("Step 2 of 2: TAB Multiplayer");
            if (WorkshopSubscribed())
            {
                _log("  You subscribed on the Steam Workshop: the mod loader installs that copy when the game starts,");
                _log("  and Steam keeps it up to date.");
                if (ModInstalled()) _log("  (There is also a copy in Mods\\TABMultiplayer; it keeps itself up to date and is the one that runs.)");
                return;
            }
            string json = GetText(ReleaseApi);
            string tag = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"").Groups[1].Value;
            string build = Regex.Match(json, "build ([0-9A-F]{12})").Groups[1].Value;
            Match url = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+/TABMultiplayer\\.zip)\"");
            if (!url.Success) throw new SetupException("The latest release on GitHub has no TABMultiplayer.zip. Try again later.");
            string zip = Path.Combine(temp, "TABMultiplayer.zip");
            Download(url.Groups[1].Value, zip);
            string unpacked = Path.Combine(temp, "mod");
            ZipFile.ExtractToDirectory(zip, unpacked);
            string dll = Directory.GetFiles(unpacked, "TABMultiplayer.dll", SearchOption.AllDirectories).FirstOrDefault();
            if (dll == null) throw new SetupException("TABMultiplayer.zip does not contain TABMultiplayer.dll.");
            // The release text names the DLL's hash (the same check as the mod's own updater).
            if (build.Length > 0 && !Sha256(dll).StartsWith(build, StringComparison.Ordinal))
                throw new SetupException("The downloaded mod does not match its release (checksum differs). Nothing was changed.");
            // Only the DLL and ModInfos.json, like the updater: the player's ini, logs and recordings stay.
            Directory.CreateDirectory(ModDir);
            foreach (string name in new[] { "TABMultiplayer.dll", "ModInfos.json" })
            {
                string src = Path.Combine(Path.GetDirectoryName(dll), name);
                if (File.Exists(src)) File.Copy(src, Path.Combine(ModDir, name), true);
            }
            _log("  TAB Multiplayer installed (" + tag + (build.Length > 0 ? ", build " + build : "") + ").");
        }

        // ---------------------------------------------------------------- uninstall

        internal void Uninstall()
        {
            if (GameRunning()) throw new SetupException("They Are Billions is running. Close the game and try again.");
            if (File.Exists(OriginalExe))
            {
                File.Copy(OriginalExe, GameExe, true);
                File.Delete(OriginalExe);
                _log("The original game program is back.");
            }
            else
            {
                _log("No TheyAreBillions.original.exe found. To restore the game: Steam > right-click They Are Billions >");
                _log("Properties > Installed Files > Verify integrity of game files.");
            }
            foreach (string dir in new[] { ModDir, Path.Combine(ModsDir, WorkshopItem) })
                if (Directory.Exists(dir)) { Directory.Delete(dir, true); _log("Removed Mods\\" + Path.GetFileName(dir) + "."); }
            if (WorkshopSubscribed()) _log("Also unsubscribe on the Workshop page, or Steam downloads the mod again.");
            _log("Done. They Are Billions starts normally again.");
        }

        // ---------------------------------------------------------------- helpers

        private void Download(string url, string to)
        {
            _log("  Downloading " + new Uri(url).Host + " ...");
            try { using (var wc = NewClient()) wc.DownloadFile(url, to); }
            catch (WebException e) { throw new SetupException("Could not download " + url + " (" + e.Message + "). Check your internet connection and try again."); }
        }

        private static string GetText(string url)
        {
            try
            {
                using (var wc = NewClient())
                {
                    wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                    return wc.DownloadString(url);
                }
            }
            catch (WebException e) { throw new SetupException("Could not read the latest release from GitHub (" + e.Message + ")."); }
        }

        private static WebClient NewClient()
        {
            var wc = new WebClient();
            wc.Headers[HttpRequestHeader.UserAgent] = "TABMultiplayer-setup";
            return wc;
        }

        internal static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var f = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "");
        }
    }

    // A failure with a message for the player.
    internal sealed class SetupException : Exception
    {
        internal SetupException(string message) : base(message) { }
    }
}
