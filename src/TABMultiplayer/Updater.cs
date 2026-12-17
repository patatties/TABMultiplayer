using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TABMultiplayer
{
    /// <summary>
    /// Updates the mod at game start, before the main menu, from the latest GitHub release of the public repo
    /// (tools\release.ps1 publishes one: assets TABMultiplayer.zip and checksums.txt, release text "build &lt;id&gt;").
    ///  - Only instance 1, and only with AutoUpdate = true (the default; set false in the ini to switch it off).
    ///  - Only when the release is another build AND newer than the installed DLL, so a developer's own newer build is
    ///    never replaced by an older release.
    ///  - Downloads into a temporary folder under Documents\My Games\They Are Billions\cache\TABMultiplayer and checks the
    ///    zip SHA256 against checksums.txt of the same release; the DLL must match its full SHA256 in checksums.txt and
    ///    its first 12 hex digits must be the build id the release names. Any mismatch or download/API error skips the
    ///    update and starts the installed build.
    ///  - Installs atomically: the new DLL is written and verified next to the old one first, then the loaded DLL is
    ///    renamed to .old and the new one moved into place. If that fails, the old DLL is put back. The ini, logs and
    ///    recordings stay. Then the game restarts through Steam.
    /// TABModLoader's own updater is not used: it checks once a day and empties the whole mod folder.
    /// </summary>
    internal static class Updater
    {
        internal const string Repo = "patatties/they-are-billions-online";
        internal const string LatestRelease = "https://api.github.com/repos/" + Repo + "/releases/latest";
        internal const string AssetName = "TABMultiplayer.zip";
        internal const string ChecksumsName = "checksums.txt";
        internal const int ApiTimeoutMs = 3000;
        internal const int DownloadTimeoutMs = 60000;

        /// <summary>Returns true when an update was installed and the game is restarting (stop loading the mod).</summary>
        public static bool CheckAndUpdate(string modPath, bool enabled)
        {
            return CheckAndUpdate(modPath, enabled, null, Restart, null);
        }

        /// <summary>Testable core: a cache root, restart action and release URL can be supplied.</summary>
        internal static bool CheckAndUpdate(string modPath, bool enabled, string cacheRoot, Action<string> restart, string latestReleaseUrl = null)
        {
            string apiUrl = string.IsNullOrEmpty(latestReleaseUrl) ? LatestRelease : latestReleaseUrl;
            string dllPath = Path.Combine(modPath, "TABMultiplayer.dll");
            try
            {
                foreach (string suffix in new[] { ".old", ".new" })
                {
                    string leftover = dllPath + suffix;
                    if (File.Exists(leftover)) File.Delete(leftover); // left over from the previous update
                }
            }
            catch { }

            if (!enabled) { Log.Info("Updater: off (AutoUpdate = false)"); return false; }
            if (Instance.Id != 1) return false; // extra test windows never update
            string tempDir = null;
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                string json = Get(apiUrl, ApiTimeoutMs);
                Match build = Regex.Match(json, "build ([0-9A-Fa-f]{12})");
                Match published = Regex.Match(json, "\"published_at\"\\s*:\\s*\"([^\"]+)\"");
                Match url = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]*/" + Regex.Escape(AssetName) + ")\"");
                Match checksumsUrl = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]*/" + Regex.Escape(ChecksumsName) + ")\"");
                if (!build.Success || !published.Success || !url.Success)
                {
                    Log.Info("Updater: the latest release has no build id or no " + AssetName + "; skipped");
                    return false;
                }
                if (!checksumsUrl.Success)
                {
                    Log.Info("Updater: the latest release has no " + ChecksumsName + "; not installing unverified files");
                    return false;
                }
                string releaseBuild = build.Groups[1].Value.ToUpperInvariant();
                Match tag = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
                void RememberRelease(string id)
                {
                    // For the UI (BuildInfo.Release): which release this DLL is. Only a tag; never blocks the start.
                    if (!tag.Success) return;
                    try { File.WriteAllText(Path.Combine(modPath, BuildInfo.ReleaseFile), tag.Groups[1].Value + " " + id); }
                    catch { }
                }
                DateTime releaseTime = DateTime.Parse(published.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
                DateTime localTime = File.GetLastWriteTimeUtc(dllPath);
                if (releaseBuild == BuildInfo.Id)
                {
                    Log.Info("Updater: up to date (build " + BuildInfo.Id + ", checked " + apiUrl + ")");
                    RememberRelease(BuildInfo.Id);
                    return false;
                }
                if (releaseTime <= localTime) // your own build is recognised by its id above; this only stops downgrades
                {
                    Log.Info("Updater: the installed build " + BuildInfo.Id + " (" + localTime.ToString("u") + ") is newer than release build "
                             + releaseBuild + " (" + releaseTime.ToString("u") + "); not updating");
                    return false;
                }

                Log.Info("Updater: downloading build " + releaseBuild + " (" + releaseTime.ToString("u") + ") from " + url.Groups[1].Value);
                string cache = string.IsNullOrEmpty(cacheRoot) ? DefaultCacheRoot() : cacheRoot;
                tempDir = Path.Combine(cache, "update-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                string checksumsPath = Path.Combine(tempDir, ChecksumsName);
                string zipPath = Path.Combine(tempDir, AssetName);
                byte[] checksumsBytes = GetBytes(checksumsUrl.Groups[1].Value, DownloadTimeoutMs);
                File.WriteAllBytes(checksumsPath, checksumsBytes);
                byte[] zip = GetBytes(url.Groups[1].Value, DownloadTimeoutMs);
                File.WriteAllBytes(zipPath, zip);

                Dictionary<string, string> sums = ParseChecksums(Encoding.UTF8.GetString(checksumsBytes));
                string expectedZip = Lookup(sums, AssetName);
                if (expectedZip == null)
                {
                    Log.Error("Updater: " + ChecksumsName + " has no entry for " + AssetName + "; not installing");
                    return false;
                }
                string zipHash = Sha256Hex(zip);
                if (!string.Equals(zipHash, expectedZip, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Error("Updater: " + AssetName + " SHA256 " + zipHash + " does not match " + ChecksumsName + " (" + expectedZip + "); not installing");
                    return false;
                }

                byte[] dll = null;
                using (var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
                {
                    ZipArchiveEntry entry = archive.Entries.FirstOrDefault(e => e.Name.Equals("TABMultiplayer.dll", StringComparison.OrdinalIgnoreCase));
                    if (entry == null) { Log.Error("Updater: " + AssetName + " has no TABMultiplayer.dll"); return false; }
                    using (var s = entry.Open())
                    using (var m = new MemoryStream())
                    {
                        s.CopyTo(m);
                        dll = m.ToArray();
                    }
                }
                string expectedDll = Lookup(sums, "TABMultiplayer.dll");
                if (expectedDll == null)
                {
                    Log.Error("Updater: " + ChecksumsName + " has no entry for TABMultiplayer.dll; not installing");
                    return false;
                }
                string dllHash = Sha256Hex(dll);
                if (!string.Equals(dllHash, expectedDll, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Error("Updater: the downloaded DLL SHA256 " + dllHash + " does not match " + ChecksumsName + " (" + expectedDll + "); not installing");
                    return false;
                }
                if (dllHash.Substring(0, 12) != releaseBuild)
                {
                    Log.Error("Updater: the downloaded DLL is build " + dllHash.Substring(0, 12) + ", the release says " + releaseBuild + "; not installing");
                    return false;
                }

                if (!InstallDll(dllPath, dll, releaseBuild)) return false;
                RememberRelease(releaseBuild);
                Log.Info("Updater: installed build " + releaseBuild + "; restarting the game");
                try { if (restart != null) restart(modPath); }
                catch (Exception ex) { Log.Error("Updater: could not restart the game", ex); }
                return true;
            }
            catch (Exception ex)
            {
                Log.Info("Updater: could not check for updates (" + ex.GetType().Name + ": " + ex.Message + "); starting normally");
                return false;
            }
            finally
            {
                try { if (tempDir != null && Directory.Exists(tempDir)) Directory.Delete(tempDir, true); }
                catch { }
            }
        }

        private static string DefaultCacheRoot()
        {
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(documents)) return Path.Combine(Path.GetTempPath(), "TABMultiplayer-cache");
            return Path.Combine(documents, "My Games", "They Are Billions", "cache", "TABMultiplayer");
        }

        private static Dictionary<string, string> ParseChecksums(string text)
        {
            var sums = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                Match m = Regex.Match(line, "^([0-9A-Fa-f]{64})\\s+\\*?(.+?)\\s*$");
                if (!m.Success) continue;
                string name = Path.GetFileName(m.Groups[2].Value.Trim());
                if (!string.IsNullOrEmpty(name)) sums[name] = m.Groups[1].Value.ToUpperInvariant();
            }
            return sums;
        }

        private static string Lookup(Dictionary<string, string> sums, string name)
        {
            return sums.TryGetValue(name, out string value) ? value : null;
        }

        private static string Sha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToUpperInvariant();
        }

        private static string Sha256Hex(string path)
        {
            using (var sha = SHA256.Create())
            using (FileStream file = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToUpperInvariant();
            }
        }

        /// <summary>
        /// Writes the new DLL to a temp file next to the old one, checks it, renames the loaded old DLL to .old and moves
        /// the new one in. On any failure the old DLL is restored and left in place.
        /// </summary>
        private static bool InstallDll(string dllPath, byte[] dll, string releaseBuild)
        {
            string temp = dllPath + ".new";
            string backup = dllPath + ".old";
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(dll, 0, dll.Length);
                    fs.Flush(true);
                }
                if (!string.Equals(Sha256Hex(temp), Sha256Hex(dll), StringComparison.OrdinalIgnoreCase))
                {
                    Log.Error("Updater: the written update DLL does not match; keeping the installed build");
                    try { File.Delete(temp); } catch { }
                    return false;
                }
                File.Move(dllPath, backup);
                try
                {
                    File.Move(temp, dllPath);
                }
                catch
                {
                    try
                    {
                        if (!File.Exists(dllPath) && File.Exists(backup)) File.Move(backup, dllPath);
                    }
                    catch (Exception restoreEx)
                    {
                        Log.Error("Updater: could not restore the previous DLL after a failed install", restoreEx);
                    }
                    throw;
                }
                return true;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                Log.Error("Updater: could not install build " + releaseBuild + "; keeping the installed build", ex);
                return false;
            }
        }

        private static string Get(string url, int timeoutMs) => Encoding.UTF8.GetString(GetBytes(url, timeoutMs));

        private static byte[] GetBytes(string url, int timeoutMs)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Timeout = timeoutMs;
            request.ReadWriteTimeout = timeoutMs;
            request.UserAgent = "TABMultiplayer-updater";
            request.Accept = "application/vnd.github+json, application/octet-stream";
            using (var response = (HttpWebResponse)request.GetResponse())
            using (Stream s = response.GetResponseStream())
            using (var m = new MemoryStream())
            {
                s.CopyTo(m);
                return m.ToArray();
            }
        }

        /// <summary>
        /// Quit and start the game again through Steam (a few seconds later, so Steam sees this process gone). The mod
        /// loader marks a running game as "did not exit normally" and would ask to disable all mods: mark it normal.
        /// </summary>
        private static void Restart(string modPath)
        {
            try
            {
                string config = Path.Combine(Path.GetDirectoryName(modPath.TrimEnd('\\', '/')) ?? modPath, "ModLoaderConfig.json");
                if (File.Exists(config))
                {
                    string text = File.ReadAllText(config);
                    File.WriteAllText(config, Regex.Replace(text, "(\"LastGameExitedNormally\"\\s*:\\s*)false", "${1}true"));
                }
            }
            catch (Exception ex)
            {
                Log.Error("Updater: could not mark the exit as normal", ex);
            }
            Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 5 127.0.0.1 >nul & start \"\" steam://rungameid/644930")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            });
            Environment.Exit(0);
        }
    }
}
