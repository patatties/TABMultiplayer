using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DXVision;
using HarmonyLib;
using ZX;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// Canary single-player saves (test hooks for tools\test-programme.ps1; user, 2026-12-05: "a way to add a single-player save
    /// before we run big test programmes, so we know when single-player saves are affected").
    ///  - CanarySave (run-tests.ps1 -Actions "..:1:CanarySave-zz-canary-sp"): the file canarysave[.iN].trigger makes this window's
    ///    running single-player game save itself under that name, the way the game saves (ZXGame.SaveGame). A save can't be
    ///    renamed (its password derives from its file name), so the game itself must write the canary.
    ///  - Main menu: when canary-names.txt exists in the mod's data folder (one save name per line; a line ending in
    ///    .zxcampaign names a campaign file), every time the main menu is up the window logs whether the game's own save list
    ///    shows each canary: "Canary: main menu lists zz-canary-sp: yes|no (...)".
    /// UI and files only: nothing here touches the simulation of a session game.
    /// </summary>
    internal static class CanaryCheck
    {
        public const string NamesFile = "canary-names.txt";
        private static readonly Stopwatch Poll = Stopwatch.StartNew();
        private static readonly Stopwatch MenuIdle = new Stopwatch();
        private static bool _menuChecked;

        [HarmonyPatch(typeof(DXGame), "SetCamera")]
        private static class FramePatch
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                if (Poll.ElapsedMilliseconds < 500) return;
                Poll.Restart();
                try
                {
                    SaveFrame();
                    MenuFrame();
                }
                catch (Exception ex) { Log.Error("Canary: frame failed", ex); }
            }
        }

        private static void SaveFrame()
        {
            string trigger = Path.Combine(ModEntry.DataPath, "canarysave" + Instance.FileSuffix + ".trigger");
            if (!File.Exists(trigger)) return;
            ZXGame zx = ZXGame.get_Current();
            if (!(zx?.CurrentGameSystem is ZXSystem_GameLevel) || zx.ChangingScene || zx.IsLoading || ZXGameState.get_Current() == null) return;
            if (Determinism.DeterministicClock.PendingFrame) return; // never next to a running tick
            string name = "";
            try { name = File.ReadAllText(trigger).Trim(); } catch { }
            File.Delete(trigger);
            if (name.Length == 0) name = "zz-canary-sp";
            if (Net.Lockstep.Active || Net.Session.Current != Net.Session.Phase.Idle || Net.Replay.Playing)
            {
                Log.Info("Canary: FAIL, CanarySave needs a single-player game (lockstep " + Net.Lockstep.Active + ", session " + Net.Session.Current + ")");
                return;
            }
            Log.Info("Canary: saving this single-player game as '" + name + "' at tick " + Determinism.DeterministicClock.Ticks);
            DXGame.Current.InvokeOnFinishFrame(() =>
            {
                try
                {
                    ZXGame.get_Current().SaveGame(name, null, withWaitWindow: false, readGameState: true);
                    string file = Path.Combine(ZXGame.get_SaveGameFolder(), name + ".zxsav");
                    Log.Info("Canary: saved single-player save " + file + " (exists " + File.Exists(file) + ", the game's check: "
                             + (ZXGame.CheckSaveGame(file) ? "valid" : "INVALID") + ")");
                }
                catch (Exception ex) { Log.Error("Canary: FAIL, saving '" + name + "' failed", ex); }
            });
        }

        private static void MenuFrame()
        {
            ZXGame zx = ZXGame.get_Current();
            bool menu = zx?.CurrentGameSystem is ZXSystem_StartScreen && !zx.ChangingScene && !zx.IsLoading;
            if (!menu) { MenuIdle.Reset(); _menuChecked = false; return; }
            if (!MenuIdle.IsRunning) MenuIdle.Start();
            if (_menuChecked || MenuIdle.Elapsed.TotalSeconds < 1.5) return;
            _menuChecked = true;
            string namesFile = Path.Combine(ModEntry.DataPath, NamesFile);
            if (!File.Exists(namesFile)) return;
            string[] names = File.ReadAllLines(namesFile).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#")).ToArray();
            string plain = SharedGameFiles.SaveFolderPatch.PlainFolder();
            string folder = ZXGame.get_SaveGameFolder();
            var listed = ZXSystem_StartScreen._SaveInfos ?? new System.Collections.Generic.List<ZXGameStateInfo>();
            string from = Net.Session.MenuListedFolder ?? folder;
            foreach (string name in names)
            {
                if (name.EndsWith(".zxcampaign", StringComparison.OrdinalIgnoreCase))
                {
                    string id = Path.GetFileNameWithoutExtension(name);
                    bool inList = false;
                    try { inList = ZXCampaignState.GetSavedCampaignIDs().Any(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase)); } catch { }
                    Log.Info("Canary: campaign files list " + name + ": " + (inList ? "yes" : "no") + " (on disk in " + plain + ": "
                             + (File.Exists(Path.Combine(plain, name)) ? "yes" : "no") + ", the game's save folder " + folder + ")");
                    continue;
                }
                string file = name.EndsWith(".zxsav", StringComparison.OrdinalIgnoreCase) ? name : name + ".zxsav";
                bool shown = listed.Any(i => i?.FileName != null && string.Equals(i.FileName, file, StringComparison.OrdinalIgnoreCase));
                string path = Path.Combine(plain, file);
                bool onDisk = File.Exists(path);
                bool valid = false;
                try { valid = onDisk && ZXGame.CheckSaveGame(path); } catch { }
                Log.Info("Canary: main menu lists " + Path.GetFileNameWithoutExtension(file) + ": " + (shown ? "yes" : "no") + " (on disk in " + plain + ": "
                         + (onDisk ? "yes" : "no") + ", the game's check: " + (valid ? "valid" : "invalid") + "; the menu listed " + listed.Count
                         + " save(s) from " + from + ", session " + Net.Session.Current + ")");
            }
        }
    }
}
