using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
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
    /// Determinism fuzz test (to-do phase E, "bots"): with ini TestBotEveryMs > 0, every window gives random orders the
    /// way a player does, through the game's own UI calls (selection, right click, command + target), so InputCapture
    /// sends them through lockstep exactly like real input. The random choices are local (not seeded): they are input.
    /// Actions: move (right click), attack-move, stop/hold/chase, train, cancel a queued order, build next to the
    /// Command Center, repair all, rally point. Every action is logged as "Bot: ...".
    /// </summary>
    internal static class TestBot
    {
        public static int EveryMs;
        public static long Actions;

        private static readonly Stopwatch Timer = Stopwatch.StartNew();
        private static Random _random;

        public static void Reset(int everyMs)
        {
            EveryMs = everyMs;
            Actions = 0;
            _random = new Random(Environment.TickCount ^ (Instance.Id * 7919));
            Timer.Restart();
            if (everyMs > 0) Log.Info("TestBot: a random order every " + everyMs + " ms");
        }

        [HarmonyPatch(typeof(DXGame), "SetCamera")]
        private static class FramePatch
        {
            [HarmonyPrefix] // before the logic tick starts (it runs next to the drawing)
            private static void Postfix()
            {
                if (EveryMs <= 0 || Timer.ElapsedMilliseconds < EveryMs) return;
                if (!Net.Lockstep.Active || !DeterminismTest.LevelReady || DeterministicClock.Ticks < 90 || DeterministicClock.HeadlessFrame || DeterministicClock.PendingFrame) return;
                ZXSystem_GameLevel level = ZXSystem_GameLevel.get_Current();
                if (level == null || DXVision.GUI.DXModalScreen.IsInModal || DXGame.Current.Paused) return;
                Timer.Restart();
                try { Act(level); }
                catch (Exception ex) { Log.Error("TestBot: action failed", ex); }
                finally
                {
                    level._CurrentCommand = null;
                    level._CurrentTarget.Clear();
                }
            }
        }

        private static List<ZXEntity> Own(Func<ZXEntity, bool> filter) =>
            DXGame.Current.Entities.OfType<ZXEntity>()
                .Where(e => e != null && !e.Disposed && e.Team == ZXTeamType.Player && e.get_CSelectable() != null && Mine(e) && filter(e))
                .OrderBy(e => e.ID).ToList();

        /// <summary>Phase C: a bot gives orders to its own settlement (a "cheating" test window may pick anything).</summary>
        private static bool Mine(ZXEntity e)
        {
            if (!Settlements.Settlements.Active || Settlements.Settlements.TestSelectAny) return true;
            return Settlements.Settlements.OwnerOf(e) == Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
        }

        /// <summary>The bot's Command Center: its own settlement's (the first one without settlements).</summary>
        private static ZXEntity OwnCommandCenter() =>
            DXGame.Current.EntitiesOfType(typeof(CommandCenter)).OfType<ZXEntity>().Where(Mine).OrderBy(e => e.ID).FirstOrDefault()
            ?? DXGame.Current.EntitiesOfType(typeof(CommandCenter)).FirstOrDefault() as ZXEntity;

        private static ZXCommand Available(ZXEntity e, Func<ZXCommand, bool> filter) =>
            e.get_CCommandable()?.AvailableCommands?.Where(c => c != null && filter(c)).OrderBy(c => c.ID).ToList() is List<ZXCommand> list && list.Count > 0
                ? list[_random.Next(list.Count)] : null;

        private static void Select(IEnumerable<ZXEntity> entities)
        {
            CSelectable.UnSelectAll();
            foreach (ZXEntity e in entities) e.get_CSelectable().Selected = true;
        }

        private static List<ZXEntity> SomeUnits()
        {
            List<ZXEntity> units = Own(e => e is Unit && e.get_CCommandable() != null);
            int n = Math.Min(units.Count, 1 + _random.Next(6));
            return units.OrderBy(_ => _random.Next()).Take(n).OrderBy(e => e.ID).ToList();
        }

        private static PointF Near(PointF p, float radius) =>
            new PointF(p.X + (float)(_random.NextDouble() * 2 - 1) * radius, p.Y + (float)(_random.NextDouble() * 2 - 1) * radius);

        private static PointF Home()
        {
            DXEntity cc = OwnCommandCenter();
            return cc?.Position ?? new PointF(DXLevel.Current.NCells / 2f, DXLevel.Current.NCells / 2f);
        }

        /// <summary>True while the bot gives an order "with Shift held" (InputCapture records it).</summary>
        public static bool Shift;
        public static bool ShiftOrders;

        private static void Act(ZXSystem_GameLevel level)
        {
            int roll = _random.Next(100);
            // Test (ini TestBotShift): half of the orders as if Shift were held (waypoints; see SimKeys).
            Shift = ShiftOrders && _random.Next(2) == 0;
            string what;
            if (roll < 30) what = Move(level);
            else if (roll < 42) what = TargetCommand(level, c => c is Attack || c.GetType().Name.EndsWith("Attack") || c is Patrol, "attack/patrol");
            else if (roll < 56) what = NoTargetCommand(level); // more Chase/Stop/Hold (2026-12-03: "Chase sometimes desyncs")
            else if (roll < 65) what = Train(level);
            else if (roll < 70) what = CancelQueued(level);
            else if (roll < 80) what = BuildNearHome(level);
            else if (roll < 83) what = Research(level);
            else if (roll < 86) what = UpgradeBuilding(level); // 2026-12-03: "upgrading a building sometimes desyncs"
            else if (roll < 88) what = AssignGroup(level); // local only, as players do (2026-12-03: Chase read the control groups)
            else if (roll < 94) what = RallyPoint(level);
            else { level.RepairAll(); what = "repair all"; }
            Shift = false;
            Actions++;
            Log.Info("Bot: " + what + " (tick " + DeterministicClock.Ticks + ")");
        }

        private static string Move(ZXSystem_GameLevel level)
        {
            List<ZXEntity> units = SomeUnits();
            if (units.Count == 0) return "move: no units";
            Select(units);
            PointF to = Near(Home(), 14f);
            level._MouseWorldPosition = to;
            level._MouseEntity = null;
            level._CurrentCommand = null;
            level._OWorld_MouseRightDown(null);
            return "move " + units.Count + " unit(s) to " + to;
        }

        private static string TargetCommand(ZXSystem_GameLevel level, Func<ZXCommand, bool> which, string name)
        {
            List<ZXEntity> units = SomeUnits();
            if (units.Count == 0) return name + ": no units";
            ZXCommand cmd = Available(units[0], which);
            if (cmd == null) return name + ": no such command";
            Select(units);
            PointF to = Near(Home(), 16f);
            level._CurrentCommand = cmd;
            level._WasCurrentCommandActivated = false;
            level._CurrentTarget.Clear();
            level._CurrentTarget.Position = to;
            level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: false);
            return cmd.GetType().Name + " with " + units.Count + " unit(s) to " + to;
        }

        private static string NoTargetCommand(ZXSystem_GameLevel level)
        {
            List<ZXEntity> units = SomeUnits();
            if (units.Count == 0) return "command: no units";
            ZXCommand cmd = Available(units[0], c => c is Stop || c is Hold || c is Chase || c is SetTargetPriorityCommand);
            if (cmd == null) return "command: none available";
            Select(units);
            level._CurrentCommand = cmd;
            level._WasCurrentCommandActivated = false;
            level._CurrentTarget.Clear();
            level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: false);
            return cmd.GetType().Name + " with " + units.Count + " unit(s)";
        }

        private static string Train(ZXSystem_GameLevel level)
        {
            List<ZXEntity> buildings = Own(e => Available(e, c => c is Train) != null);
            if (buildings.Count == 0) return "train: no building";
            ZXEntity b = buildings[_random.Next(buildings.Count)];
            ZXCommand cmd = Available(b, c => c is Train);
            Select(new[] { b });
            level._CurrentCommand = cmd;
            level._WasCurrentCommandActivated = false;
            level._CurrentTarget.Clear();
            level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: false);
            return "train " + cmd.GetName(b) + " at " + b.Template?.Name;
        }

        /// <summary>Phase C step 5: research something the own buildings offer (if the settlement can pay).</summary>
        private static string Research(ZXSystem_GameLevel level)
        {
            List<ZXEntity> buildings = Own(e => Available(e, c => c is Technology) != null);
            if (buildings.Count == 0) return "research: nothing offered";
            ZXEntity b = buildings[_random.Next(buildings.Count)];
            ZXCommand cmd = Available(b, c => c is Technology);
            Select(new[] { b });
            level._CurrentCommand = cmd;
            level._WasCurrentCommandActivated = false;
            level._CurrentTarget.Clear();
            level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: false);
            return "research " + cmd.GetType().Name + " at " + b.Template?.Name;
        }

        /// <summary>Put some units under a control group key (Ctrl+1..8): local UI state, never an order.</summary>
        private static string AssignGroup(ZXSystem_GameLevel level)
        {
            List<ZXEntity> units = SomeUnits();
            if (units.Count == 0) return "group: no units";
            Select(units);
            int n = _random.Next(8);
            level.AssingSelectionGroup(n);
            return "control group " + (n + 1) + " = " + units.Count + " unit(s) (local)";
        }

        /// <summary>Upgrade one of the own buildings (tent to cottage and the like), as a player clicks the upgrade button.</summary>
        private static string UpgradeBuilding(ZXSystem_GameLevel level)
        {
            List<ZXEntity> buildings = Own(e => Available(e, c => c is Upgrade && c.IsEnabledFor(e)) != null);
            if (buildings.Count == 0) return "upgrade: nothing to upgrade";
            ZXEntity b = buildings[_random.Next(buildings.Count)];
            ZXCommand cmd = Available(b, c => c is Upgrade && c.IsEnabledFor(b));
            Select(new[] { b });
            level._CurrentCommand = cmd;
            level._WasCurrentCommandActivated = false;
            level._CurrentTarget.Clear();
            level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: false);
            return "upgrade " + b.Template?.Name + " (" + cmd.GetName(b) + ")";
        }

        private static string CancelQueued(ZXSystem_GameLevel level)
        {
            List<ZXEntity> busy = Own(e => (e.get_CCommandable()?.OrdersQueued?.Count ?? 0) > 0);
            if (busy.Count == 0) return "cancel: no queue";
            ZXEntity b = busy[_random.Next(busy.Count)];
            Select(new[] { b });
            level.UpdateCommands();
            DXObject icon = level._OGridCommandsQueue[1, 0]?.Object;
            var handler = icon == null ? null : AccessTools.Field(typeof(DXObject), "MouseLeftDown").GetValue(icon) as Action<DXObject>;
            if (handler == null) return "cancel: no queue icon";
            handler(icon);
            return "cancel queued order 1 at " + b.Template?.Name;
        }

        private static string BuildNearHome(ZXSystem_GameLevel level)
        {
            ZXEntity cc = OwnCommandCenter();
            if (cc == null) return "build: no Command Center";
            ZXCommand cmd = Available(cc, c => c is Build);
            if (!(cmd is Build build)) return "build: nothing to build";
            int size = Math.Max(1, Math.Max(build.TargetSize, build.Entity?.CellSize.Width ?? 0));
            Point home = cc.Cell;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                var area = new Rectangle(home.X + _random.Next(-12, 13), home.Y + _random.Next(-12, 13), size, size);
                if (!DXWorldGrid.IsCellAreaAvailable(1, area)) continue;
                Select(new[] { cc });
                level._CurrentCommand = cmd;
                level._WasCurrentCommandActivated = false;
                level._CurrentTarget.Clear();
                level._CurrentTarget.set_CellArea(area);
                level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: false);
                return "build " + cmd.GetName(cc) + " at " + area;
            }
            return "build: no free place for " + cmd.GetName(cc);
        }

        private static string RallyPoint(ZXSystem_GameLevel level)
        {
            List<ZXEntity> buildings = Own(e => Available(e, c => c is SetRallyPoint) != null);
            if (buildings.Count == 0) return "rally: no building";
            ZXEntity b = buildings[_random.Next(buildings.Count)];
            ZXCommand cmd = Available(b, c => c is SetRallyPoint);
            Select(new[] { b });
            PointF to = Near(Home(), 10f);
            level._CurrentCommand = cmd;
            level._WasCurrentCommandActivated = false;
            level._CurrentTarget.Clear();
            level._CurrentTarget.Position = to;
            level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: false);
            return "rally point of " + b.Template?.Name + " to " + to;
        }
    }
}
