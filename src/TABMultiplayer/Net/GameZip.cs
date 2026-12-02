using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace TABMultiplayer.Net
{
    /// <summary>
    /// One zip per multiplayer game (user, 2026-12-02: "na een potje alle relevante bestanden in één zip, makkelijk over te
    /// dragen"). When the game ends (back to the menu, won or lost, Exit, Save and Exit, or the window closing) this PC writes
    /// Mods\TABMultiplayer\game-zips\&lt;date&gt;-&lt;name&gt;.zip with: the replay of the game, this PC's mod log of the game,
    /// the game's own log (ZXLog.txt), the logs the other players sent (host), desync files and the tick recording (when on),
    /// and info.txt. The last 20 zips are kept. Options > Multiplayer: "Game zip" (on by default). Not in test windows.
    /// </summary>
    internal static class GameZip
    {
        private const int Keep = 20;
        private static bool _open;
        private static int _gameId;
        private static DateTime _start;
        private static string _name, _role;
        private static long _logOffset;
        private static readonly object Gate = new object();

        public static string Folder => Path.Combine(ModEntry.Mod.ModPath, "game-zips");

        /// <summary>A session game starts on this PC.</summary>
        public static void Begin(int gameId, DateTime start, string name)
        {
            if (Replay.Playing) return; // watching a replay is not a game of its own
            lock (Gate)
            {
                _open = true;
                _gameId = gameId;
                _start = start;
                _name = name;
                _role = (Session.IsHost ? "the host" : "player " + Session.LocalPlayer) + "; mode " + Session.Kind + "; options " + Session.OptionsText();
                try { _logOffset = File.Exists(Log.FilePath) ? new FileInfo(Log.FilePath).Length : 0; } catch { _logOffset = 0; }
            }
        }

        /// <summary>The game ended (once per game; later calls do nothing).</summary>
        public static void Finish(string how)
        {
            lock (Gate)
            {
                if (!_open) return;
                _open = false;
                try
                {
                    Config config = Config.Load(ModEntry.Mod.ModPath);
                    if (!config.GameZips || ((!string.IsNullOrEmpty(config.AutoRun) || Instance.Id > 1) && !config.TestGameZips)) return;
                    Write(how);
                }
                catch (Exception ex) { Log.Error("GameZip: could not write the zip", ex); }
            }
        }

        private static void Write(string how)
        {
            Directory.CreateDirectory(Folder);
            string safe = string.Join("_", (_name ?? "game").Split(Path.GetInvalidFileNameChars())).Trim();
            if (safe.Length > 40) safe = safe.Substring(0, 40);
            string path = Path.Combine(Folder, _start.ToString("yyyyMMdd-HHmm") + "-" + (safe.Length > 0 ? safe : "game") + ".zip");
            int files = 0;
            using (ZipArchive zip = ZipFile.Open(path + ".tmp", ZipArchiveMode.Create))
            {
                var info = new StringBuilder();
                info.AppendLine("Mod: " + BuildInfo.Display());
                info.AppendLine("Game: " + _name + " (game " + _gameId + ")");
                info.AppendLine("Started: " + _start.ToString("yyyy-MM-dd HH:mm:ss") + ", ended: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " (" + how + ")");
                info.AppendLine("This PC was " + _role);
                AddText(zip, "info.txt", info.ToString());

                // This PC's mod log, from the start of this game.
                byte[] log = ReadFrom(Log.FilePath, _logOffset);
                if (log != null) { AddBytes(zip, "mod-log.txt", log); files++; }
                // The game's own log (it starts anew with every program start).
                string zxLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "They Are Billions", "ZXLog.txt");
                byte[] zx = ReadFrom(zxLog, 0);
                if (zx != null) { AddBytes(zip, "ZXLog.txt", zx); files++; }

                files += AddFolder(zip, Replay.LastDir, "replay");
                // Host: what the other players sent during this game.
                string clientLogs = Path.Combine(ModEntry.Mod.ModPath, "client-logs");
                if (Directory.Exists(clientLogs))
                    foreach (string dir in Directory.GetDirectories(clientLogs, "*-game" + _gameId))
                        if (Directory.GetLastWriteTime(dir) >= _start.AddMinutes(-1))
                            files += AddFolder(zip, dir, "players/" + Path.GetFileName(dir));
                // Desync files of this game.
                string runs = Path.Combine(ModEntry.Mod.ModPath, "runs");
                if (Directory.Exists(runs))
                    foreach (string f in Directory.GetFiles(runs, "desync-*.txt").Where(f => File.GetLastWriteTime(f) >= _start))
                    {
                        byte[] b = ReadFrom(f, 0);
                        if (b != null) { AddBytes(zip, "desync/" + Path.GetFileName(f), b); files++; }
                    }
                // The tick recording (debug logs on).
                string rec = Determinism.DeterminismTest.CurrentRecorder?.Dir;
                if (rec != null && Directory.Exists(rec) && Directory.GetLastWriteTime(rec) >= _start) files += AddFolder(zip, rec, "recording");
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(path + ".tmp", path);
            Log.Info("GameZip: " + path + " (" + files + " file(s), " + (new FileInfo(path).Length / 1024) + " KB)");
            Prune();
        }

        private static int AddFolder(ZipArchive zip, string dir, string prefix)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
            int n = 0;
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                byte[] b = ReadFrom(f, 0);
                if (b == null) continue;
                AddBytes(zip, prefix + "/" + f.Substring(dir.Length).TrimStart('\\', '/').Replace('\\', '/'), b);
                n++;
            }
            return n;
        }

        /// <summary>A file that may still be open for writing (logs): read shared, from an offset.</summary>
        private static byte[] ReadFrom(string path, long offset)
        {
            try
            {
                if (path == null || !File.Exists(path)) return null;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (offset > fs.Length) offset = 0;
                    fs.Seek(offset, SeekOrigin.Begin);
                    var ms = new MemoryStream();
                    fs.CopyTo(ms);
                    return ms.ToArray();
                }
            }
            catch { return null; }
        }

        private static void AddBytes(ZipArchive zip, string name, byte[] data)
        {
            using (Stream s = zip.CreateEntry(name, CompressionLevel.Optimal).Open()) s.Write(data, 0, data.Length);
        }

        private static void AddText(ZipArchive zip, string name, string text) => AddBytes(zip, name, Encoding.UTF8.GetBytes(text));

        private static void Prune()
        {
            try
            {
                foreach (FileInfo old in new DirectoryInfo(Folder).GetFiles("*.zip").OrderByDescending(f => f.CreationTimeUtc).Skip(Keep))
                    old.Delete();
            }
            catch (Exception ex) { Log.Error("GameZip: could not remove old zips", ex); }
        }

        /// <summary>The game window closes during a game: finish the replay and write the zip before the process ends.</summary>
        [HarmonyLib.HarmonyPatch]
        private static class WindowClosingPatch
        {
            private static System.Reflection.MethodBase TargetMethod() =>
                HarmonyLib.AccessTools.Method(HarmonyLib.AccessTools.TypeByName("DXPlatform_Desktop.DXForm"), "OnClosing");

            [HarmonyLib.HarmonyPrefix]
            private static void Prefix()
            {
                try
                {
                    if (!_open) return;
                    Replay.EndRecording();
                    Finish("the game window was closed");
                }
                catch (Exception ex) { Log.Error("GameZip: zip on close failed", ex); }
            }
        }
    }
}
