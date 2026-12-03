using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using TABMultiplayer.Determinism;

namespace TABMultiplayer.Net
{
    /// <summary>
    /// Clients send their diagnostics to the host, so the host has everything to analyse a game (user's request,
    /// 2026-11-29). Over the session's own link (Steam P2P or TCP), as lobby-layer messages (S.*):
    ///  1. during the game, every 30 s: the new lines of the client's log (S.LOG). Small, and most of it has arrived
    ///     whatever happens later (a crash, or the host quitting first);
    ///  2. on the first DESYNC: the client's recording once: ticks.csv, inputs.csv and dumps.csv, gzipped (S.FILE);
    ///  3. at the end (back to the menu, or the game window closing): the last log lines plus ticks.csv and inputs.csv.
    /// The host stores them in Mods\TABMultiplayer\client-logs\&lt;date&gt;-game&lt;id&gt;\player&lt;N&gt;-&lt;name&gt;\.
    /// </summary>
    internal static class LogShipper
    {
        private const int LogIntervalSec = 30;
        private const int ChunkBytes = 192 * 1024;

        private static long _logOffset;
        private static bool _desyncSent, _finalSent, _desyncUploadPending;
        private static readonly Stopwatch DesyncWait = new Stopwatch();
        private static readonly Stopwatch Timer = Stopwatch.StartNew();

        private static bool Active => Session.Current == Session.Phase.InGame && !Session.IsHost;

        /// <summary>A new session game starts: ship the log from where the game starts.</summary>
        public static void Reset()
        {
            _desyncSent = false;
            _finalSent = false;
            _desyncUploadPending = false;
            Timer.Restart();
            try { _logOffset = File.Exists(Log.FilePath) ? new FileInfo(Log.FilePath).Length : 0; }
            catch { _logOffset = 0; }
        }

        /// <summary>Main thread, every frame (from Session's frame).</summary>
        public static void Frame()
        {
            // The desync file (every entity of that tick) at once: the host's game zip then holds both sides to compare. Not
            // cleared by a new game: the automatic reload comes a few seconds after the desync (2026-12-03).
            string desyncFile = _desyncFile;
            if (desyncFile != null && Session.Current == Session.Phase.InGame && !Session.IsHost && File.Exists(desyncFile))
            {
                _desyncFile = null;
                SendFile(desyncFile, Path.GetFileName(desyncFile));
            }
            // The recorder writes its files every 10 s of game time: send the desync recording a little later.
            if (_desyncUploadPending && Active && DesyncWait.Elapsed.TotalSeconds > 12)
            {
                _desyncUploadPending = false;
                SendNewLogLines();
                SendRecording(includeDumps: true);
            }
            if (!Active || Timer.Elapsed.TotalSeconds < LogIntervalSec) return;
            Timer.Restart();
            SendNewLogLines();
        }

        private static volatile string _desyncFile;

        /// <summary>Lockstep wrote this client's first desync file of the game (any thread).</summary>
        public static void NoteDesyncFile(string path) { if (_desyncFile == null) _desyncFile = path; }

        /// <summary>Lockstep saw a DESYNC (any thread): send the whole recording once.</summary>
        public static void OnDesync()
        {
            Session.Post(() =>
            {
                if (!Active || _desyncSent) return;
                _desyncSent = true;
                Log.Info("LogShipper: desync, sending this player's recording to the host in a moment (once it is on disk)");
                _desyncUploadPending = true;
                DesyncWait.Restart();
            });
        }

        /// <summary>The game ends for this client (back to the menu, or the window closes): last log lines and the recording.</summary>
        public static void FinalUpload()
        {
            if (!Active || _finalSent) return;
            _finalSent = true;
            Log.Info("LogShipper: game over, sending the log and recording to the host");
            SendNewLogLines();
            SendRecording(includeDumps: false);
        }

        /// <summary>The game window closes (DXForm.OnClosing, before the game is disposed): last upload, then a moment for delivery.</summary>
        [HarmonyLib.HarmonyPatch]
        private static class WindowClosingPatch
        {
            // DXForm is internal to DXPlatform_Desktop: look it up by name.
            private static System.Reflection.MethodBase TargetMethod() =>
                HarmonyLib.AccessTools.Method(HarmonyLib.AccessTools.TypeByName("DXPlatform_Desktop.DXForm"), "OnClosing");

            [HarmonyLib.HarmonyPrefix]
            private static void Prefix()
            {
                try
                {
                    if (!Active || _finalSent) return;
                    FinalUpload();
                    Thread.Sleep(2000); // give Steam P2P / TCP a moment to deliver before the process ends
                }
                catch (Exception ex) { Log.Error("LogShipper: upload on close failed", ex); }
            }
        }

        private static void SendNewLogLines()
        {
            try
            {
                string path = Log.FilePath;
                if (path == null || !File.Exists(path)) return;
                byte[] data;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length <= _logOffset) return;
                    fs.Seek(_logOffset, SeekOrigin.Begin);
                    data = new byte[fs.Length - _logOffset];
                    int read = 0;
                    while (read < data.Length) { int n = fs.Read(data, read, data.Length - read); if (n <= 0) break; read += n; }
                    _logOffset += read;
                }
                for (int offset = 0; offset < data.Length; offset += ChunkBytes)
                    Session.SendToHost("S.LOG|" + Convert.ToBase64String(data, offset, Math.Min(ChunkBytes, data.Length - offset)));
            }
            catch (Exception ex)
            {
                Log.Error("LogShipper: sending the log failed", ex);
            }
        }

        private static void SendRecording(bool includeDumps)
        {
            string dir = DeterminismTest.CurrentRecorder?.Dir;
            if (dir == null || !Directory.Exists(dir)) return;
            foreach (string name in includeDumps ? new[] { "ticks.csv", "inputs.csv", "dumps.csv" } : new[] { "ticks.csv", "inputs.csv" })
                SendFile(Path.Combine(dir, name), name);
        }

        private static void SendFile(string path, string name)
        {
            {
                try
                {
                    if (!File.Exists(path)) return;
                    byte[] zipped;
                    using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var output = new MemoryStream())
                    {
                        using (var gz = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true)) input.CopyTo(gz);
                        zipped = output.ToArray();
                    }
                    int count = Math.Max(1, (zipped.Length + ChunkBytes - 1) / ChunkBytes);
                    for (int i = 0; i < count; i++)
                    {
                        int offset = i * ChunkBytes;
                        Session.SendToHost("S.FILE|" + name + "|" + i + "|" + count + "|" + Convert.ToBase64String(zipped, offset, Math.Min(ChunkBytes, zipped.Length - offset)));
                    }
                    Log.Info("LogShipper: sent " + name + " (" + zipped.Length + " bytes gzipped, " + count + " chunk(s))");
                }
                catch (Exception ex)
                {
                    Log.Error("LogShipper: sending " + name + " failed", ex);
                }
            }
        }

        // ================= host side =================

        /// <summary>Host: folder for this player's files in the current game.</summary>
        public static string FolderFor(int player, string name, int gameId, DateTime gameStart)
        {
            string safe = string.Join("_", (name ?? "player").Split(Path.GetInvalidFileNameChars()));
            string dir = Path.Combine(ModEntry.Mod.ModPath, "client-logs", gameStart.ToString("yyyyMMdd-HHmmss") + "-game" + gameId, "player" + player + "-" + safe);
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static void AppendLog(string folder, string b64)
        {
            byte[] data = Convert.FromBase64String(b64);
            using (var fs = new FileStream(Path.Combine(folder, "TABMultiplayer.log"), FileMode.Append, FileAccess.Write, FileShare.Read))
                fs.Write(data, 0, data.Length);
        }

        public static void WriteFile(string folder, string name, byte[] gzipped)
        {
            string safe = Path.GetFileName(name);
            using (var input = new GZipStream(new MemoryStream(gzipped), CompressionMode.Decompress))
            using (var output = File.Create(Path.Combine(folder, safe)))
                input.CopyTo(output);
        }
    }
}
