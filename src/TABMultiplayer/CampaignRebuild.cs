using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DXVision.GUI;
using ZX;

namespace TABMultiplayer
{
    /// <summary>
    /// A campaign whose campaign map file is missing, brought back the way the game itself writes it (2026-12-05).
    ///
    /// How the game (1.0.14.29) keeps a campaign: the campaign state (ZXCampaignState: research points, missions, hero) is
    /// part of the game state (ZXGameState.CampaignState) inside &lt;id&gt;.zxsav, whose "Info" section carries ID and IDCampaign.
    /// On the campaign map, SaveGame(&lt;id&gt;) writes &lt;id&gt;.zxsav and also &lt;id&gt;~.zxcampaign, a full save of the campaign map
    /// (ZXGame.SaveGame: "ZXCampaign.Current != null &amp;&amp; ZXMission.Current == null" -> WriteSaveGameFile(GetCampaignBaseFileName)).
    /// LoadGameSaved falls back to &lt;id&gt;~.zxcampaign when the mission save does not load. &lt;id&gt;.zxcampaign (ZXCampaignState.Save,
    /// "Campaign"/"Info") has no caller in this game version: an old version's file.
    ///
    /// Rebuilding the map file without loading the save would mean deserializing a whole game state (level, entities)
    /// outside the game's own load path and writing it with the game's global state swapped: not safe. So, with one
    /// click from the player: load &lt;id&gt;.zxsav with the game's own LoadGameSaved; on a mission, resign it exactly like the
    /// game's Resign (EndGameCampaign(won: false), the game's own end-of-mission window, then ShowCampaignDashboard(save:
    /// true)); on the campaign map, SaveGame(&lt;id&gt;) as the map itself does before every mission. That writes &lt;id&gt;.zxsav and
    /// &lt;id&gt;~.zxcampaign. Never without the click (ini CampaignRebuild=yes only for tests), once per campaign id.
    /// </summary>
    internal static class CampaignRebuild
    {
        private enum Step { Idle, Asking, Loading, Resigning, Saving, Done }

        private static string _mode = "off";
        private static bool _checked;
        private static Step _step = Step.Idle;
        private static string _id, _file;
        private static readonly Stopwatch Elapsed = new Stopwatch();
        private static readonly Stopwatch Stable = new Stopwatch();

        public static void Configure(Config config)
        {
            string mode = config.CampaignRebuild;
            if (string.IsNullOrEmpty(mode))
                mode = config.TestSaveFolder || !string.IsNullOrWhiteSpace(config.AutoRun) ? "off" : "ask";
            if (mode != "ask" && mode != "off" && mode != "yes") { Log.Info("CampaignRebuild: unknown mode '" + mode + "', off"); mode = "off"; }
            _mode = mode;
            Log.Info("CampaignRebuild: " + mode);
        }

        private static string StatePath() =>
            Path.Combine(ModEntry.DataPath, "campaign-rebuild" + (Determinism.SaveRestorer.UseTestFolder ? ".tests" + Instance.FileSuffix : "") + ".txt");

        private static HashSet<string> Handled()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(StatePath()))
                    foreach (string line in File.ReadAllLines(StatePath())) set.Add(line.Split('|')[0]);
            }
            catch (Exception ex) { Log.Error("CampaignRebuild: could not read " + StatePath(), ex); }
            return set;
        }

        private static void MarkHandled(string id, string what)
        {
            try { File.AppendAllText(StatePath(), id + "|" + what + "|" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine); }
            catch (Exception ex) { Log.Error("CampaignRebuild: could not write " + StatePath(), ex); }
        }

        private static bool MenuIdle(ZXGame zx) => zx?.CurrentGameSystem is ZXSystem_StartScreen && !zx.ChangingScene && !zx.IsLoading;

        /// <summary>Main thread, every frame (Session.Frame).</summary>
        public static void Frame()
        {
            if (_mode == "off" || _step == Step.Done) return;
            try
            {
                ZXGame zx = ZXGame.get_Current();
                if (_step == Step.Idle)
                {
                    if (_checked || !MenuIdle(zx) || CampaignGuard.NoticePending) return;
                    if (Net.Session.Current != Net.Session.Phase.Idle || Net.Replay.Playing || Net.Replay.Wanted) return;
                    _checked = true;
                    Find(zx);
                    return;
                }
                if (_step == Step.Asking) return;
                Follow(zx);
            }
            catch (Exception ex)
            {
                Log.Error("CampaignRebuild: failed in step " + _step, ex);
                _step = Step.Done;
            }
        }

        /// <summary>Strict: a campaign's own save (&lt;id&gt;.zxsav, Info.IDCampaign set, valid by the game's check) without &lt;id&gt;~.zxcampaign.</summary>
        private static void Find(ZXGame zx)
        {
            string folder = ZXGame.get_SaveGameFolder();
            HashSet<string> handled = Handled();
            var found = new List<ZXGameStateInfo>();
            foreach (ZXGameStateInfo info in zx.GetSaveGameInfos() ?? new List<ZXGameStateInfo>())
            {
                if (info == null || string.IsNullOrEmpty(info.IDCampaign) || string.IsNullOrEmpty(info.ID) || string.IsNullOrEmpty(info.FileName)) continue;
                if (!string.Equals(Path.GetFileNameWithoutExtension(info.FileName), info.ID, StringComparison.OrdinalIgnoreCase)) continue; // not _Backup/_Crash
                string mapFile = Path.Combine(folder, info.ID + "~.zxcampaign");
                if (File.Exists(mapFile)) continue; // the campaign map file is there: nothing to do
                string save = Path.Combine(folder, info.FileName);
                if (!ZXGame.CheckSaveGame(save)) { Log.Info("CampaignRebuild: " + info.FileName + " has no campaign map file but fails the game's check; left alone"); continue; }
                if (handled.Contains(info.ID)) { Log.Info("CampaignRebuild: campaign '" + info.ID + "' has no campaign map file; handled before, not asked again"); continue; }
                found.Add(info);
            }
            if (found.Count == 0) { Log.Info("CampaignRebuild: every campaign save has its campaign map file"); return; }
            ZXGameStateInfo pick = found.OrderBy(i => i.ID, StringComparer.OrdinalIgnoreCase).First();
            _id = pick.ID;
            _file = Path.Combine(folder, pick.FileName);
            bool mission = !string.IsNullOrEmpty(pick.IDCurrentMission);
            Log.Info("CampaignRebuild: campaign '" + _id + "' (" + pick.IDCampaign + ") has no campaign map file " + _id + "~.zxcampaign; its save "
                     + pick.FileName + " is " + (mission ? "inside mission " + pick.IDCurrentMission : "on the campaign map") + (found.Count > 1 ? "; " + (found.Count - 1) + " more next start" : ""));
            string text = "TAB Multiplayer found your campaign '" + _id + "' without its campaign map file.\n\n"
                + (mission
                    ? "Your last campaign save is inside a mission. Restore now loads that save and resigns the mission, as Resign in the game menu does (the mission counts as lost and can be played again), and brings you back to your campaign map with your research points."
                    : "Restore now loads your last campaign save (it is on the campaign map) and saves it once, so the campaign map file is written again. Nothing else changes.")
                + "\n\nA copy of your save is kept in Documents\\My Games\\They Are Billions\\TABMultiplayer\\campaign-backups.";
            if (_mode == "yes") { Log.Info("CampaignRebuild: CampaignRebuild=yes, no question"); Start(); return; }
            _step = Step.Asking;
            ZX.GUI.ZXMessageBox.AskYesNo("TAB Multiplayer: restore campaign map?", text,
                () => { Log.Info("CampaignRebuild: the player chose Restore"); Start(); },
                () => { Log.Info("CampaignRebuild: the player chose No; not asked again for '" + _id + "'"); MarkHandled(_id, "declined"); _step = Step.Done; });
        }

        private static void Start()
        {
            MarkHandled(_id, "restore"); // before anything: a failure never loops
            try
            {
                // The campaign's files, as they are now.
                string dir = Path.Combine(Path.GetDirectoryName(Determinism.SaveRestorer.SavesFolder), "TABMultiplayer", "campaign-backups",
                    DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(dir);
                string folder = Path.GetDirectoryName(_file);
                foreach (string suffix in new[] { "", "~", "_Backup", "_Crash" })
                    foreach (string ext in new[] { ".zxsav", ".zxcheck", ".zxcampaign" })
                    {
                        string f = Path.Combine(folder, _id + suffix + ext);
                        if (File.Exists(f) && !File.Exists(Path.Combine(dir, Path.GetFileName(f)))) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
                    }
                Log.Info("CampaignRebuild: backed up the files of '" + _id + "' into " + dir);
            }
            catch (Exception ex)
            {
                Log.Error("CampaignRebuild: backup failed; not restoring", ex);
                _step = Step.Done;
                return;
            }
            _step = Step.Loading;
            Elapsed.Restart();
            Stable.Reset();
            Log.Info("CampaignRebuild: loading " + _file + " with the game's LoadGameSaved");
            DXModalScreen.CloseAll();
            ZXGame.get_Current().LoadGameSaved(_file);
        }

        private static void Follow(ZXGame zx)
        {
            if (zx == null) return;
            bool busy = zx.IsLoading || zx.ChangingScene;
            if (busy) { Stable.Reset(); }
            else if (!Stable.IsRunning) Stable.Start();
            double limit = _step == Step.Resigning ? 900 : 180; // resigning waits for the player's click on the end-of-mission window
            if (Elapsed.Elapsed.TotalSeconds > limit) { Log.Info("CampaignRebuild: gave up in step " + _step + " after " + (int)limit + " s"); _step = Step.Done; return; }
            if (busy || Stable.Elapsed.TotalSeconds < 1.5) return;
            ZXSystem system = zx.CurrentGameSystem;
            switch (_step)
            {
                case Step.Loading:
                    if (system is ZXSystem_GameLevel level && ZXLevelState.get_Current() != null)
                    {
                        Log.Info("CampaignRebuild: the mission is loaded; resigning it (EndGameCampaign(won: false), the game's own path)");
                        _step = Step.Resigning;
                        Elapsed.Restart();
                        level.EndGameCampaign(won: false, doAnimation: false);
                    }
                    else if (system is ZXSystem_CampaignDashboard) SaveMap();
                    else if (system is ZXSystem_StartScreen && Elapsed.Elapsed.TotalSeconds > 15)
                    {
                        Log.Info("CampaignRebuild: the save did not load (back on the main menu); nothing changed");
                        _step = Step.Done;
                    }
                    break;
                case Step.Resigning:
                    if (system is ZXSystem_CampaignDashboard) SaveMap();
                    break;
                case Step.Saving:
                    if (Elapsed.Elapsed.TotalSeconds < 3) return;
                    string map = Path.Combine(Path.GetDirectoryName(_file), _id + "~.zxcampaign");
                    Log.Info("CampaignRebuild: " + (File.Exists(map) ? "DONE, " + map + " written by the game" : "FAILED, " + map + " still missing"));
                    _step = Step.Done;
                    break;
            }
        }

        /// <summary>On the campaign map: the game's own save there (as before every mission) writes the map file.</summary>
        private static void SaveMap()
        {
            string map = Path.Combine(Path.GetDirectoryName(_file), _id + "~.zxcampaign");
            _step = Step.Saving;
            Elapsed.Restart();
            if (File.Exists(map)) { Log.Info("CampaignRebuild: on the campaign map; " + map + " is there already"); return; }
            Log.Info("CampaignRebuild: on the campaign map; saving '" + ZXGameState.get_Current()?.Name + "' as the map does before a mission");
            ZXGame.get_Current().SaveGame(ZXGameState.get_Current().Name, null, withWaitWindow: false, readGameState: false);
        }
    }
}
