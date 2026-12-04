using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Windows.Forms;

namespace TABMultiplayer.Setup
{
    // TABMultiplayer-Setup.exe [--game-dir <folder>] [--install | --uninstall] [--silent] [--yes] [--log <file>]
    //   no arguments   the window (players)
    //   --install      start installing at once (used after the restart with admin rights)
    //   --silent       no window: install or uninstall, write the log to --log, exit code 0 = done (tests)
    //   --yes          install even when the game version differs from the loader's
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string gameDir = Arg(args, "--game-dir");
            bool install = args.Contains("--install"), uninstall = args.Contains("--uninstall");
            if (args.Contains("--silent")) return Silent(gameDir, uninstall, args.Contains("--yes"), Arg(args, "--log"));

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(gameDir, install ? MainForm.Start.Install : uninstall ? MainForm.Start.Uninstall : MainForm.Start.None));
            return 0;
        }

        private static int Silent(string gameDir, bool uninstall, bool yes, string logFile)
        {
            Action<string> log = line =>
            {
                Console.WriteLine(line);
                if (logFile != null) File.AppendAllText(logFile, line + Environment.NewLine);
            };
            try
            {
                gameDir = gameDir ?? Installer.FindGameDir();
                if (gameDir == null || !File.Exists(Path.Combine(gameDir, "TheyAreBillions.exe")))
                    throw new SetupException("They Are Billions was not found.");
                log("Game folder: " + gameDir);
                var installer = new Installer(gameDir, log);
                if (uninstall) installer.Uninstall();
                else installer.Install(version => { log("Game version " + version + " (the loader is made for " + Installer.GameVersion + ")"); return yes; });
                log("DONE");
                return 0;
            }
            catch (Exception ex)
            {
                log("FAILED: " + (ex is SetupException ? ex.Message : ex.ToString()));
                return 1;
            }
        }

        private static string Arg(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        // Starts this exe again with admin rights (the game folder is in Program Files). False when the player said no.
        internal static bool RestartElevated(string arguments)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, arguments) { Verb = "runas", UseShellExecute = true });
                return true;
            }
            catch (System.ComponentModel.Win32Exception) { return false; } // the UAC question was answered with No
        }
    }
}
