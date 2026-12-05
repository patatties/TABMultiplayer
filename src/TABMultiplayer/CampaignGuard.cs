using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;
using ZX;

namespace TABMultiplayer
{
    /// <summary>
    /// Keeps the player's single-player saves and campaign safe (2026-12-05: players lost campaign progress and saves since
    /// using the mod). Campaign progress is the *.zxcampaign files (id.zxcampaign, and id~.zxcampaign with the campaign's
    /// current status) in the game's save folder Documents\My Games\They Are Billions\Saves; saves are *.zxsav with a
    /// *.zxcheck of the same name. Before this fix the mod could send the game to another folder: Saves.i2 when an old game
    /// process still held instance slot 1, or Saves\Multiplayer while a lobby was open.
    ///  - Prevent: SaveFolderPatch never redirects while campaign code runs (CampaignActive); only test windows get an
    ///    instance suffix (SaveRestorer.FolderSuffix); DeleteSaveGames never deletes in Saves while a multiplayer game runs.
    ///  - Recover (Run, at mod start, normal play): single-player saves and campaign files found only in those other folders
    ///    are copied (never moved, never overwriting) back into Saves. A newer copy of a file that Saves also has goes to
    ///    Saves\TABMultiplayer-recovered\&lt;folder&gt; (a save can't be renamed: its password derives from its file name).
    ///    Nothing to recover: nothing changes, only the inventory is logged.
    ///  - Safety net: a snapshot of Saves into TABMultiplayer\save-backups at every start where Saves changed (last 10).
    ///  - Diagnose: an inventory of every save and campaign file at start, a log line when the menu or the campaign screen
    ///    sees a redirected save folder, and a line (with stack) for every DeleteSaveGames.
    /// </summary>
    internal static class CampaignGuard
    {
        public const string RecoveredFolderName = "TABMultiplayer-recovered";
        private const int KeepSnapshots = 10;
        private const long MaxSnapshotBytes = 300L * 1024 * 1024;
        private static readonly string[] SaveExtensions = { ".zxsav", ".zxcampaign", ".zxcheck" };
        private static readonly string[] CompanionSuffixes = { "", "~", "_Backup", "_Crash" };

        private static string _notice;
        private static bool _noticeShown;
        private static bool _autoRun;

        /// <summary>Documents\My Games\They Are Billions, or the ini's TestDocumentsFolder.</summary>
        private static string GameDocuments(Config config) =>
            !string.IsNullOrWhiteSpace(config.TestDocumentsFolder) ? config.TestDocumentsFolder.Trim()
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "They Are Billions");

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out IntPtr path);

        /// <summary>
        /// Windows "Saved Games"\My Games\They Are Billions\Saves (Steam Cloud's WinSavedGames root). With TestDocumentsFolder:
        /// &lt;TestDocumentsFolder&gt;\_WinSavedGames\Saves.
        /// </summary>
        private static string WinSavedGamesSaves(Config config)
        {
            if (!string.IsNullOrWhiteSpace(config.TestDocumentsFolder)) return Path.Combine(config.TestDocumentsFolder.Trim(), "_WinSavedGames", "Saves");
            string root = null;
            try
            {
                if (SHGetKnownFolderPath(new Guid("4C5C32FF-BB9D-43b0-B5B4-2D72E54EAAA4"), 0, IntPtr.Zero, out IntPtr p) == 0)
                {
                    root = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                }
            }
            catch { }
            if (string.IsNullOrEmpty(root)) root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games");
            return Path.Combine(root, "My Games", "They Are Billions", "Saves");
        }

        // ================= prevent =================

        /// <summary>
        /// True while campaign code runs (the campaign dashboard, or a game state of a campaign): the save folder then never
        /// follows the session redirect. Called on every get_SaveGameFolder, so cheap and never throwing.
        /// </summary>
        public static bool CampaignActive()
        {
            try
            {
                if (ZXGame.get_Current()?.CurrentGameSystem is ZXSystem_CampaignDashboard) return true;
                return ZXCampaign.get_Current() != null;
            }
            catch { return false; }
        }

        /// <summary>A multiplayer (session, lockstep, replay or test auto-session) game is open.</summary>
        private static bool MultiplayerActive() =>
            Net.Session.Current != Net.Session.Phase.Idle || Net.Lockstep.Active || Net.Replay.Playing || Net.AutoSession.Enabled;

        private static bool SameFolder(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        /// <summary>True when this folder is the player's real save folder (Documents\...\Saves).</summary>
        public static bool IsPlayersSaves(string folder) => SameFolder(folder, Determinism.SaveRestorer.SavesFolder);

        private static string ShortStack(int skip) =>
            string.Join(" < ", new StackTrace(skip, false).GetFrames()?.Take(8)
                .Select(f => f.GetMethod()).Where(m => m != null)
                .Select(m => (m.DeclaringType?.Name ?? "?") + "." + m.Name) ?? Enumerable.Empty<string>());

        /// <summary>
        /// Vanilla deletes name.zxsav, name_Backup/_Crash.zxsav, their .zxcheck and name~.zxcampaign (the campaign status).
        /// Every call is logged; while a multiplayer game is open it may not delete anything in the player's Saves folder.
        /// Single-player behaviour stays as it is.
        /// </summary>
        [HarmonyPatch(typeof(ZXGame), nameof(ZXGame.DeleteSaveGames))]
        private static class DeletePatch
        {
            [HarmonyPrefix]
            private static bool Prefix(string name)
            {
                try
                {
                    string folder = ZXGame.get_SaveGameFolder();
                    bool refuse = MultiplayerActive() && IsPlayersSaves(folder);
                    Log.Info("CampaignGuard: DeleteSaveGames('" + name + "') in " + folder + " (session " + Net.Session.Current
                             + (Net.Lockstep.Active ? ", lockstep" : "") + (Net.Replay.Playing ? ", replay" : "") + ")"
                             + (refuse ? ": REFUSED, a multiplayer game may not delete single-player saves" : "") + "; stack: " + ShortStack(2));
                    return !refuse;
                }
                catch (Exception ex)
                {
                    Log.Error("CampaignGuard: DeleteSaveGames check failed", ex);
                    return true;
                }
            }
        }

        private static int _redirectLogs;
        private static int _lastRedirectLog;

        /// <summary>
        /// get_SaveGameFolder returns a redirected folder: log it (rate-limited, with a short stack) when the main menu or the
        /// campaign screen is up. Expected while a session game starts from the menu; anything else is the bug.
        /// </summary>
        public static void NoteRedirect(string folder)
        {
            try
            {
                ZXSystem system = ZXGame.get_Current()?.CurrentGameSystem;
                if (!(system is ZXSystem_StartScreen) && !(system is ZXSystem_CampaignDashboard)) return;
                int now = Environment.TickCount;
                if (_redirectLogs >= 50 || (_redirectLogs > 0 && unchecked(now - _lastRedirectLog) < 10000)) return;
                _lastRedirectLog = now;
                _redirectLogs++;
                Log.Info("CampaignGuard: save folder on " + system.GetType().Name + " is " + folder + " (session " + Net.Session.Current
                         + (Net.Session.IsHost ? ", host" : "") + (Net.Replay.Playing ? ", replay" : "") + "); stack: " + ShortStack(3));
            }
            catch { }
        }

        // ================= start: inventory, snapshot and recovery =================

        private enum SourceKind { Saves, All, CampaignOnly, Recovered, InventoryOnly }

        /// <summary>Recovery waiting for the game's code (CheckSaveGame) to be usable: run on the first start-screen frame.</summary>
        private static Action _pendingRecovery;

        /// <summary>Vanilla's save check, or null when the game's code can't run it yet.</summary>
        private static bool? Check(string file)
        {
            try { return ZXGame.CheckSaveGame(file); }
            catch (Exception ex) { Log.Info("CampaignGuard: the game's save check is not usable yet (" + ex.GetType().Name + ")"); return null; }
        }

        /// <summary>At mod start, after the config is read and before the main menu lists any save.</summary>
        public static void Run(Config config)
        {
            try
            {
                _autoRun = !string.IsNullOrWhiteSpace(config.AutoRun);
                bool test = config.TestSaveFolder;
                bool fake = !string.IsNullOrWhiteSpace(config.TestDocumentsFolder);
                if (Instance.Id > 1 && !test) WarnOtherProcesses();
                string docs = GameDocuments(config);
                string saves = Path.Combine(docs, "Saves");
                Log.Info("CampaignGuard: instance " + Instance.Id + (test ? " (test window)" : "") + ", the game's save folder is "
                         + Determinism.SaveRestorer.InstanceSavesFolder + (fake ? "; guard works on TestDocumentsFolder " + docs : ""));
                List<(string Label, string Path, SourceKind Kind)> folders = AllFolders(docs, saves, WinSavedGamesSaves(config));
                Inventory(folders);
                if (test && !fake) return; // test windows never touch the player's saves
                _mirrorFrom = saves; _mirrorTo = WinSavedGamesSaves(config); // the campaign cloud mirror (MirrorCampaigns)
                using (var gate = new Mutex(false, @"Local\TABMultiplayer_campaign_guard"))
                {
                    bool owned = false;
                    try
                    {
                        try { owned = gate.WaitOne(15000); } catch (AbandonedMutexException) { owned = true; }
                        if (!owned) { Log.Info("CampaignGuard: another game is checking the saves; skipped"); return; }
                        Snapshot(docs, saves);
                        // The recovery validates every file it puts back with the game's own check; CheckSaveGame catches its
                        // own errors, so a call on a file that does not exist tells whether the game's code can run it now.
                        if (Check(Path.Combine(saves, "TABMultiplayer-probe.zxsav")) != null) { Recover(docs, saves, folders); MirrorCampaigns(); }
                        else
                        {
                            Log.Info("CampaignGuard: recovery postponed to the first main-menu frame");
                            _pendingRecovery = () => RecoverLocked(docs, saves, AllFolders(docs, saves, WinSavedGamesSaves(config)));
                        }
                    }
                    finally { if (owned) gate.ReleaseMutex(); }
                }
            }
            catch (Exception ex)
            {
                Log.Error("CampaignGuard: failed", ex);
            }
        }

        private static void WarnOtherProcesses()
        {
            try
            {
                Process self = Process.GetCurrentProcess();
                var others = Process.GetProcessesByName(self.ProcessName).Where(p => p.Id != self.Id).Select(p => p.Id.ToString()).ToList();
                Log.Info("CampaignGuard: WARNING instance " + Instance.Id + " in normal play: another game process still runs (pid "
                         + (others.Count > 0 ? string.Join(", ", others) : "none found by name " + self.ProcessName)
                         + "). Saves stay in the plain Saves folder.");
            }
            catch (Exception ex) { Log.Error("CampaignGuard: could not list game processes", ex); }
        }

        /// <summary>Saves and every folder saves may have gone to, in a fixed order.</summary>
        private static List<(string Label, string Path, SourceKind Kind)> AllFolders(string docs, string saves, string winSaved)
        {
            var list = new List<(string, string, SourceKind)> { ("Saves", saves, SourceKind.Saves) };
            var tops = new List<(string Label, string Path, bool Tests)> { ("Saves", saves, false) };
            if (Directory.Exists(docs))
                foreach (string d in Directory.GetDirectories(docs, "Saves.*").OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    // Test windows' folders (Saves.tests[.iN]): inventory only, test saves never go into the real Saves.
                    bool tests = Path.GetFileName(d).StartsWith("Saves.tests", StringComparison.OrdinalIgnoreCase);
                    tops.Add((Path.GetFileName(d), d, tests));
                    list.Add((Path.GetFileName(d), d, tests ? SourceKind.InventoryOnly : SourceKind.All));
                }
            if (Directory.Exists(winSaved)) list.Add(("SavedGames-Saves", winSaved, SourceKind.All));
            foreach (var (label, path, tests) in tops)
                foreach (string sub in new[] { Net.Session.MultiplayerSaveFolderName, Net.Session.SessionSaveFolderName })
                {
                    string p = Path.Combine(path, sub);
                    if (Directory.Exists(p)) list.Add((label + "\\" + sub, p, tests ? SourceKind.InventoryOnly : SourceKind.CampaignOnly));
                }
            string recovered = Path.Combine(saves, RecoveredFolderName);
            if (Directory.Exists(recovered))
                foreach (string d in Directory.GetDirectories(recovered).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                    list.Add(("Saves\\" + RecoveredFolderName + "\\" + Path.GetFileName(d), d, SourceKind.Recovered));
            return list;
        }

        private static IEnumerable<FileInfo> SaveFiles(string folder) =>
            !Directory.Exists(folder) ? Enumerable.Empty<FileInfo>()
                : new DirectoryInfo(folder).GetFiles().Where(f => SaveExtensions.Contains(f.Extension.ToLowerInvariant()))
                    .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase);

        /// <summary>One block: every save, check and campaign file in every folder (name, size, last write).</summary>
        private static void Inventory(List<(string Label, string Path, SourceKind Kind)> folders)
        {
            var lines = new List<string>();
            foreach (var (label, path, _) in folders)
            {
                var files = SaveFiles(path).ToList();
                lines.Add("  " + label + " (" + path + "): " + (files.Count == 0 ? "no save files" : files.Count + " file(s)"));
                foreach (FileInfo f in files)
                    lines.Add("    " + f.Name + "  " + f.Length + " bytes  " + f.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"));
            }
            Log.Info("CampaignGuard: save inventory" + Environment.NewLine + string.Join(Environment.NewLine, lines));
        }

        /// <summary>Campaign id of a file: its name without extension, "~", "_Backup" or "_Crash".</summary>
        private static string BaseId(string file)
        {
            string n = Path.GetFileNameWithoutExtension(file);
            foreach (string s in new[] { "_Backup", "_Crash", "~" })
                if (n.EndsWith(s, StringComparison.OrdinalIgnoreCase)) return n.Substring(0, n.Length - s.Length);
            return n;
        }

        /// <summary>A multiplayer game's save: never copied into the single-player Saves folder.</summary>
        private static bool IsMultiplayerSave(string folder, string name)
        {
            string stem = Path.GetFileNameWithoutExtension(name);
            return stem.StartsWith("Co-op ", StringComparison.OrdinalIgnoreCase)
                   || File.Exists(Path.Combine(folder, stem + Settlements.Settlements.SidecarExtension))
                   || File.Exists(Path.Combine(folder, stem + Net.SavedGameInfo.Extension));
        }

        private static void Recover(string docs, string saves, List<(string Label, string Path, SourceKind Kind)> folders)
        {
            // Campaign ids anywhere: in multiplayer folders only campaign files are single-player files.
            var campaignIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (_, path, kind) in folders)
                if (kind != SourceKind.Recovered && kind != SourceKind.InventoryOnly)
                    foreach (FileInfo f in SaveFiles(path).Where(f => f.Extension.Equals(".zxcampaign", StringComparison.OrdinalIgnoreCase)))
                        campaignIds.Add(BaseId(f.Name));

            // Candidates: primary files (.zxsav, .zxcampaign) outside Saves that are single-player files.
            var candidates = new List<(string Name, string Label, string Folder, DateTime Time)>();
            foreach (var (label, path, kind) in folders)
            {
                if (kind != SourceKind.All && kind != SourceKind.CampaignOnly) continue; // not Saves itself, earlier recoveries or test folders
                foreach (FileInfo f in SaveFiles(path))
                {
                    bool campaign = f.Extension.Equals(".zxcampaign", StringComparison.OrdinalIgnoreCase);
                    if (!campaign && !f.Extension.Equals(".zxsav", StringComparison.OrdinalIgnoreCase)) continue; // .zxcheck goes with its file
                    if (IsMultiplayerSave(path, f.Name)) continue;
                    if (kind == SourceKind.CampaignOnly && !campaign && !campaignIds.Contains(BaseId(f.Name))) continue;
                    candidates.Add((f.Name, label, path, f.LastWriteTimeUtc));
                }
            }
            if (candidates.Count == 0) { Log.Info("CampaignGuard: nothing to recover"); return; }

            var restored = new List<string>();
            var kept = new List<string>();
            _backupDir = null;
            foreach (var group in candidates.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var copies = group.OrderByDescending(c => c.Time).ThenBy(c => c.Label, StringComparer.OrdinalIgnoreCase).ToList();
                string inSavesPath = Path.Combine(saves, copies[0].Name);
                if (!File.Exists(inSavesPath))
                {
                    // Only elsewhere: the newest copy goes back into Saves (same file name: the password derives from it).
                    string backup = BackupDir(docs, saves);
                    var c = copies[0];
                    switch (RestoreIntoSaves(c.Folder, c.Label, c.Name, saves, backup))
                    {
                        case Outcome.Restored:
                            restored.Add(Describe(c.Name) + " (from " + c.Label + ")");
                            break;
                        case Outcome.Kept:
                            kept.Add(Describe(c.Name) + " (from " + c.Label + ")");
                            break;
                    }
                    continue;
                }
                DateTime inSaves = File.GetLastWriteTimeUtc(inSavesPath);
                foreach (var c in copies)
                {
                    if (c.Time <= inSaves.AddSeconds(2)) continue; // not newer than the player's current file
                    string target = Path.Combine(saves, RecoveredFolderName, c.Label.Replace('\\', '-'));
                    if (File.Exists(Path.Combine(target, c.Name))) continue; // kept on an earlier start
                    BackupDir(docs, saves);
                    Directory.CreateDirectory(target);
                    if (CopyWithCheck(c.Folder, c.Name, target))
                    {
                        Log.Info("CampaignGuard: " + c.Name + " in " + c.Label + " (" + c.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                                 + ") is NEWER than the one in Saves (" + inSaves.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + "); Saves left as it is, copy kept in " + target);
                        kept.Add(Describe(c.Name) + " (from " + c.Label + ")");
                    }
                }
            }
            var lines = new List<string>();
            if (restored.Count > 0) lines.Add("TAB Multiplayer found missing files of yours in another folder and put them back into your Saves folder: " + Shorten(restored) + ".");
            if (kept.Count > 0)
                lines.Add("A newer copy of " + Shorten(kept) + " was found. Your current files were not changed; the newer copies are in "
                          + "Documents\\My Games\\They Are Billions\\Saves\\" + RecoveredFolderName + ".");
            if (lines.Count > 0)
            {
                _notice = string.Join("\n\n", lines);
                Log.Info("CampaignGuard: notice for the player: " + _notice.Replace("\n", " "));
            }
            else Log.Info("CampaignGuard: nothing to recover (" + candidates.Count + " candidate file(s) already in Saves)");
        }

        private static string Describe(string name)
        {
            string stem = Path.GetFileNameWithoutExtension(name);
            return name.EndsWith(".zxcampaign", StringComparison.OrdinalIgnoreCase) ? "campaign '" + stem.TrimEnd('~') + "'" + (stem.EndsWith("~") ? " (status)" : "")
                : "save '" + stem + "'";
        }

        private static string Shorten(List<string> items) =>
            items.Count <= 8 ? string.Join(", ", items) : string.Join(", ", items.Take(8)) + " and " + (items.Count - 8) + " more";

        /// <summary>Copies a file and its .zxcheck (never overwriting). True when the file itself was copied.</summary>
        private static bool CopyWithCheck(string from, string name, string to)
        {
            string dest = Path.Combine(to, name);
            if (File.Exists(dest)) { Log.Info("CampaignGuard: " + dest + " already exists; not overwritten"); return false; }
            try { File.Copy(Path.Combine(from, name), dest, overwrite: false); } // keeps the last write time (the game checks it)
            catch (Exception ex) { Log.Error("CampaignGuard: could not copy " + name + " from " + from + " to " + to, ex); return false; }
            string check = Path.ChangeExtension(name, ".zxcheck");
            if (File.Exists(Path.Combine(from, check)))
            {
                if (File.Exists(Path.Combine(to, check))) Log.Info("CampaignGuard: " + Path.Combine(to, check) + " already exists; not overwritten");
                else
                {
                    try { File.Copy(Path.Combine(from, check), Path.Combine(to, check), overwrite: false); }
                    catch (Exception ex) { Log.Error("CampaignGuard: could not copy " + check, ex); }
                }
            }
            return true;
        }

        private enum Outcome { Restored, Kept, None }

        /// <summary>
        /// Puts a file that Saves lacks back into Saves, validated with the game's own check (CheckSaveGame reads
        /// Path.ChangeExtension(file, ".zxcheck"), so X.zxsav and X.zxcampaign share X.zxcheck):
        ///  - Saves has no X.zxcheck: the source's is copied along.
        ///  - Saves has one that does not validate the file: when it validates the other file of that name that Saves already
        ///    had, it stays, and the recovered file goes to Saves\TABMultiplayer-recovered\&lt;source&gt; instead; otherwise it is
        ///    backed up and replaced by the source's, and put back if that one does not validate the file either.
        /// </summary>
        private static Outcome RestoreIntoSaves(string from, string label, string name, string saves, string backupDir)
        {
            string dest = Path.Combine(saves, name);
            string check = Path.ChangeExtension(name, ".zxcheck");
            string srcCheck = Path.Combine(from, check);
            string dstCheck = Path.Combine(saves, check);
            bool hadCheck = File.Exists(dstCheck);
            string sibling = Path.Combine(saves, Path.ChangeExtension(name,
                name.EndsWith(".zxsav", StringComparison.OrdinalIgnoreCase) ? ".zxcampaign" : ".zxsav"));
            bool checkInUse = hadCheck && File.Exists(sibling) && Check(sibling) == true;
            try { File.Copy(Path.Combine(from, name), dest, overwrite: false); } // keeps the last write time (the game checks it)
            catch (Exception ex) { Log.Error("CampaignGuard: could not copy " + name + " from " + from + " into Saves", ex); return Outcome.None; }
            try
            {
                if (!hadCheck && File.Exists(srcCheck)) File.Copy(srcCheck, dstCheck, overwrite: false);
                if (Check(dest) == true)
                {
                    Log.Info("CampaignGuard: RECOVERED " + name + " from " + label + " into Saves (the game's check: valid)");
                    return Outcome.Restored;
                }
                if (hadCheck && File.Exists(srcCheck))
                {
                    if (checkInUse)
                    {
                        // Saves' X.zxcheck belongs to the X file the player still has: it stays as it is.
                        File.Delete(dest); // only the copy made just now
                        string target = Path.Combine(saves, RecoveredFolderName, label.Replace('\\', '-'));
                        Directory.CreateDirectory(target);
                        bool copied = CopyWithCheck(from, name, target);
                        Log.Info("CampaignGuard: " + name + " from " + label + " needs a different " + check + " than the one of "
                                 + Path.GetFileName(sibling) + " in Saves; Saves left as it is" + (copied ? ", copy kept in " + target : ""));
                        return copied ? Outcome.Kept : Outcome.None;
                    }
                    byte[] original = File.ReadAllBytes(dstCheck);
                    DateTime originalTime = File.GetLastWriteTimeUtc(dstCheck);
                    Directory.CreateDirectory(backupDir);
                    string saved = Path.Combine(backupDir, check);
                    if (!File.Exists(saved)) File.Copy(dstCheck, saved, overwrite: false);
                    File.Copy(srcCheck, dstCheck, overwrite: true);
                    if (Check(dest) == true)
                    {
                        Log.Info("CampaignGuard: RECOVERED " + name + " from " + label + " into Saves with its own " + check
                                 + " (the old one, which validated nothing, is backed up in " + backupDir + ")");
                        return Outcome.Restored;
                    }
                    File.WriteAllBytes(dstCheck, original);
                    File.SetLastWriteTimeUtc(dstCheck, originalTime);
                }
            }
            catch (Exception ex) { Log.Error("CampaignGuard: check handling for " + name + " failed", ex); }
            Log.Info("CampaignGuard: RECOVERED but the game may call it invalid: " + dest + " (from " + label + ")");
            return Outcome.Restored;
        }

        private static string _backupDir;

        /// <summary>The backup folder of this recovery; made (with the campaign files of Saves) on the first change.</summary>
        private static string BackupDir(string docs, string saves) => _backupDir ?? (_backupDir = BackUp(docs, saves));

        private static void RecoverLocked(string docs, string saves, List<(string Label, string Path, SourceKind Kind)> folders)
        {
            using (var gate = new Mutex(false, @"Local\TABMultiplayer_campaign_guard"))
            {
                bool owned = false;
                try
                {
                    try { owned = gate.WaitOne(15000); } catch (AbandonedMutexException) { owned = true; }
                    if (!owned) { Log.Info("CampaignGuard: another game is checking the saves; skipped"); return; }
                    Recover(docs, saves, folders);
                    MirrorCampaigns();
                }
                finally { if (owned) gate.ReleaseMutex(); }
            }
        }

        /// <summary>Before a change: every campaign file of Saves with its companions into TABMultiplayer\campaign-backups\&lt;time&gt;.</summary>
        private static string BackUp(string docs, string saves)
        {
            string dir = Path.Combine(docs, "TABMultiplayer", "campaign-backups", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            int n = 0;
            if (Directory.Exists(saves))
                foreach (string id in Directory.GetFiles(saves, "*.zxcampaign").Select(BaseId).Distinct(StringComparer.OrdinalIgnoreCase))
                    foreach (string suffix in CompanionSuffixes)
                        foreach (string ext in SaveExtensions)
                        {
                            string file = Path.Combine(saves, id + suffix + ext);
                            if (!File.Exists(file)) continue;
                            Directory.CreateDirectory(dir);
                            string dest = Path.Combine(dir, Path.GetFileName(file));
                            if (!File.Exists(dest)) { File.Copy(file, dest, overwrite: false); n++; }
                        }
            Log.Info("CampaignGuard: backed up " + n + " campaign file(s) of Saves" + (n > 0 ? " into " + dir : ""));
            return dir;
        }

        /// <summary>
        /// Safety net: Saves' top-level save, check and campaign files into TABMultiplayer\save-backups\&lt;yyyyMMdd-HHmmss&gt;,
        /// only when something changed since the newest snapshot. Keeps the last 10; skipped above 300 MB.
        /// </summary>
        private static void Snapshot(string docs, string saves)
        {
            try
            {
                List<FileInfo> files = SaveFiles(saves).ToList();
                if (files.Count == 0) { Log.Info("CampaignGuard: snapshot skipped, Saves has no save files"); return; }
                long total = files.Sum(f => f.Length);
                if (total > MaxSnapshotBytes) { Log.Info("CampaignGuard: snapshot skipped, Saves holds " + total / (1024 * 1024) + " MB (limit 300 MB)"); return; }
                string root = Path.Combine(docs, "TABMultiplayer", "save-backups");
                List<DirectoryInfo> old = Directory.Exists(root)
                    ? new DirectoryInfo(root).GetDirectories().Where(d => IsSnapshotName(d.Name)).OrderByDescending(d => d.Name, StringComparer.Ordinal).ToList()
                    : new List<DirectoryInfo>();
                if (old.Count > 0 && Signature(SaveFiles(old[0].FullName)) == Signature(files))
                {
                    Log.Info("CampaignGuard: Saves unchanged since snapshot " + old[0].Name);
                    return;
                }
                string dir = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(dir);
                foreach (FileInfo f in files) f.CopyTo(Path.Combine(dir, f.Name), overwrite: true);
                Log.Info("CampaignGuard: snapshot of Saves (" + files.Count + " file(s), " + total / 1024 + " KB) in " + dir);
                foreach (DirectoryInfo d in old.Skip(KeepSnapshots - 1)) d.Delete(true);
            }
            catch (Exception ex) { Log.Error("CampaignGuard: snapshot failed", ex); }
        }

        private static bool IsSnapshotName(string n) =>
            n.Length == 15 && n[8] == '-' && n.Where((c, i) => i != 8).All(char.IsDigit);

        private static string Signature(IEnumerable<FileInfo> files) =>
            string.Join("|", files.Select(f => f.Name.ToLowerInvariant() + ":" + f.Length + ":" + f.LastWriteTimeUtc.Ticks));

        // ================= notice =================

        // ================= campaign cloud mirror =================

        private static string _mirrorFrom, _mirrorTo;
        private static readonly object MirrorGate = new object();

        /// <summary>
        /// The game writes campaigns (*.zxcampaign) to Documents\...\Saves, but its Steam Auto-Cloud rule for *.zxcampaign
        /// watches Saved Games\My Games\They Are Billions\Saves (root WinSavedGames), so campaigns never reach the cloud.
        /// Copies every top-level Saves\*.zxcampaign that is missing or newer there (same name, same timestamp). Only
        /// .zxcampaign files; never deletes; only the player's own Saves (off in test windows). Recovery restores from that
        /// folder when a campaign is missing in Saves, so this gives cross-PC recovery through Steam Cloud.
        /// </summary>
        public static void MirrorCampaigns()
        {
            string from = _mirrorFrom, to = _mirrorTo;
            if (from == null || to == null) return;
            lock (MirrorGate)
            {
                try
                {
                    if (!Directory.Exists(from)) return;
                    foreach (FileInfo f in new DirectoryInfo(from).GetFiles("*.zxcampaign").OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        if (!f.Extension.Equals(".zxcampaign", StringComparison.OrdinalIgnoreCase)) continue; // the pattern also matches longer extensions
                        string dest = Path.Combine(to, f.Name);
                        bool exists = File.Exists(dest);
                        if (exists && File.GetLastWriteTimeUtc(dest) >= f.LastWriteTimeUtc.AddSeconds(-2)) continue;
                        Directory.CreateDirectory(to);
                        f.CopyTo(dest, overwrite: true); // keeps the timestamp
                        Log.Info("CampaignGuard: campaign " + f.Name + " (" + f.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") + ") "
                                 + (exists ? "updated" : "copied") + " in " + to + " for Steam Cloud");
                    }
                }
                catch (Exception ex) { Log.Error("CampaignGuard: campaign cloud mirror failed", ex); }
            }
        }

        /// <summary>The campaign's state file (id.zxcampaign) was written.</summary>
        [HarmonyPatch(typeof(ZXCampaignState), nameof(ZXCampaignState.Save))]
        private static class CampaignSavePatch
        {
            [HarmonyPostfix]
            private static void Postfix() => MirrorCampaigns();
        }

        /// <summary>The campaign's status file (id~.zxcampaign) was written.</summary>
        [HarmonyPatch(typeof(ZXGame), nameof(ZXGame.WriteSaveGameFile))]
        private static class CampaignBasePatch
        {
            [HarmonyPostfix]
            private static void Postfix(string fileName)
            {
                if (fileName != null && fileName.EndsWith(".zxcampaign", StringComparison.OrdinalIgnoreCase)) MirrorCampaigns();
            }
        }

        /// <summary>A recovery postponed at mod start (the game's save check was not usable yet) runs now, once.</summary>

        private static void RunPendingRecovery()
        {
            Action pending = _pendingRecovery;
            if (pending == null) return;
            _pendingRecovery = null;
            if (Check(Path.Combine(Determinism.SaveRestorer.SavesFolder, "TABMultiplayer-probe.zxsav")) == null)
                Log.Info("CampaignGuard: the game's save check is still not usable; recovering without it");
            try { pending(); }
            catch (Exception ex) { Log.Error("CampaignGuard: postponed recovery failed", ex); }
        }

        /// <summary>
        /// Before the main menu lists the saves and campaigns (it reads them while it loads). Also a cheap mirror check: the
        /// game may inline WriteSaveGameFile, so its postfix can miss a campaign status write.
        /// </summary>
        [HarmonyPatch(typeof(ZXSystem_StartScreen), nameof(ZXSystem_StartScreen.OnLoad))]
        private static class StartScreenPatch
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                RunPendingRecovery();
                MirrorCampaigns();
            }
        }

        /// <summary>Back on the campaign dashboard (after a mission): mirror the campaign files.</summary>
        [HarmonyPatch(typeof(ZXSystem_CampaignDashboard), nameof(ZXSystem_CampaignDashboard.OnLoad))]
        private static class DashboardPatch
        {
            [HarmonyPostfix]
            private static void Postfix() => MirrorCampaigns();
        }

        /// <summary>Main thread, every frame: once the main menu is up, tell the player what was recovered (once).</summary>
        public static void Frame()
        {
            RunPendingRecovery();
            if (_notice == null || _noticeShown) return;
            try
            {
                ZXGame zx = ZXGame.get_Current();
                if (!(zx?.CurrentGameSystem is ZXSystem_StartScreen) || zx.ChangingScene || zx.IsLoading) return;
                _noticeShown = true;
                if (_autoRun) { Log.Info("CampaignGuard: notice not shown (AutoRun)"); return; }
                ZX.GUI.ZXMessageBox.ShowOK("TAB Multiplayer: saves recovered", _notice, null);
                Log.Info("CampaignGuard: notice shown");
            }
            catch (Exception ex) { Log.Error("CampaignGuard: could not show the notice", ex); }
        }
    }
}
