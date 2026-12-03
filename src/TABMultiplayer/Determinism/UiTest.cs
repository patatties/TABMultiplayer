using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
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
            QueueFrame();
            GiftFrame();
            if (Poll.ElapsedMilliseconds < 250 || !Net.Lockstep.Active || DeterministicClock.Ticks <= 0) return;
            Poll.Restart();
            string giftPath = Path.Combine(ModEntry.Mod.ModPath, "gifttest" + Instance.FileSuffix + ".trigger");
            if (File.Exists(giftPath)) { File.Delete(giftPath); GiftStart(); }
            string queuePath = Path.Combine(ModEntry.Mod.ModPath, "queuetest" + Instance.FileSuffix + ".trigger");
            if (File.Exists(queuePath))
            {
                File.Delete(queuePath);
                QueueStart();
            }
            // run-tests.ps1 -Actions "N:2:Freeze": this window's main thread hangs 75 s while its network threads keep
            // answering, like a frozen game. The host must drop it (Lockstep: StuckDropSec) instead of waiting forever.
            string freezePath = Path.Combine(ModEntry.Mod.ModPath, "freeze" + Instance.FileSuffix + ".trigger");
            if (File.Exists(freezePath))
            {
                File.Delete(freezePath);
                Log.Info("UiTest: freezing the main thread for 75 s (test)");
                System.Threading.Thread.Sleep(75000);
                Log.Info("UiTest: freeze over");
            }
            string path = Path.Combine(ModEntry.Mod.ModPath, "uitest" + Instance.FileSuffix + ".trigger");
            if (!File.Exists(path)) return;
            File.Delete(path);
            Run();
        }

        // ---------------- QueueTest ----------------
        // run-tests.ps1 -Actions "N:1:QueueTest": the order queue icons of a building's command panel cancel training
        // straight from the UI (2026-11-29 desync). Train 3 soldiers through lockstep, then click queue icon 1 through
        // the game's own MouseLeftDown handler; the cancel must wait for lockstep, then shorten the queue by one.

        private static ZXEntity _queueBuilding;
        private static int _queueStep, _queueFrames, _queueBefore;

        private static int QueueLength(ZXEntity e)
        {
            CCommandable c = e?.get_CCommandable();
            if (c == null) return -1;
            return (c.get_Command() is Train ? 1 : 0) + (c.OrdersQueued?.Count ?? 0);
        }

        private static void QueueStart()
        {
            var level = ZXSystem_GameLevel.get_Current();
            _queueBuilding = DXGame.Current.Entities.OfType<ZXEntity>()
                .Where(e => !e.Disposed && e.Team == ZXTeamType.Player && Available(e, typeof(Train)) != null)
                .OrderBy(e => e.ID).FirstOrDefault();
            if (level == null || _queueBuilding == null) { Log.Error("UiTest: FAIL queue test: no building that trains"); return; }
            ZXCommand train = Available(_queueBuilding, typeof(Train));
            Log.Info("UiTest: queue test with " + _queueBuilding.Template?.Name + " " + _queueBuilding.ID + ", " + train.GetName(_queueBuilding) + ", queue " + QueueLength(_queueBuilding));
            for (int i = 0; i < 3; i++)
            {
                CSelectable.UnSelectAll();
                _queueBuilding.get_CSelectable().Selected = true;
                level._CurrentCommand = train;
                level._WasCurrentCommandActivated = false;
                level._CurrentTarget.Clear();
                level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: true);
            }
            CSelectable.UnSelectAll();
            _queueBuilding.get_CSelectable().Selected = true;
            _queueStep = 1;
            _queueFrames = 60;
        }

        private static void QueueFrame()
        {
            if (_queueStep == 0 || --_queueFrames > 0) return;
            var level = ZXSystem_GameLevel.get_Current();
            if (_queueStep == 1)
            {
                _queueBefore = QueueLength(_queueBuilding);
                if (_queueBefore < 2) { Log.Error("UiTest: FAIL queue test: the 3 train orders gave a queue of " + _queueBefore); _queueStep = 0; return; }
                CSelectable.UnSelectAll();
                _queueBuilding.get_CSelectable().Selected = true;
                level.UpdateCommands();
                DXObject icon = level._OGridCommandsQueue[1, 0].Object;
                var handler = AccessTools.Field(typeof(DXObject), "MouseLeftDown").GetValue(icon) as Action<DXObject>;
                if (handler == null) { Log.Error("UiTest: FAIL queue test: queue icon 1 has no click handler"); _queueStep = 0; return; }
                handler(icon); // a left click on queue icon 1 = cancel the first queued order
                Check("queue icon click is not applied locally before lockstep", QueueLength(_queueBuilding) == _queueBefore,
                    "queue " + _queueBefore + " -> " + QueueLength(_queueBuilding) + " at once");
                _queueStep = 2;
                _queueFrames = 60;
                return;
            }
            Check("queue icon click cancels one order through lockstep", QueueLength(_queueBuilding) == _queueBefore - 1,
                "queue " + _queueBefore + " -> " + QueueLength(_queueBuilding));
            _queueStep = 0;
        }

        // ---------------- GiftTest ----------------
        // run-tests.ps1 -Actions "N:1:GiftTest" (one player): a mayor's gift (a Quarry) placed during the pause (user,
        // 2026-12-02: the gift could not be placed; no ghost of a building placed while paused). Gives the Command Center a
        // free Quarry, pauses, places it through its bonus button the way a click does, checks the ghost and that nothing is
        // built yet, unpauses, and checks that the Quarry stands and the gift is used.

        private static int _giftStep, _giftFrames, _giftQuarriesBefore;
        private static Point _giftCell;

        private static int Quarries() => DXGame.Current.Entities.OfType<ZXEntity>().Count(e => !e.Disposed && e.Template?.ID == EntityTemplates.Buildings.get_Quarry().ID);

        private static void GiftStart()
        {
            var level = ZXSystem_GameLevel.get_Current();
            var cc = DXGame.Current.Entities.OfType<ZX.Entities.CommandCenter>().Where(e => !e.Disposed && e.Team == ZXTeamType.Player).OrderBy(e => e.ID).FirstOrDefault();
            if (level == null || cc == null) { Log.Error("UiTest: FAIL gift test: no Command Center"); return; }
            // One player only: the gift is given on this PC alone, and in a session the game cannot be paused this way.
            if (Net.Lockstep.Active && !Net.Lockstep.PeerGone) { Log.Error("UiTest: SKIP gift test: it needs a one-player game (AutoSessionPlayers=1)"); return; }
            DXEntityTemplate quarry = EntityTemplates.Buildings.get_Quarry();
            ZXLevelState.get_Current().AddBonusEntity(quarry, 1); // as a mayor does (test window, one player)
            _giftQuarriesBefore = Quarries();
            Net.PauseVote.SetPausedDirect(DXGame.Current, true);
            CSelectable.UnSelectAll();
            cc.get_CSelectable().Selected = true;
            level.UpdateCommands();
            var slot = cc.get_CCommandable()?.AvailableCommands?.OfType<ZX.Commands.EntityBonusCreation>().FirstOrDefault(b => b.EntityTemplate?.ID == quarry.ID);
            if (slot == null) { Log.Error("UiTest: FAIL gift test: the Command Center offers no Quarry gift"); return; }
            // A cell where the game's own placement cursor says the Quarry fits, spiralling out from the Command Center.
            bool found = false;
            for (int r = 4; r < 30 && !found; r++)
                for (int dx = -r; dx <= r && !found; dx++)
                    for (int dy = -r; dy <= r && !found; dy++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dy) != r) continue;
                        var cell = new Point(cc.Cell.X + dx, cc.Cell.Y + dy);
                        level._OCellAreaCursor.Show(slot.Entity, cell);
                        if (level._OCellAreaCursor.IsValid) { _giftCell = cell; found = true; }
                    }
            if (!found) { Log.Error("UiTest: FAIL gift test: no free cell for the Quarry"); return; }
            level._CurrentCommand = slot;
            level._WasCurrentCommandActivated = false;
            level._MouseCell = _giftCell;
            level._MouseWorldPosition = DXWorldGrid.PointFromCell_Center(_giftCell);
            level._CurrentTarget.Clear();
            level._CurrentTarget.set_CellArea(Rectangle.Truncate(level._OCellAreaCursor.Area));
            level._OCellAreaCursor.Hide();
            Log.Info("UiTest: gift test places the Quarry gift at " + _giftCell + " while paused");
            level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: true);
            _giftStep = 1;
            _giftFrames = 60;
        }

        private static void GiftFrame()
        {
            if (_giftStep == 0 || --_giftFrames > 0) return;
            if (_giftStep == 1)
            {
                Check("gift: a ghost shows while paused", UI.PendingBuildGhosts.Count > 0, "ghosts " + UI.PendingBuildGhosts.Count);
                Check("gift: nothing is built while paused", Quarries() == _giftQuarriesBefore, "quarries " + _giftQuarriesBefore + " -> " + Quarries());
                Net.PauseVote.SetPausedDirect(DXGame.Current, false);
                _giftStep = 2;
                _giftFrames = 120;
                return;
            }
            Check("gift: the Quarry stands after unpausing", Quarries() == _giftQuarriesBefore + 1, "quarries " + _giftQuarriesBefore + " -> " + Quarries());
            Check("gift: the gift is used", ZXLevelState.get_Current().GetBonusEntityCount(EntityTemplates.Buildings.get_Quarry()) == 0, "still offered");
            Check("gift: the ghost is gone", UI.PendingBuildGhosts.Count == 0, "ghosts " + UI.PendingBuildGhosts.Count);
            _giftStep = 0;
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
