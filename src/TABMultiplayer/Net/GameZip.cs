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

        public static string Folder => Path.Combine(ModEntry.DataPath, "game-zips");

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

        /// <summary>What one zip needs, taken when the game ends (the next game may start while it is written).</summary>
        private sealed class Job
        {
            public string Name, Role, How, ReplayDir, RecordingDir, CopyTo;
            public int GameId;
            public long LogOffset;
            public DateTime Start, End;
        }

        private static System.Threading.Tasks.Task _running = System.Threading.Tasks.Task.CompletedTask;

        /// <summary>
        /// The game ended (once per game; later calls do nothing). The zip is written on a background thread, so the menu
        /// comes at once (user, 2026-12-02); <paramref name="waitMs"/> &gt; 0 waits for it that long (the window closes).
        /// </summary>
        public static void Finish(string how, int waitMs = 0)
        {
            LiveLog.End(); // host: the rest of its own lines into merged.log (also when no zip is written)
            Job job;
            lock (Gate)
            {
                if (!_open) return;
                _open = false;
                try
                {
                    Config config = Config.Load(ModEntry.DataPath);
                    if (!config.GameZips || ((!string.IsNullOrEmpty(config.AutoRun) || Instance.Id > 1) && !config.TestGameZips)) return;
                    job = new Job
                    {
                        Name = _name, Role = _role, How = how, GameId = _gameId, LogOffset = _logOffset, Start = _start, End = DateTime.Now,
                        ReplayDir = Replay.LastDir, RecordingDir = Determinism.DeterminismTest.CurrentRecorder?.Dir,
                        CopyTo = (config.GameZipFolder ?? "").Trim(),
                    };
                }
                catch (Exception ex) { Log.Error("GameZip: could not start the zip", ex); return; }
            }
            System.Threading.Tasks.Task task;
            lock (Gate)
            {
                task = _running = _running.ContinueWith(_ =>
                {
                    try { Write(job); }
                    catch (Exception ex) { Log.Error("GameZip: could not write the zip", ex); }
                });
            }
            if (waitMs > 0)
            {
                ExitWatchdog.Step("writing the game zip");
                if (!task.Wait(waitMs)) Log.Info("GameZip: still writing after " + waitMs + " ms; the window closes anyway");
                ExitWatchdog.Step("game zip done");
            }
        }

        private static void Write(Job job)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // Host: the live client logs and merged.log (LiveLog) are complete on the local disk before they are zipped.
            if (!LiveLog.WaitLocalIdle(5000)) Log.Info("GameZip: the live client logs were still being written after 5 s; zipping what is there");
            Directory.CreateDirectory(Folder);
            string safe = string.Join("_", (job.Name ?? "game").Split(Path.GetInvalidFileNameChars())).Trim();
            if (safe.Length > 40) safe = safe.Substring(0, 40);
            string path = Path.Combine(Folder, job.Start.ToString("yyyyMMdd-HHmm") + "-" + (safe.Length > 0 ? safe : "game") + ".zip");
            int files = 0;
            using (ZipArchive zip = ZipFile.Open(path + ".tmp", ZipArchiveMode.Create))
            {
                var info = new StringBuilder();
                info.AppendLine("Mod: " + BuildInfo.Display());
                info.AppendLine("Game: " + job.Name + " (game " + job.GameId + ")");
                info.AppendLine("Started: " + job.Start.ToString("yyyy-MM-dd HH:mm:ss") + ", ended: " + job.End.ToString("yyyy-MM-dd HH:mm:ss") + " (" + job.How + ")");
                info.AppendLine("This PC was " + job.Role);
                AddText(zip, "info.txt", info.ToString());

                // This PC's mod log, from the start of this game.
                byte[] log = ReadFrom(Log.FilePath, job.LogOffset);
                if (log != null) { AddBytes(zip, "mod-log.txt", log); files++; }
                // The game's own log (it starts anew with every program start).
                string zxLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "They Are Billions", "ZXLog.txt");
                byte[] zx = ReadFrom(zxLog, 0);
                if (zx != null) { AddBytes(zip, "ZXLog.txt", zx); files++; }

                files += AddFolder(zip, job.ReplayDir, "replay");
                // Host: what the other players sent during this game.
                string clientLogs = Path.Combine(ModEntry.DataPath, "client-logs");
                if (Directory.Exists(clientLogs))
                    foreach (string dir in Directory.GetDirectories(clientLogs, "*-game" + job.GameId))
                        if (Directory.GetLastWriteTime(dir) >= job.Start.AddMinutes(-1))
                            files += AddFolder(zip, dir, "players/" + Path.GetFileName(dir));
                // Desync files of this game.
                string runs = Path.Combine(ModEntry.DataPath, "runs");
                if (Directory.Exists(runs))
                    foreach (string f in Directory.GetFiles(runs, "desync-*.txt").Where(f => File.GetLastWriteTime(f) >= job.Start))
                    {
                        byte[] b = ReadFrom(f, 0);
                        if (b != null) { AddBytes(zip, "desync/" + Path.GetFileName(f), b); files++; }
                    }
                // The tick recording (debug logs on).
                string rec = job.RecordingDir;
                if (rec != null && Directory.Exists(rec) && Directory.GetLastWriteTime(rec) >= job.Start) files += AddFolder(zip, rec, "recording");
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(path + ".tmp", path);
            Log.Info("GameZip: " + path + " (" + files + " file(s), " + (new FileInfo(path).Length / 1024) + " KB, " + sw.ElapsedMilliseconds + " ms)");
            Prune();
            CopyOut(job.CopyTo);
        }

        /// <summary>
        /// ini GameZipFolder (for example a network drive, W:\): every local zip that is not there yet is copied there, after a
        /// zip is written. The local folder keeps its copies; a drive that is not reachable now gets them after the next game.
        /// </summary>
        private static void CopyOut(string target)
        {
            if (string.IsNullOrEmpty(target)) return;
            try
            {
                if (!Directory.Exists(target)) Directory.CreateDirectory(target);
                foreach (FileInfo zip in new DirectoryInfo(Folder).GetFiles("*.zip"))
                {
                    string to = Path.Combine(target, zip.Name);
                    if (File.Exists(to) && new FileInfo(to).Length == zip.Length) continue;
                    File.Copy(zip.FullName, to + ".tmp", true);
                    if (File.Exists(to)) File.Delete(to);
                    File.Move(to + ".tmp", to);
                    Log.Info("GameZip: copied " + zip.Name + " to " + target);
                }
            }
            catch (Exception ex) { Log.Info("GameZip: could not copy to " + target + " now (" + ex.Message + "); trying again after the next game"); }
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
            using (Stream s = zip.CreateEntry(name, CompressionLevel.Fastest).Open()) s.Write(data, 0, data.Length);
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
                // The state recording (ticks.csv, dumps.csv) was never finished on a window close, so everything after the last
                // 300-tick write was lost (2026-12-05). Finish it first, after the running tick, so the zip below holds it whole.
                try
                {
                    Determinism.StateRecorder recorder = Determinism.DeterminismTest.CurrentRecorder;
                    if (recorder != null)
                    {
                        Determinism.DeterministicClock.WaitForPendingTick();
                        recorder.Finish("the game window was closed");
                    }
                }
                catch (Exception ex) { Log.Error("GameZip: could not finish the recording on close", ex); }
                try
                {
                    if (!_open) return;
                    Replay.EndRecording();
                    Finish("the game window was closed", waitMs: 8000);
                }
                catch (Exception ex) { Log.Error("GameZip: zip on close failed", ex); }
            }
        }
    }
}
