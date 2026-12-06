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
    ///  1. during the game, every 5 s: the new lines of the client's log, gzipped, at most 64 KB of log per send (the rest
    ///     follows next time), so a burst never floods the link next to the lockstep messages (S.LOG2|tick|unix ms|base64;
    ///     user 2026-12-06: live, so a crash loses at most the last seconds). The host writes them at once (LiveLog);
    ///  2. on the first DESYNC: the client's recording once: ticks.csv, inputs.csv and dumps.csv, gzipped (S.FILE);
    ///  3. at the end (back to the menu, or the game window closing): the last log lines plus ticks.csv and inputs.csv.
    /// The host stores them in Mods\TABMultiplayer\client-logs\&lt;date&gt;-game&lt;id&gt;\player&lt;N&gt;-&lt;name&gt;\ and merged.log
    /// (LiveLog). Main thread only; reads the tick as a label, never simulation state otherwise.
    /// </summary>
    internal static class LogShipper
    {
        private const int LogIntervalSec = 5;
        private const int ChunkBytes = 192 * 1024;     // S.FILE chunks
        private const int LogSendBytes = 64 * 1024;    // raw log per S.LOG2
        private const int LogFinalBytes = 8 * 1024 * 1024; // at most this much in one go (desync, game end)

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
                SendNewLogLines(LogFinalBytes);
                SendRecording(includeDumps: true);
            }
            if (!Active || Timer.Elapsed.TotalSeconds < LogIntervalSec) return;
            Timer.Restart();
            SendNewLogLines(LogSendBytes);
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
            SendNewLogLines(LogFinalBytes);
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

        /// <summary>The log's new bytes since the last send, at most <paramref name="maxBytes"/>, in gzipped pieces of up to 64 KB.</summary>
        private static void SendNewLogLines(int maxBytes)
        {
            try
            {
                string path = Log.FilePath;
                if (path == null || !File.Exists(path)) return;
                byte[] data;
                int length;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length <= _logOffset) return;
                    long available = fs.Length - _logOffset;
                    bool more = available > maxBytes;
                    fs.Seek(_logOffset, SeekOrigin.Begin);
                    data = new byte[(int)Math.Min(available, maxBytes)];
                    int read = 0;
                    while (read < data.Length) { int n = fs.Read(data, read, data.Length - read); if (n <= 0) break; read += n; }
                    length = read;
                    // Cut after the last whole line when the rest follows later (no line split over two sends).
                    if (more && length > 0)
                    {
                        int lastNewline = Array.LastIndexOf(data, (byte)'\n', length - 1);
                        if (lastNewline > 0) length = lastNewline + 1;
                    }
                    _logOffset += length;
                }
                long tick = DeterministicClock.Ticks; // a label for the host's merged log only
                for (int offset = 0; offset < length; )
                {
                    int count = Math.Min(LogSendBytes, length - offset);
                    if (offset + count < length)
                    {
                        int lastNewline = Array.LastIndexOf(data, (byte)'\n', offset + count - 1, count);
                        if (lastNewline > offset) count = lastNewline + 1 - offset;
                    }
                    byte[] zipped;
                    using (var output = new MemoryStream())
                    {
                        using (var gz = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true)) gz.Write(data, offset, count);
                        zipped = output.ToArray();
                    }
                    Session.SendToHost("S.LOG2|" + tick + "|" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + "|" + Convert.ToBase64String(zipped));
                    offset += count;
                }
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
    }
}
