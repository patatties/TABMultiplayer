using System;
using System.IO;
using System.Text;
using System.Threading;

namespace TABMultiplayer
{
    /// <summary>
    /// Own log file in the mod folder (Mods\TABMultiplayer\TABMultiplayer.log), plus a copy
    /// to the game's ZXLog.txt. Thread-safe: the game logs from several threads.
    /// </summary>
    internal static class Log
    {
        private static readonly object Gate = new object();
        private static string _path;

        /// <summary>Full path of this instance's log file (LogShipper sends it to the host).</summary>
        public static string FilePath => _path;

        public static void Init(string modPath)
        {
            _path = Path.Combine(modPath, "TABMultiplayer" + Instance.FileSuffix + ".log");
            lock (Gate)
            {
                File.WriteAllText(_path, string.Empty, Encoding.UTF8);
            }
        }

        public static void Info(string message) => Write("INFO", message);

        public static void Error(string message, Exception ex = null) =>
            Write("ERROR", ex == null ? message : message + Environment.NewLine + ex);

        private static void Write(string level, string message)
        {
            string line = string.Format("{0:HH:mm:ss.fff} [{1}] [T{2}] {3}",
                DateTime.Now, level, Thread.CurrentThread.ManagedThreadId, message);
            try
            {
                if (_path != null)
                {
                    lock (Gate)
                    {
                        File.AppendAllText(_path, line + Environment.NewLine, Encoding.UTF8);
                    }
                }
                DXVision.DXLog.Write("[TABMultiplayer] " + message);
            }
            catch
            {
                // Logging must never crash the game.
            }
        }
    }
}
