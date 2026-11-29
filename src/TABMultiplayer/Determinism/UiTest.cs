using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Commands;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Test hook (run-tests.ps1 -Actions "..:N:UiTest"): the file uitest[.iN].trigger in the mod folder runs a check of
    /// the local command UI in a lockstep session, the way a player uses it (2026-11-29: after clicking Chase, Target
    /// priority or Train the UI stayed in "select a target" mode and right click no longer gave orders).
    ///  A/B. command button without a target (Chase, SetTargetPriorityNearest): targeting mode must end right away;
    ///  C.   a command waiting for a target, then right click: must cancel right away;
    ///  D.   60 frames later (the commands went through lockstep): still no command left waiting.
    /// Results: "UiTest: PASS ..." (INFO) or "UiTest: FAIL ..." (ERROR, reported by run-tests.ps1).
    /// </summary>
    internal static class UiTest
    {
        private static readonly Stopwatch Poll = Stopwatch.StartNew();
        private static int _checkInFrames = -1;

        [HarmonyPatch(typeof(DXGame), "SetCamera")]
        private static class FramePatch
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                try { Frame(); }
                catch (Exception ex) { Log.Error("UiTest: FAIL with an exception", ex); }
            }
        }

        private static void Frame()
        {
            if (_checkInFrames > 0 && --_checkInFrames == 0)
            {
                var level = ZXSystem_GameLevel.get_Current();
                Check("D after lockstep applied the commands: no command waiting", level?._CurrentCommand == null,
                    "current command " + level?._CurrentCommand?.GetType().Name);
            }
            if (Poll.ElapsedMilliseconds < 250 || !Net.Lockstep.Active || DeterministicClock.Ticks <= 0) return;
            Poll.Restart();
            string path = Path.Combine(ModEntry.Mod.ModPath, "uitest" + Instance.FileSuffix + ".trigger");
            if (!File.Exists(path)) return;
            File.Delete(path);
            Run();
        }

        private static void Check(string what, bool ok, string detail)
        {
            if (ok) Log.Info("UiTest: PASS " + what);
            else Log.Error("UiTest: FAIL " + what + " (" + detail + ")");
        }

        private static ZXCommand Available(ZXEntity e, Type type) =>
            e.get_CCommandable()?.AvailableCommands?.FirstOrDefault(c => c != null && type.IsInstanceOfType(c));

        private static void Run()
        {
            var level = ZXSystem_GameLevel.get_Current();
            if (level == null) { Log.Error("UiTest: FAIL no level"); return; }

            List<ZXEntity> units = DXGame.Current.Entities.OfType<ZXEntity>()
                .Where(e => !e.Disposed && e.Team == ZXTeamType.Player && Available(e, typeof(Chase)) != null)
                .OrderBy(e => e.ID).Take(5).ToList();
            if (units.Count == 0) { Log.Error("UiTest: FAIL no player unit with Chase found"); return; }
            Log.Info("UiTest: running with " + units.Count + " " + units[0].Template?.Name + " unit(s)");

            void Select()
            {
                CSelectable.UnSelectAll();
                foreach (ZXEntity u in units) u.get_CSelectable().Selected = true;
            }

            // A/B: what _CommandsManager_OnOptionActivated does for a button whose command needs no target.
            foreach (Type type in new[] { typeof(Chase), typeof(SetTargetPriorityNearest) })
            {
                ZXCommand cmd = Available(units[0], type);
                if (cmd == null) { Log.Info("UiTest: skip " + type.Name + " (not available on these units)"); continue; }
                Select();
                level._CurrentCommand = cmd;
                level._WasCurrentCommandActivated = false;
                if (cmd.TargetType == ZXTypeOfCommandTarget.None)
                {
                    level._CurrentTarget.Clear();
                    level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: true);
                }
                Check(type.Name + " button: targeting mode ends at once", level._CurrentCommand == null,
                    "still waiting with " + level._CurrentCommand?.GetType().Name + ", target type " + cmd.TargetType);
            }

            // C: a command that waits for a target, then right click = cancel.
            ZXCommand attack = Available(units[0], typeof(Attack)) ?? Available(units[0], typeof(Travel));
            if (attack != null)
            {
                Select();
                level._CurrentCommand = attack;
                level._WasCurrentCommandActivated = false;
                level._OWorld_MouseRightDown(null);
                Check("right click cancels a waiting " + attack.GetType().Name, level._CurrentCommand == null,
                    "still waiting with " + level._CurrentCommand?.GetType().Name);
            }
            else Log.Info("UiTest: skip right click test (no Attack/Travel command)");

            _checkInFrames = 60;
        }
    }
}
