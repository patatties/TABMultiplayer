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
using ZX.GUI;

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
            ProbeFrame();
            QueueFrame();
            BuildMenuFrame();
            EnergyAreaFrame();
            EnergyOverlayFrame();
            GiftFrame();
            WallFrame();
            MercFrame();
            RemoteGhostFrame();
            if (Poll.ElapsedMilliseconds < 250 || !Net.Lockstep.Active || DeterministicClock.Ticks <= 0) return;
            Poll.Restart();
            string ghostPath = Path.Combine(ModEntry.DataPath, "remoteghosttest" + Instance.FileSuffix + ".trigger");
            if (File.Exists(ghostPath)) { string mode = File.ReadAllText(ghostPath).Trim(); File.Delete(ghostPath); RemoteGhostPlace(mode); }
            string ghostCheckPath = Path.Combine(ModEntry.DataPath, "remoteghostcheck" + Instance.FileSuffix + ".trigger");
            if (File.Exists(ghostCheckPath)) { string expect = File.ReadAllText(ghostCheckPath).Trim(); File.Delete(ghostCheckPath); RemoteGhostCheckStart(expect); }
            string buildMenuPath = Path.Combine(ModEntry.DataPath, "buildmenutest" + Instance.FileSuffix + ".trigger");
            if (File.Exists(buildMenuPath)) { File.Delete(buildMenuPath); _buildMenuStep = 1; }
            string energyAreaPath = Path.Combine(ModEntry.DataPath, "energyareatest" + Instance.FileSuffix + ".trigger");
            if (File.Exists(energyAreaPath)) { File.Delete(energyAreaPath); _energyStep = 1; }
            string energyOverlayPath = Path.Combine(ModEntry.DataPath, "energyoverlaytest" + Instance.FileSuffix + ".trigger");
            if (File.Exists(energyOverlayPath)) { File.Delete(energyOverlayPath); _overlayFrames = 1; }
            string giftPath = Path.Combine(ModEntry.DataPath, "gifttest" + Instance.FileSuffix + ".trigger");
            if (File.Exists(giftPath)) { File.Delete(giftPath); GiftStart(); }
            string wallPath = Path.Combine(ModEntry.DataPath, "walltest" + Instance.FileSuffix + ".trigger");
            if (File.Exists(wallPath)) { File.Delete(wallPath); WallStart(); }
            string mercPath = Path.Combine(ModEntry.DataPath, "merctest" + Instance.FileSuffix + ".trigger");
            if (File.Exists(mercPath)) { File.Delete(mercPath); MercStart(); }
            string groupPath = Path.Combine(ModEntry.DataPath, "groupchasetest" + Instance.FileSuffix + ".trigger");
            if (File.Exists(groupPath)) { File.Delete(groupPath); GroupChaseStart(); }
            string armyPath = Path.Combine(ModEntry.DataPath, "armytest" + Instance.FileSuffix + ".trigger");
            if (File.Exists(armyPath)) { File.Delete(armyPath); ArmyTest(); }
            string queuePath = Path.Combine(ModEntry.DataPath, "queuetest" + Instance.FileSuffix + ".trigger");
            if (File.Exists(queuePath))
            {
                File.Delete(queuePath);
                QueueStart();
            }
            // run-tests.ps1 -Actions "N:2:Freeze": this window's main thread hangs 75 s while its network threads keep
            // answering, like a frozen game. The host must drop it (Lockstep: StuckDropSec) instead of waiting forever.
            string freezePath = Path.Combine(ModEntry.DataPath, "freeze" + Instance.FileSuffix + ".trigger");
            if (File.Exists(freezePath))
            {
                File.Delete(freezePath);
                Log.Info("UiTest: freezing the main thread for 75 s (test)");
                System.Threading.Thread.Sleep(75000);
                Log.Info("UiTest: freeze over");
            }
            string path = Path.Combine(ModEntry.DataPath, "uitest" + Instance.FileSuffix + ".trigger");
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

        // ---------------- BuildMenuTest ----------------
        // run-tests.ps1 -Actions "N:2:BuildMenuTest" (a settlement game): the build menu of the window's own settlement, the
        // way a player uses it (user, 2026-12-04: player 2's build tiles vanished on mouse over, and player 2 could not
        // place buildings at his Command Center). Selects through the game's Command Center button, opens the first build
        // category with its click handler, then for ~3 s hovers the build tiles every frame and counts frames in which a
        // tile lost its picture or the category closed; last, looks for a cell next to the own Command Center where the
        // game's placement cursor accepts the first building. All as local input (own settlement loaded).

        private static int _buildMenuStep, _buildMenuFrames, _buildMenuBad, _buildMenuHovered;
        private static string _buildMenuBadDetail;

        private static ZXControlCommand[] Buttons(ZXSystem_GameLevel level)
        {
            var list = new List<ZXControlCommand>();
            for (int x = 0; x < 5; x++) for (int y = 0; y < 3; y++) list.Add(level._CommandsControl[x, y]);
            return list.ToArray();
        }

        private static void BuildMenuFrame()
        {
            if (_buildMenuStep == 0) return;
            var level = ZXSystem_GameLevel.get_Current();
            if (level == null) { _buildMenuStep = 0; return; }
            int own = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            bool ran = Settlements.Economy.RunAsLocalInput(() =>
            {
                if (_buildMenuStep == 1)
                {
                    CSelectable.UnSelectAll();
                    level.SelectCommandCenter(); // the game's own Command Center button and hotkey
                    level.UpdateCommands();
                    ZXEntity sel = CSelectable.get_CurrentEntitySelected();
                    Check("BuildMenu: the Command Center button selects the own Command Center (settlement " + own + ")",
                        sel is CommandCenter && Settlements.Settlements.OwnerOf(sel) == own,
                        "selected " + sel?.GetType().Name + " of settlement " + (sel == null ? 0 : Settlements.Settlements.OwnerOf(sel)));
                    ZXControlCommand category = Buttons(level).FirstOrDefault(b => b.Visible && b.Tag is ZXCommandCategory);
                    Check("BuildMenu: build categories shown", category != null,
                        "visible buttons: " + string.Join(", ", Buttons(level).Where(b => b.Visible).Select(b => b.Tag?.GetType().Name ?? b.Text))
                        + "; level CC " + level._CurrentCommandCenter?.ID + " selected " + sel?.ID + " IsCommandCenterSelected " + level.get_IsCommandCenterSelected()
                        + " view-only " + Settlements.Settlements.ViewOnly?.ID + " category " + level._SelectedCommandCategory + " being built " + (sel as CommandCenter)?.IsBeingBuilt
                        + " commands " + (sel?.get_CCommandable()?.AvailableCommands?.Count ?? -1)
                        + " visible-for " + (sel?.get_CCommandable()?.AvailableCommands?.Count(c => c.IsVisibleFor(sel)) ?? -1)
                        + " all selected " + CSelectable.AllSelected.Count + " panel visible " + level._CommandsControl.ScnObject.Visible);
                    if (category == null) { BuildMenuPlacement(level, own); _buildMenuStep = 0; return; }
                    level._CommandsManager_OnOptionActivated(category); // a click on the category
                    var builds = Buttons(level).Where(b => b.Visible && b.Tag is Build).ToList();
                    Check("BuildMenu: category " + category.Tag + " shows buildings", builds.Count > 0, "none visible");
                    if (builds.Count == 0) { _buildMenuStep = 0; return; }
                    _buildMenuFrames = 0; _buildMenuBad = 0; _buildMenuHovered = 0; _buildMenuBadDetail = null;
                    _buildMenuStep = 2;
                    return;
                }
                // Step 2: every frame the mouse enters and leaves each build tile, as moving over the menu does.
                var tiles = Buttons(level).Where(b => b.Visible && b.Tag is Build).ToList();
                foreach (ZXControlCommand t in tiles)
                {
                    level._CommandsControl.ScnObject_MouseEnter(t.ScnObject);
                    _buildMenuHovered++;
                    if (t._OImage == null || !t._OImage.Visible || t._OImage.Image == null)
                    {
                        _buildMenuBad++;
                        _buildMenuBadDetail = _buildMenuBadDetail ?? ("frame " + _buildMenuFrames + ": " + ((Build)t.Tag).Entity?.GetType().Name + " lost its picture, selected "
                                                + CSelectable.get_CurrentEntitySelected()?.GetType().Name);
                    }
                    level._CommandsControl.ScnObject_MouseLeave(t.ScnObject);
                }
                if (tiles.Count == 0)
                {
                    _buildMenuBad++;
                    _buildMenuBadDetail = _buildMenuBadDetail ?? ("frame " + _buildMenuFrames + ": no build tiles left (category " + level._SelectedCommandCategory + ", selected "
                                            + CSelectable.get_CurrentEntitySelected()?.GetType().Name + ")");
                }
                if (++_buildMenuFrames < 90) return;
                Check("BuildMenu: build tiles stay while hovered (" + _buildMenuFrames + " frames, " + _buildMenuHovered + " hovers)", _buildMenuBad == 0,
                    _buildMenuBad + " bad: " + _buildMenuBadDetail);
                BuildMenuPlacement(level, own);
                _buildMenuStep = 0;
            });
            if (!ran) return; // a tick runs next to this frame: next frame
        }

        private static void BuildMenuPlacement(ZXSystem_GameLevel level, int own)
        {
            CommandCenter cc = DXGame.Current.Entities.OfType<CommandCenter>().Where(e => !e.Disposed && Settlements.Settlements.OwnerOf(e) == own).OrderBy(e => e.ID).FirstOrDefault();
            Build build = Buttons(level).Select(b => b.Tag).OfType<Build>().FirstOrDefault()
                          ?? cc?.get_CCommandable()?.AvailableCommands?.OfType<Build>().FirstOrDefault(b => b.Entity is Building);
            if (cc == null || build == null) { Check("BuildMenu: placement next to the own Command Center", false, "no Command Center or no building"); return; }
            int valid = 0, tried = 0;
            Point first = Point.Empty;
            for (int r = 4; r < 14; r++)
                for (int dx = -r; dx <= r; dx++)
                    for (int dy = -r; dy <= r; dy++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dy) != r) continue;
                        var cell = new Point(cc.Cell.X + dx, cc.Cell.Y + dy);
                        tried++;
                        level._OCellAreaCursor.Show(build.Entity, cell);
                        if (level._OCellAreaCursor.IsValid) { if (valid == 0) first = cell; valid++; }
                    }
            level._OCellAreaCursor.Hide();
            Check("BuildMenu: " + build.Entity?.GetType().Name + " can be placed next to the own Command Center", valid > 0,
                "0 of " + tried + " cells valid around " + cc.Cell + ": " + ZXEntity.MessageForCannotBuildInCurrentCell);
            if (valid > 0) Log.Info("UiTest: BuildMenu: " + valid + " of " + tried + " cells valid around the own Command Center " + cc.Cell + ", first " + first);
            // The same cell through the game's own per-frame cursor (user, 2026-12-05: the host's cursor said "no energy").
            if (valid > 0) QueueProbe("BuildMenu: G", build, first, true, null, cc);
        }

        // ---------------- EnergyOverlayTest ----------------
        // run-tests.ps1 -Actions "N:1:EnergyOverlayTest,N+3:1:Shot" (co-op or versus, a new map): for ~8 s this window is in
        // build mode (as after a click on a build tile; no order is given) with the camera between the own and another
        // settlement's Command Center. The game then shows the own energy area, and UI.EnergyOverlays must show the other
        // settlements' areas in their colour; once build mode ends, they must be hidden again. Display only.

        private static int _overlayFrames;
        private static Build _overlayBuild;
        private static Point _overlayCamera;
        private static int _overlayWidth;

        private static void EnergyOverlayFrame()
        {
            if (_overlayFrames <= 0) return;
            var level = ZXSystem_GameLevel.get_Current();
            if (level == null) { _overlayFrames = 0; return; }
            if (_overlayFrames == 1)
            {
                int own = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
                List<CommandCenter> ccs = DXGame.Current.Entities.OfType<CommandCenter>().Where(e => !e.Disposed && e.Team == ZXTeamType.Player).OrderBy(e => e.ID).ToList();
                CommandCenter ownCc = ccs.FirstOrDefault(e => Settlements.Settlements.OwnerOf(e) == own);
                CommandCenter otherCc = ccs.FirstOrDefault(e => Settlements.Settlements.OwnerOf(e) > 0 && Settlements.Settlements.OwnerOf(e) != own);
                if (!Settlements.Settlements.Active || ownCc == null || otherCc == null)
                {
                    Log.Error("UiTest: FAIL energy overlay test: needs a game with two settlements (own CC " + ownCc?.Cell + ", other CC " + otherCc?.Cell + ")");
                    _overlayFrames = 0;
                    return;
                }
                CSelectable.UnSelectAll();
                ownCc.get_CSelectable().Selected = true;
                level.UpdateCommands();
                _overlayBuild = ownCc.get_CCommandable()?.AvailableCommands?.OfType<Build>()
                    .Where(b => b.Entity is Building && !(b.Entity is CommandCenter) && b.Entity.get_Params().BuildingTarget == ZXBuildingTargetType.EmptyArea)
                    .OrderBy(b => b.ID).FirstOrDefault();
                if (_overlayBuild == null) { Log.Error("UiTest: FAIL energy overlay test: the Command Center offers no building"); _overlayFrames = 0; return; }
                _overlayCamera = new Point((ownCc.Cell.X + otherCc.Cell.X) / 2, (ownCc.Cell.Y + otherCc.Cell.Y) / 2);
                int d = Math.Max(Math.Abs(ownCc.Cell.X - otherCc.Cell.X), Math.Abs(ownCc.Cell.Y - otherCc.Cell.Y));
                _overlayWidth = Math.Max(40, d * 2);
                Log.Info("UiTest: energy overlay test: build mode with " + _overlayBuild.Entity.GetType().Name + ", camera at " + _overlayCamera + " width " + _overlayWidth
                         + " (own CC " + ownCc.Cell + ", other CC " + otherCc.Cell + ")");
            }
            _overlayFrames++;
            if (_overlayFrames <= 480)
            {
                if (!ReferenceEquals(level._CurrentCommand, _overlayBuild))
                {
                    level._CurrentCommand = _overlayBuild; // as a click on the build tile
                    level._WasCurrentCommandActivated = false;
                }
                level.CenterCameraAtCell(_overlayCamera, _overlayWidth);
                if (_overlayFrames == 120)
                {
                    string what = UI.EnergyOverlays.Describe();
                    bool gameShows = level._OMapEnergy != null && level._OMapEnergy.Visible;
                    Check("EnergyOverlay: in build mode the game shows the own area (" + gameShows + ") and the other settlements' areas in their colour (" + what + ")",
                        gameShows && UI.EnergyOverlays.VisibleCount >= 1 && what.Contains(" shown ") && !what.Contains(" shown 0 cells"), what);
                    Log.Info("UiTest: energy overlay test: screenshot now");
                }
                return;
            }
            if (_overlayFrames == 481)
            {
                level._CurrentCommand = null;
                level.CancelSelectingTarget();
                CSelectable.UnSelectAll();
                return;
            }
            if (_overlayFrames >= 541)
            {
                _overlayFrames = 0;
                Check("EnergyOverlay: after build mode the other settlements' areas are hidden again", UI.EnergyOverlays.VisibleCount == 0, UI.EnergyOverlays.Describe());
            }
        }

        // ---------------- EnergyAreaTest ----------------
        // run-tests.ps1 -Actions "N:2:EnergyAreaTest" (co-op or versus with 2 settlements, a new map): energy areas are
        // exclusive (Settlements.EnergyAreas, user 2026-12-04). As local input with the own settlement loaded, this window
        //  A. finds a cell near its own Command Center where the placement cursor accepts an ordinary building;
        //  B. finds a cell inside another settlement's powered area where the cursor refuses that building with the
        //     "another settlement's energy area" reason;
        //  C. finds a cell outside that area where the cursor refuses an energy building (EnergyTransferRadius > 0) because
        //     its area would overlap ("would overlap" reason);
        //  D. checks that the cursor accepts that energy building somewhere near its own Command Center;
        // then gives the orders A, B and C through lockstep past the cursor (as a racing or cheating client would), and
        // ~4 s of running game later checks that the tick refused B and C (EnergyAreas counters, nothing stands there)
        // and built A.

        private static int _energyStep, _energyFrames;
        private static long _energyInAreaBefore, _energyOverlapBefore;
        private static Type _energyPlainType, _energyPowerType;
        private static Point _energyA, _energyB, _energyC;
        private static bool _energyHaveA, _energyHaveB, _energyHaveC;
        private static int _energyRecordsBefore;
        private static int[] _energyStockBefore;

        private static void EnergyAreaFrame()
        {
            if (_energyStep == 0) return;
            if (_energyStep == 3) // the real cursor probes (E, F) first, then the orders
            {
                if (ProbesBusy) return;
                _energyStep = 4;
            }
            if (_energyStep == 4)
            {
                Settlements.Economy.RunAsLocalInput(EnergyAreaOrders); // false: a tick runs next to this frame, next frame
                return;
            }
            if (_energyStep == 1)
            {
                if (!Settlements.Economy.RunAsLocalInput(EnergyAreaStart)) return; // a tick runs next to this frame: next frame
                return;
            }
            if (_energyStep == 5)
            {
                Settlements.Economy.RunAsLocalInput(EnergyDestroyOrder); // false: a tick runs next to this frame, next frame
                return;
            }
            if (DXGame.Current?.Paused == true || --_energyFrames > 0) return;
            if (_energyStep == 6) { _energyStep = 0; EnergyDestroyCheck(); return; }
            if (_energyStep == 7) { _energyStep = 5; return; } // G: wait for the other settlement's building, then again
            _energyStep = 5; // then G: a build order over the other settlement's building
            _energyDestroyTries = 0;
            long inArea = Settlements.EnergyAreas.RefusedInArea - _energyInAreaBefore, overlap = Settlements.EnergyAreas.RefusedOverlap - _energyOverlapBefore;
            if (_energyHaveB)
            {
                Check("EnergyArea: the tick refused the building order inside another settlement's energy area", inArea >= 1, "refused in area " + inArea);
                Check("EnergyArea: nothing stands at B " + _energyB, BuildingsAt(_energyPlainType, _energyB) == 0, BuildingsAt(_energyPlainType, _energyB) + " building(s)");
            }
            if (_energyHaveC)
            {
                Check("EnergyArea: the tick refused the energy building whose area would overlap", overlap >= 1, "refused overlap " + overlap);
                Check("EnergyArea: nothing stands at C " + _energyC, BuildingsAt(_energyPowerType, _energyC) == 0, BuildingsAt(_energyPowerType, _energyC) + " building(s)");
            }
            if (_energyHaveA)
                Check("EnergyArea: the building in the own area (A " + _energyA + ") stands", BuildingsAt(_energyPlainType, _energyA) == 1, BuildingsAt(_energyPlainType, _energyA) + " building(s)");
            EnergyRefundCheck();
        }

        private static int[] SettlementStock(int s) => new[]
        {
            Settlements.Economy.Value(s, "_Wood"), Settlements.Economy.Value(s, "_Stone"), Settlements.Economy.Value(s, "_Iron"),
            Settlements.Economy.Value(s, "_Oil"), Settlements.Economy.Value(s, "_Gold"),
        };

        /// <summary>
        /// A refused build order is refunded (Determinism.BuildRefund): of this window's orders (its settlement, the test's
        /// building types) every refused one must be refunded and cost nothing net (the stock right before and right after
        /// its Execute, so no income counts), every built one costs exactly its price, and the sum is the price of what stands.
        /// </summary>
        private static void EnergyRefundCheck()
        {
            int own = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            List<BuildRefund.Record> mine = BuildRefund.RecordsFrom(_energyRecordsBefore)
                .Where(r => r.Settlement == own && (r.Type == _energyPlainType || r.Type == _energyPowerType)).ToList();
            int[] Cost(Type t) { ZXResourcesCost c = ZXResourcesCost.FromEntityType(t); return new[] { c.Wood, c.Stone, c.Iron, c.Oil, c.Gold }; }
            string Show(int[] v) => BuildRefund.Amounts(v[0], v[1], v[2], v[3], v[4]);
            foreach (BuildRefund.Record r in mine)
                Log.Info("UiTest: energy area test: order " + r.Type.Name + " tick " + r.Tick + (r.Built ? " built" : " refused") + (r.Refunded ? ", refunded" : "") + ", net charge " + Show(r.Net));
            int expectRefused = (_energyHaveB ? 1 : 0) + (_energyHaveC ? 1 : 0), expectBuilt = _energyHaveA ? 1 : 0;
            Check("EnergyArea: refund: " + (expectRefused + expectBuilt) + " build orders of settlement " + own + " applied", mine.Count == expectRefused + expectBuilt, mine.Count + " applied");
            List<BuildRefund.Record> refused = mine.Where(r => !r.Built).ToList(), built = mine.Where(r => r.Built).ToList();
            Check("EnergyArea: refund: every refused order (" + expectRefused + ") was refunded", refused.Count == expectRefused && refused.All(r => r.Refunded),
                refused.Count + " refused, " + refused.Count(r => r.Refunded) + " refunded");
            Check("EnergyArea: refund: a refused order costs nothing net", refused.All(r => r.Net.All(v => v == 0)),
                string.Join("; ", refused.Select(r => r.Type.Name + " " + Show(r.Net))));
            Check("EnergyArea: refund: a built order costs exactly its price", built.Count == expectBuilt && built.All(r => !r.Refunded && r.Net.SequenceEqual(Cost(r.Type))),
                string.Join("; ", built.Select(r => r.Type.Name + " " + Show(r.Net) + " for price " + Show(Cost(r.Type)))));
            int[] sum = new int[5], price = new int[5];
            foreach (BuildRefund.Record r in mine) for (int i = 0; i < 5; i++) sum[i] += r.Net[i];
            foreach (BuildRefund.Record r in built) { int[] c = Cost(r.Type); for (int i = 0; i < 5; i++) price[i] += c[i]; }
            Check("EnergyArea: refund: the orders together cost only what stands (" + Show(price) + ")", sum.SequenceEqual(price), "charged " + Show(sum));
            if (_energyStockBefore != null)
                Log.Info("UiTest: energy area test: settlement " + own + " stock before the orders " + Show(_energyStockBefore) + ", now "
                         + Show(SettlementStock(own)) + " (with ~4 s of income and upkeep in between)");
        }

        // G (testing agent, 2026-12-05): a build order of this window's settlement on top of a building of the other
        // settlement, inside that settlement's energy area (as a racing or forged order would). Build.PerformBuild used to
        // destroy that building first and only then refuse the build, without a refund. Settlements.BuildDestroyGuard must
        // refuse it before anything is destroyed: the other settlement's building still stands and the order costs nothing.
        // Both windows run it at once (each over the other's building), so both directions are covered.
        private static ZXEntity _destroyTarget;
        private static ulong _destroyTargetId;
        private static long _destroyRefusedBefore;
        private static int _destroyRecordsBefore, _energyDestroyTries;

        private static void EnergyDestroyOrder()
        {
            _energyStep = 0;
            var level = ZXSystem_GameLevel.get_Current();
            int own = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            if (level == null || _energyOwnCc == null || _energyOwnCc.Disposed || _energyPlain == null)
            { Log.Error("UiTest: FAIL EnergyArea: G: no level, own Command Center or building for the order"); return; }
            // The other settlement's building: its A (the same type, so the same cells) first; it must be in the world.
            Building target = DXGame.Current.Entities.OfType<Building>()
                .Where(b => !b.Disposed && b.InScene && !(b is CommandCenter) && b.get_Params().CanBeDestroyed)
                .Where(b => { int o = Settlements.Settlements.OwnerOf(b); return o > 0 && o != own; })
                .OrderBy(b => b.GetType() == _energyPlainType ? 0 : 1).ThenBy(b => b.ID).FirstOrDefault();
            if (target == null)
            {
                // The other window's A may still be on its way into the world: try again a few times.
                if (++_energyDestroyTries < 5) { _energyFrames = 60; _energyStep = 7; return; }
                Log.Error("UiTest: FAIL EnergyArea: G: the other settlement has no building to order over");
                return;
            }
            int other = Settlements.Settlements.OwnerOf(target);
            Size size = _energyPlain.Entity.CellSize;
            var cells = new Rectangle(target.CellArea.Location, size);
            uint[,] layer = Settlements.EnergyGrids.LayerOf(other);
            bool inArea = layer != null && cells.X >= 0 && cells.Y >= 0 && cells.X < layer.GetLength(0) && cells.Y < layer.GetLength(1) && layer[cells.X, cells.Y] != 0;
            _destroyTarget = target;
            _destroyTargetId = target.ID;
            _destroyRefusedBefore = Settlements.BuildDestroyGuard.Refused;
            _destroyRecordsBefore = BuildRefund.RecordCount;
            Log.Info("UiTest: energy area test: G: " + _energyPlain.Entity.GetType().Name + " of settlement " + own + " over settlement " + other + "'s "
                     + target.GetType().Name + " #" + target.ID + " at " + target.CellArea + " (cells " + cells + ", in its energy area: " + inArea + ")");
            CSelectable.UnSelectAll();
            _energyOwnCc.get_CSelectable().Selected = true;
            level._CurrentCommand = _energyPlain;
            level._WasCurrentCommandActivated = false;
            level._MouseCell = cells.Location;
            level._MouseWorldPosition = DXWorldGrid.PointFromCell_Center(cells.Location);
            level._CurrentTarget.Clear();
            level._CurrentTarget.set_CellArea(cells);
            UI.PendingBuildGhosts.SkipOverlapCheck = true;
            level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: true);
            UI.PendingBuildGhosts.SkipOverlapCheck = false;
            level._CurrentCommand = null;
            level.CancelSelectingTarget();
            _energyStep = 6;
            _energyFrames = 240; // the order goes through lockstep; a destroy would happen at the next frame start
        }

        private static void EnergyDestroyCheck()
        {
            int own = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            ZXEntity t = _destroyTarget;
            bool stands = t != null && !t.Disposed && t.InScene && DXGame.Current.Entities.Any(e => e.ID == _destroyTargetId);
            Check("EnergyArea: G: the other settlement's " + t?.GetType().Name + " #" + _destroyTargetId + " still stands after a build order over it", stands,
                t == null ? "no target" : "disposed " + t.Disposed + ", in scene " + t.InScene);
            long refused = Settlements.BuildDestroyGuard.Refused - _destroyRefusedBefore;
            Check("EnergyArea: G: the tick refused the build order before destroying anything (BuildDestroyGuard)", refused >= 1, "refused " + refused);
            List<BuildRefund.Record> mine = BuildRefund.RecordsFrom(_destroyRecordsBefore).Where(r => r.Settlement == own && r.Type == _energyPlainType).ToList();
            string Show(int[] v) => BuildRefund.Amounts(v[0], v[1], v[2], v[3], v[4]);
            foreach (BuildRefund.Record r in mine)
                Log.Info("UiTest: energy area test: G: order " + r.Type.Name + " tick " + r.Tick + (r.Built ? " built" : " refused") + (r.Refunded ? ", refunded" : "") + ", net charge " + Show(r.Net));
            Check("EnergyArea: G: the order was refused and refunded, net charge nothing",
                mine.Count == 1 && !mine[0].Built && mine[0].Refunded && mine[0].Net.All(v => v == 0),
                mine.Count + " order(s): " + string.Join("; ", mine.Select(r => (r.Built ? "built" : "refused") + (r.Refunded ? " refunded" : "") + " net " + Show(r.Net))));
            _destroyTarget = null;
        }

        private static int BuildingsAt(Type type, Point cell) => type == null ? 0 : DXGame.Current.Entities.OfType<Building>()
            .Count(b => !b.Disposed && b.GetType() == type && b.CellArea.Contains(cell));

        private static void EnergyAreaStart()
        {
            _energyStep = 0;
            _energyHaveA = _energyHaveB = _energyHaveC = false;
            var level = ZXSystem_GameLevel.get_Current();
            int own = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            if (level == null || !Settlements.Settlements.Active || own == 0)
            {
                Log.Error("UiTest: FAIL energy area test: needs a game with settlements (co-op or versus on a new map: AutoSessionSave=newmap:...;AutoSessionMode=coop;AutoSessionSettlements=1,2); own settlement " + own);
                return;
            }
            List<CommandCenter> ccs = DXGame.Current.Entities.OfType<CommandCenter>().Where(e => !e.Disposed && e.Team == ZXTeamType.Player).OrderBy(e => e.ID).ToList();
            CommandCenter ownCc = ccs.FirstOrDefault(e => Settlements.Settlements.OwnerOf(e) == own);
            CommandCenter otherCc = ccs.FirstOrDefault(e => Settlements.Settlements.OwnerOf(e) > 0 && Settlements.Settlements.OwnerOf(e) != own);
            if (ownCc == null || otherCc == null) { Log.Error("UiTest: FAIL energy area test: no own (" + ownCc?.Cell + ") or other (" + otherCc?.Cell + ") Command Center"); return; }
            int other = Settlements.Settlements.OwnerOf(otherCc);
            uint[,] otherLayer = Settlements.EnergyGrids.LayerOf(other);
            if (otherLayer == null) { Log.Error("UiTest: FAIL energy area test: settlement " + other + " has no energy grid yet"); return; }

            CSelectable.UnSelectAll();
            ownCc.get_CSelectable().Selected = true;
            level.UpdateCommands();
            List<Build> builds = ownCc.get_CCommandable()?.AvailableCommands?.OfType<Build>()
                .Where(b => b.Entity is Building && !(b.Entity is CommandCenter) && b.Entity.get_Params().BuildingTarget == ZXBuildingTargetType.EmptyArea
                            && b.IsEnabledFor(ownCc)) // the game drops an order it cannot pay (or lacks colonists/requisite) before PerformBuild
                .OrderBy(b => b.Entity.CellSize.Width * b.Entity.CellSize.Height).ThenBy(b => b.ID).ToList() ?? new List<Build>();
            // The game charges a build order when it executes, before PerformBuild refuses it: B and C cost too, so take the
            // cheapest buildings (2x2 or bigger first, the cursor cases need an area).
            int Price(Build b) { ZXResourcesCost c = ZXResourcesCost.FromEntityType(b.EntityType); return c.Gold + 10 * (c.Wood + c.Stone + c.Iron + c.Oil); }
            string Cost(Build b) => ZXResourcesCost.FromEntityType(b.EntityType).ToString().Replace("\r", "").Replace("\n", ", ");
            Build plain = builds.Where(b => b.Entity.get_Params().EnergyTransferRadius <= 0).OrderBy(b => b.Entity.CellSize.Width >= 2 ? 0 : 1).ThenBy(Price).ThenBy(b => b.ID).FirstOrDefault();
            Build power = builds.Where(b => b.Entity.get_Params().EnergyTransferRadius > 0).OrderBy(Price).ThenBy(b => b.ID).FirstOrDefault();
            Log.Info("UiTest: energy area test: settlement " + own + " (Command Center " + ownCc.Cell + ") next to settlement " + other + " (" + otherCc.Cell + "); ordinary building "
                     + plain?.Entity.GetType().Name + (plain == null ? "" : " (" + Cost(plain) + ")") + ", energy building " + power?.Entity.GetType().Name
                     + (power == null ? "" : " (" + Cost(power) + ")") + " (radius " + power?.Entity.get_Params().EnergyTransferRadius + "); " + Settlements.EnergyGrids.Describe());
            if (plain == null) { Log.Error("UiTest: FAIL energy area test: the Command Center offers no ordinary building"); return; }
            _energyPlainType = plain.EntityType;
            _energyPowerType = power?.EntityType;

            // What the placement cursor says at a cell (the game sets the entity's cell to the mouse cell before Show).
            string reason = null;
            Rectangle area = Rectangle.Empty;
            bool Cursor(Build b, Point cell)
            {
                b.Entity.Cell = cell;
                bool ok = ShowCursor(level, b.Entity, cell);
                reason = ZXEntity.MessageForCannotBuildInCurrentCell;
                area = Rectangle.Truncate(level._OCellAreaCursor.Area);
                return ok;
            }
            bool Free(Rectangle r) => DXWorldGrid.EntitiesAtCellArea(r, 2048u).Count == 0;
            int Powered(Rectangle r)
            {
                int k = 0, n = otherLayer.GetLength(0);
                for (int i = r.Left; i < r.Right; i++)
                    for (int j = r.Top; j < r.Bottom; j++)
                        if (i >= 0 && j >= 0 && i < n && j < n && otherLayer[i, j] != 0) k++;
                return k;
            }
            Point? Find(Build b, Point center, int from, int to, Func<bool, bool> accept)
            {
                for (int r = from; r <= to; r++)
                    foreach (Point a in Ring(center, r))
                        if (accept(Cursor(b, a))) return a;
                return null;
            }
            var reasons = new Dictionary<string, int>();
            void Note() { string k = reason ?? "(none)"; reasons[k] = reasons.TryGetValue(k, out int c) ? c + 1 : 1; }
            string Reasons() => string.Join("; ", reasons.OrderByDescending(p => p.Value).Take(4).Select(p => p.Value + "x " + p.Key));

            // A: an ordinary building in the own area.
            Point? a0 = Find(plain, ownCc.Cell, 2, 25, ok => ok && Free(area));
            Check("EnergyArea: A cursor accepts " + plain.Entity.GetType().Name + " in the own energy area", a0.HasValue, "no valid cell within 25 of " + ownCc.Cell);
            Rectangle areaA = area;

            // B: the same building inside the other settlement's powered area. Rings 7 and up first: the other window runs this
            // test at the same time and puts its own A on the first valid cell next to that Command Center (rings 2-4). A B on
            // top of it made the game's PerformBuild destroy that A before EnergyAreas refused B (test programme, 2026-12-05).
            reasons.Clear();
            bool BOk(bool ok)
            {
                Note();
                return !ok && reason == Settlements.EnergyAreas.MessageInArea && Powered(area) == area.Width * area.Height && Free(area);
            }
            Point? b0 = Find(plain, otherCc.Cell, 7, 20, BOk) ?? Find(plain, otherCc.Cell, 2, 6, BOk);
            Check("EnergyArea: B cursor refuses " + plain.Entity.GetType().Name + " in settlement " + other + "'s energy area, reason \"" + Settlements.EnergyAreas.MessageInArea + "\"",
                b0.HasValue, "no such cell within 20 of " + otherCc.Cell + "; cursor reasons: " + Reasons());
            Rectangle areaB = area;

            // C and D: an energy building.
            Point? c0 = null;
            Rectangle areaC = Rectangle.Empty;
            if (power == null) Log.Error("UiTest: FAIL energy area test: the Command Center offers no energy building (EnergyTransferRadius > 0)");
            else
            {
                reasons.Clear();
                c0 = Find(power, otherCc.Cell, 2, 45, ok =>
                {
                    Note();
                    return !ok && reason == Settlements.EnergyAreas.MessageOverlap && Powered(area) == 0 && Free(area);
                });
                Check("EnergyArea: C cursor refuses " + power.Entity.GetType().Name + " outside settlement " + other + "'s area whose energy area would overlap it, reason \"" + Settlements.EnergyAreas.MessageOverlap + "\"",
                    c0.HasValue, "no such cell within 45 of " + otherCc.Cell + "; cursor reasons: " + Reasons());
                areaC = area;
                Point? d0 = Find(power, ownCc.Cell, 2, 25, ok => ok);
                Check("EnergyArea: D cursor accepts " + power.Entity.GetType().Name + " in the own energy area" + (d0.HasValue ? " (at " + d0.Value + ")" : ""), d0.HasValue,
                    "no valid cell within 25 of " + ownCc.Cell);
            }
            level._OCellAreaCursor.Hide();

            _energyOwnCc = ownCc;
            _energyPlain = plain;
            _energyPower = power;
            if (c0.HasValue) { _energyC = c0.Value; _energyHaveC = true; _energyAreaC = areaC; }
            if (b0.HasValue) { _energyB = b0.Value; _energyHaveB = true; _energyAreaB = areaB; }
            if (a0.HasValue) { _energyA = a0.Value; _energyHaveA = true; _energyAreaA = areaA; }
            // E/F: the same through the game's own per-frame cursor (OnStartFrame, outside any test UI phase), before the
            // orders fill A and B (user, 2026-12-05: the host's cursor said "no energy" in his own area).
            if (a0.HasValue) QueueProbe("EnergyArea: E", plain, a0.Value, true, null, ownCc);
            if (b0.HasValue) QueueProbe("EnergyArea: F", plain, b0.Value, false, Settlements.EnergyAreas.MessageInArea, ownCc);
            if (!_energyHaveA && !_energyHaveB && !_energyHaveC) return;
            _energyStep = 3;
        }

        private static CommandCenter _energyOwnCc;
        private static Build _energyPlain, _energyPower;
        private static Rectangle _energyAreaA, _energyAreaB, _energyAreaC;

        /// <summary>The orders A, B and C past the cursor (the click handler checks the cursor; OnSelectedTargetForCurrentCommand does not).</summary>
        private static void EnergyAreaOrders()
        {
            var level = ZXSystem_GameLevel.get_Current();
            int own = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            if (level == null || _energyOwnCc == null || _energyOwnCc.Disposed) { Log.Error("UiTest: FAIL energy area test: no level or own Command Center for the orders"); _energyStep = 0; return; }
            void Order(Build b, Point cell, Rectangle target)
            {
                CSelectable.UnSelectAll();
                _energyOwnCc.get_CSelectable().Selected = true;
                level._CurrentCommand = b;
                level._WasCurrentCommandActivated = false;
                level._MouseCell = cell;
                level._MouseWorldPosition = DXWorldGrid.PointFromCell_Center(cell);
                level._CurrentTarget.Clear();
                level._CurrentTarget.set_CellArea(target);
                // Both windows run this test at once: a teammate's pending ghost (its A) can cover this target (our B), and
                // the click-time ghost check would drop the order before the tick sees it. The tick must judge these orders.
                UI.PendingBuildGhosts.SkipOverlapCheck = true;
                level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: true);
                UI.PendingBuildGhosts.SkipOverlapCheck = false;
                level._CurrentCommand = null;
                level.CancelSelectingTarget();
                Log.Info("UiTest: energy area test: ordered " + b.Entity.GetType().Name + " at " + cell + " (cells " + target + ")");
            }
            _energyInAreaBefore = Settlements.EnergyAreas.RefusedInArea;
            _energyOverlapBefore = Settlements.EnergyAreas.RefusedOverlap;
            _energyRecordsBefore = BuildRefund.RecordCount;
            _energyStockBefore = SettlementStock(own);
            // The game charges every build order when it executes, also one PerformBuild refuses, and drops an order it
            // cannot pay before PerformBuild (then the energy rule is never asked). C first (the energy building), then B, A last.
            if (_energyHaveC) Order(_energyPower, _energyC, _energyAreaC);
            if (_energyHaveB) Order(_energyPlain, _energyB, _energyAreaB);
            if (_energyHaveA) Order(_energyPlain, _energyA, _energyAreaA);
            _energyStep = 2;
            _energyFrames = 240; // running frames: the orders go through lockstep and the buildings enter the world
        }

        // ---------------- the game's own per-frame placement cursor ----------------
        // The build cursor is evaluated every frame by ZXSystem_GameLevel.OnStartFrame (inside SetCamera, a simulation
        // phase): OCellAreaCursor.Show/UpdateEntity sets IsValid, and the click only sends an order when it is valid. The
        // checks above call Show from inside a test UI phase (RunAsLocalInput), which the 2026-12-05 host bug did not see. A
        // probe puts the game in build mode (own Command Center selected, the build command current, as after a click on
        // the build tile), centres the camera on the cell, and for each frame's OnStartFrame points the game's mouse at that
        // cell's pixel (the game's input state only, never the real mouse). The game then computes its mouse cell and calls
        // the cursor itself; the probe reads the result when the game's mouse cell is the probe's cell.

        private sealed class CursorProbe
        {
            public string Label;
            public Build Build;
            public Point Cell;
            public bool ExpectValid;
            public string ExpectReason;
            public CommandCenter OwnCc;
            public int Frames;
            public long ChecksBefore;
            public bool Armed, InFrame;
            public string LastSeen;
        }

        private static readonly Queue<CursorProbe> Probes = new Queue<CursorProbe>();
        private static CursorProbe _probe;

        private static bool ProbesBusy => _probe != null || Probes.Count > 0;

        private static void QueueProbe(string label, Build build, Point cell, bool expectValid, string expectReason, CommandCenter ownCc)
        {
            if (build == null || ownCc == null) return;
            Probes.Enqueue(new CursorProbe { Label = label, Build = build, Cell = cell, ExpectValid = expectValid, ExpectReason = expectReason, OwnCc = ownCc });
        }

        /// <summary>UiTest's frame hook (SetCamera prefix, before the game's OnStartFrame): build mode and camera.</summary>
        private static void ProbeFrame()
        {
            if (_probe == null)
            {
                if (Probes.Count == 0) return;
                _probe = Probes.Dequeue();
                Log.Info("UiTest: " + _probe.Label + " real cursor probe: " + _probe.Build.Entity?.GetType().Name + " at " + _probe.Cell
                         + " (expect " + (_probe.ExpectValid ? "valid" : "refused: " + _probe.ExpectReason) + ")");
            }
            var level = ZXSystem_GameLevel.get_Current();
            if (level == null || _probe.OwnCc.Disposed) { Check(_probe.Label + " real cursor", false, "no level or own Command Center"); EndProbe(level); return; }
            _probe.Frames++;
            if (_probe.Frames > 120)
            {
                Check(_probe.Label + " real cursor: the game evaluated its cursor at " + _probe.Cell, false, "not within 120 frames; last seen: " + _probe.LastSeen);
                EndProbe(level);
                return;
            }
            if (_probe.Frames == 1)
            {
                CSelectable.UnSelectAll();
                _probe.OwnCc.get_CSelectable().Selected = true;
            }
            if (!ReferenceEquals(level._CurrentCommand, _probe.Build))
            {
                level._CurrentCommand = _probe.Build; // as a click on the build tile
                level._WasCurrentCommandActivated = false;
            }
            level.CenterCameraAtCell(_probe.Cell, 30);
            _probe.Armed = _probe.Frames >= 3; // the camera has settled
        }

        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.OnStartFrame))]
        private static class ProbeStartFramePatch
        {
            [HarmonyPrefix]
            private static void Prefix(ZXSystem_GameLevel __instance)
            {
                CursorProbe p = _probe;
                if (p == null || !p.Armed) return;
                try
                {
                    // The game's mouse (its input state for this frame only) on the cell's centre, over the world.
                    PointF px = __instance._OWorld.IsometricBottom.ObjectPointToPixelPoint(DXWorldGrid.PointFromCell_Center(p.Cell));
                    DXInputState.Current.Mouse.Position = new Point((int)Math.Round(px.X), (int)Math.Round(px.Y));
                    if (DXScene.Current != null) DXScene.Current.CurrentObjectAtMouse = __instance._OWorld;
                    p.ChecksBefore = Settlements.Economy.CursorChecks;
                    p.InFrame = true;
                }
                catch (Exception ex) { Log.Error("UiTest: FAIL cursor probe (mouse)", ex); }
            }

            [HarmonyPostfix]
            private static void Postfix(ZXSystem_GameLevel __instance)
            {
                CursorProbe p = _probe;
                if (p == null || !p.InFrame) return;
                p.InFrame = false;
                try
                {
                    bool evaluated = Settlements.Economy.CursorChecks > p.ChecksBefore;
                    p.LastSeen = "mouse cell " + __instance._MouseCell + ", command " + __instance._CurrentCommand?.GetType().Name
                                 + ", cursor evaluated " + evaluated + ", object at mouse " + DXScene.Current?.CurrentObjectAtMouse?.GetType().Name;
                    if (!evaluated || __instance._MouseCell != p.Cell) return; // next frame
                    int own = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
                    bool valid = Settlements.Economy.CursorValid;
                    string reason = Settlements.Economy.CursorMessage;
                    string what = "player " + Net.Lockstep.LocalPlayer + " (settlement " + own + "), " + p.Build.Entity?.GetType().Name + " at " + p.Cell;
                    string detail = "valid " + valid + ", reason \"" + reason + "\"; evaluated with energy grid " + Settlements.Economy.CursorGrid
                                    + ", level Command Center of settlement " + Settlements.Economy.CursorCcOwner + "; level CC " + __instance._CurrentCommandCenter?.ID
                                    + " of settlement " + Settlements.Settlements.OwnerOf(__instance._CurrentCommandCenter);
                    if (p.ExpectValid)
                        Check(p.Label + " real per-frame cursor accepts " + what + " in the own energy area", valid, detail);
                    else
                        Check(p.Label + " real per-frame cursor refuses " + what + ", reason \"" + p.ExpectReason + "\"", !valid && reason == p.ExpectReason, detail);
                    Check(p.Label + " real cursor used the own settlement's energy grid and Command Center (settlement " + own + ")",
                        Settlements.Economy.CursorGrid == own && Settlements.Economy.CursorCcOwner == own, detail);
                    Log.Info("UiTest: " + p.Label + " real cursor: " + detail + " (frame " + p.Frames + ")");
                    EndProbe(__instance);
                }
                catch (Exception ex) { Log.Error("UiTest: FAIL cursor probe (result)", ex); EndProbe(__instance); }
            }
        }

        private static void EndProbe(ZXSystem_GameLevel level)
        {
            _probe = null;
            if (level == null) return;
            level._OCellAreaCursor?.Hide();
            level.CancelSelectingTarget();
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

        // ---------------- MercTest ----------------
        // run-tests.ps1 -Actions "N:1:MercTest" (one-player session): the Inn hired the left mercenary whichever was clicked
        // (user, 2026-12-03; the three slots share one command ID). An Inn (placed if there is none) offers a Ranger (slot 1)
        // and a Sniper (slot 2); slot 2 is clicked through lockstep; a Sniper must come, no Ranger.

        private static int _mercStep, _mercFrames, _mercRangers, _mercSnipers;
        private static TheInn _mercInn;

        private static int CountOf<T>() where T : DXEntity => DXGame.Current.Entities.OfType<T>().Count(x => !x.Disposed && (x as ZXEntity)?.Team == ZXTeamType.Player);

        private static void MercStart()
        {
            var level = ZXSystem_GameLevel.get_Current();
            var cc = DXGame.Current.Entities.OfType<CommandCenter>().Where(e => !e.Disposed && e.Team == ZXTeamType.Player).OrderBy(e => e.ID).FirstOrDefault();
            if (level == null || cc == null) { Log.Error("UiTest: FAIL merc test: no Command Center"); return; }
            if (Net.Lockstep.Active && !Net.Lockstep.PeerGone) { Log.Error("UiTest: SKIP merc test: it needs a one-player game (AutoSessionPlayers=1)"); return; }
            _mercInn = DXGame.Current.Entities.OfType<TheInn>().FirstOrDefault(i => !i.Disposed);
            if (_mercInn == null)
            {
                Build innBuild = cc.get_CCommandable()?.AvailableCommands?.OfType<Build>().FirstOrDefault(b => b.EntityType == typeof(TheInn));
                if (innBuild == null) { Log.Error("UiTest: FAIL merc test: no Inn and no way to build one"); return; }
                for (int r = 6; r < 40 && _mercInn == null; r++)
                    for (int dx = -r; dx <= r && _mercInn == null; dx++)
                    {
                        var cell = new Point(cc.Cell.X + dx, cc.Cell.Y - r);
                        level._OCellAreaCursor.Show(innBuild.Entity, cell);
                        if (!level._OCellAreaCursor.IsValid) continue;
                        var target = new ZXCommandTarget();
                        target.set_CellArea(Rectangle.Truncate(level._OCellAreaCursor.Area));
                        _mercInn = Build.PerformBuild(cc, target, typeof(TheInn), isBonus: true, immediate: true, null) as TheInn;
                    }
                level._OCellAreaCursor.Hide();
                if (_mercInn == null) { Log.Error("UiTest: FAIL merc test: could not place an Inn"); return; }
                Log.Info("UiTest: merc test placed an Inn (test)");
            }
            _mercStep = 1;
            _mercFrames = 60; // the Inn enters the world at the next frame start
        }

        private static void MercFrame()
        {
            if (_mercStep == 0 || --_mercFrames > 0) return;
            var level = ZXSystem_GameLevel.get_Current();
            if (_mercStep == 1)
            {
                _mercInn._MercenariesAvailable.Clear();
                _mercInn._MercenariesAvailable.Add(EntityTemplates.Units.get_Ranger());
                _mercInn._MercenariesAvailable.Add(EntityTemplates.Units.get_Sniper());
                CSelectable.UnSelectAll();
                _mercInn.get_CSelectable().Selected = true;
                level.UpdateCommands();
                var slot2 = _mercInn.get_CCommandable()?.AvailableCommands?.OfType<ContractMercenary>().FirstOrDefault(m => m.NSlot == 2);
                if (slot2 == null) { Log.Error("UiTest: FAIL merc test: the Inn offers no slot 2"); _mercStep = 0; return; }
                _mercRangers = CountOf<Ranger>();
                _mercSnipers = CountOf<Sniper>();
                level._CurrentCommand = slot2;
                level._WasCurrentCommandActivated = false;
                level._CurrentTarget.Clear();
                Log.Info("UiTest: merc test clicks the right mercenary (slot 2: Sniper; slot 1: Ranger)");
                level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: true);
                _mercStep = 2;
                _mercFrames = 120;
                return;
            }
            _mercStep = 0;
            int rangers = CountOf<Ranger>() - _mercRangers, snipers = CountOf<Sniper>() - _mercSnipers;
            Check("merc: the clicked mercenary (slot 2, a Sniper) is hired", snipers == 1, "new snipers " + snipers);
            Check("merc: not the left one (slot 1, a Ranger)", rangers == 0, "new rangers " + rangers);
        }

        // ---------------- GroupChaseTest ----------------
        // run-tests.ps1 -Actions "N:1:GroupChaseTest" (2 windows): window 1 alone puts all its units in control group 1
        // (local UI state, as a player does with Ctrl+1), then orders Chase for units spread over the map. The Chase
        // behaviour read the control groups (2026-12-03 desync); with ChaseGroupsFix every PC must stay identical.
        private static void GroupChaseStart()
        {
            var level = ZXSystem_GameLevel.get_Current();
            List<ZXEntity> units = DXGame.Current.Entities.OfType<ZXEntity>()
                .Where(e => !e.Disposed && e.Team == ZXTeamType.Player && e is Unit && Available(e, typeof(Chase)) != null)
                .OrderBy(e => e.ID).ToList();
            if (level == null || units.Count < 4) { Log.Error("UiTest: FAIL group chase test: too few units with Chase"); return; }
            CSelectable.UnSelectAll();
            foreach (ZXEntity u in units) u.get_CSelectable().Selected = true;
            level.AssingSelectionGroup(0); // local only: the other PC never hears of it
            List<ZXEntity> chasers = units.Where((u, i) => i % Math.Max(1, units.Count / 8) == 0).Take(8).ToList();
            CSelectable.UnSelectAll();
            foreach (ZXEntity u in chasers) u.get_CSelectable().Selected = true;
            ZXCommand chase = Available(chasers[0], typeof(Chase));
            level._CurrentCommand = chase;
            level._WasCurrentCommandActivated = false;
            level._CurrentTarget.Clear();
            level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: true);
            Log.Info("UiTest: group chase test: " + units.Count + " unit(s) in control group 1 here only, Chase for " + chasers.Count + " spread unit(s)");
        }

        // ---------------- ArmyTest ----------------
        // run-tests.ps1 -Actions "N:k:ArmyTest" (2 windows, two settlements, both with army units, e.g. TestSpawnUnits
        // "Ranger*3,SoldierRegular*2#1|Ranger*2,SoldierRegular*3#2@60"): the army buttons at the bottom right, the F2 key
        // (select the whole army) and the control groups take only this window's own units (user, 2026-12-06), and a
        // wonder window of another settlement's building is not shown here. All local UI: the other window notices nothing.

        private static string SelectionBySettlement(out int own, out int foreign)
        {
            int mine = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            var by = CSelectable.AllSelected.ToList().Select((CSelectable c) => Settlements.Settlements.OwnerOf(c.Entity)).GroupBy(s => s).OrderBy(g => g.Key).ToList();
            own = by.Where(g => g.Key == mine).Sum(g => g.Count());
            foreign = by.Where(g => g.Key != mine).Sum(g => g.Count());
            return string.Join(" ", by.Select(g => "s" + g.Key + "=" + g.Count()));
        }

        private static string TextOf(DXObject o) =>
            o is DXTextObject t ? t.Text : (o as DXObject_ProjectClip)?.Children.OfType<DXTextObject>().FirstOrDefault()?.Text;

        private static void ArmyTest()
        {
            var level = ZXSystem_GameLevel.get_Current();
            int mine = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            if (level == null || !Settlements.Settlements.Active || mine == 0) { Log.Error("UiTest: FAIL army test: needs a game with settlements (own " + mine + ")"); return; }
            List<HumanArmyUnit> army = DXGame.Current.EntitiesOfType<HumanArmyUnit>().Where(u => !u.Disposed && u.Team == ZXTeamType.Player && (u.get_CLife()?.IsAlive ?? false)).ToList();
            int ownArmy = army.Count(u => Settlements.Settlements.OwnerOf(u) == mine), foreignArmy = army.Count - ownArmy;
            Log.Info("UiTest: army test (settlement " + mine + "): army units of the Player team: " + string.Join(" ",
                army.GroupBy(u => Settlements.Settlements.OwnerOf(u)).OrderBy(g => g.Key).Select(g => "s" + g.Key + "=" + g.Count())));
            if (ownArmy == 0 || foreignArmy == 0) { Log.Error("UiTest: FAIL army test: needs own and other army units (own " + ownArmy + ", other " + foreignArmy + ")"); return; }

            // A: F2 (select the whole army), through the game's own key handler.
            CSelectable.UnSelectAll();
            level.OnKeyUp(ZXKeyboardManager.GetKey(ZXKeyboardCommand.SelectArmy));
            string a = SelectionBySettlement(out int ownA, out int foreignA);
            Log.Info("UiTest: army test A, the select-army key: selected " + a);
            Check("army A: the select-army key selects no unit of another settlement", foreignA == 0, a);
            Check("army A: the select-army key selects the own army", ownA > 0, a);

            // B: the army buttons' numbers, and a click on each visible button (the game's own MouseLeftDown handler).
            level.UpdateArmyButtons();
            int buttons = 0;
            foreach (DXObject_ProjectClip button in level._LArmyUnits)
            {
                if (!button.Visible) continue;
                Type type = button["@Image"]?.Tag?.GetType();
                if (type == null) continue;
                buttons++;
                int ownOfType = army.Count(u => u.GetType() == type && Settlements.Settlements.OwnerOf(u) == mine);
                int allOfType = army.Count(u => u.GetType() == type);
                string shown = TextOf(button["@Count"]);
                Log.Info("UiTest: army test B, button " + type.Name + ": shows " + shown + " (own " + ownOfType + ", whole map " + allOfType + ")");
                Check("army B: the " + type.Name + " button counts the own units only", shown == ownOfType.ToString(), "shows " + shown + ", own " + ownOfType + ", whole map " + allOfType);
                var click = AccessTools.Field(typeof(DXObject), "MouseLeftDown").GetValue(button) as Action<DXObject>;
                click?.Invoke(button);
                string b = SelectionBySettlement(out int ownB, out int foreignB);
                Log.Info("UiTest: army test B, a click on " + type.Name + ": selected " + b);
                Check("army B: the " + type.Name + " button selects no unit of another settlement", foreignB == 0, b);
                Check("army B: the " + type.Name + " button selects all own " + type.Name, ownB == ownOfType, b + ", own " + ownOfType);
            }
            Check("army B: an army button shows", buttons > 0, "no visible army button");
            Check("army B: no button for a type only the other settlement has", level._LArmyUnits.Where(o => o.Visible).All(o => army.Any(u => u.GetType() == o["@Image"]?.Tag?.GetType() && Settlements.Settlements.OwnerOf(u) == mine)), "a button for another settlement's units");

            // C: a control group with another settlement's unit in the selection (as a view-only selection could do).
            CSelectable.UnSelectAll();
            Settlements.Settlements.TestSelectAny = true;
            try { foreach (HumanArmyUnit u in army.OrderBy(u => Settlements.Settlements.OwnerOf(u) == mine ? 1 : 0).ThenBy(u => u.ID)) u.get_CSelectable().Selected = true; }
            finally { Settlements.Settlements.TestSelectAny = false; }
            string before = SelectionBySettlement(out _, out int foreignBefore);
            level.AssingSelectionGroup(8);
            List<ZXEntity> group = ZXLevelState.get_Current().get_EntitySelectionGroups()[8];
            int groupForeign = group.Count(e => Settlements.Settlements.OwnerOf(e) is int o && o > 0 && o != mine);
            Log.Info("UiTest: army test C: selection " + before + " put into control group 9: " + group.Count + " unit(s), " + groupForeign + " of another settlement");
            Check("army C: the selection held another settlement's units", foreignBefore > 0, before);
            Check("army C: control group 9 holds no unit of another settlement", groupForeign == 0 && group.Count == ownArmy, group.Count + " unit(s), " + groupForeign + " foreign, own army " + ownArmy);
            CSelectable.UnSelectAll();
            level.ActiveSelectionGroup(8, false);
            string c = SelectionBySettlement(out int ownC, out int foreignC);
            Check("army C: pressing group 9 selects only the own units", foreignC == 0 && ownC == ownArmy, c);
            group.Clear();
            level.CheckSelectionGroups();
            CSelectable.UnSelectAll();
            level.UpdateSelection();

            // D: the "Wonder Completed" window of another settlement's building is not shown here.
            ZXEntity other = DXGame.Current.Entities.OfType<Building>().Where(e => !e.Disposed && Settlements.Settlements.OwnerOf(e) is int o && o > 0 && o != mine).OrderBy(e => e.ID).FirstOrDefault();
            if (other == null) Log.Error("UiTest: FAIL army D: no building of another settlement");
            else
            {
                bool modalBefore = DXVision.GUI.DXModalScreen.IsInModal;
                int skippedBefore = Settlements.Alerts.WonderWindowsSkipped;
                level.ShowWonderWindow(other);
                Check("army D: no wonder window here for settlement " + Settlements.Settlements.OwnerOf(other) + "'s " + other.GetType().Name,
                    Settlements.Alerts.WonderWindowsSkipped == skippedBefore + 1 && DXVision.GUI.DXModalScreen.IsInModal == modalBefore, "a window opened");
            }
            Log.Info("UiTest: army test done");
        }

        // ---------------- WallTest ----------------
        // run-tests.ps1 -Actions "N:1:WallTest" (one-player session, AutoSessionPlayers=1): walls on top of each other
        // (user, 2026-12-03) and ghosts while paused. Paused: a wall at A, again at A (refused at the click), again at A
        // past the click check (the simulation must refuse it: BuildOverlapGuard), and one at A+1. Then 5 s paused with
        // the ghosts on screen (run-tests Shot), unpause, and exactly one wall must stand on A and one on A+1.

        private static int _wallStep, _wallFrames;
        private static Point _wallA;
        private static long _wallRefusedBefore;
        private static bool _wallOwnPause;

        private static int WallsAt(Point cell) => DXGame.Current.Entities.OfType<WallWood>()
            .Count(w => !w.Disposed && w.CellArea.Contains(cell));

        private static void WallStart()
        {
            var level = ZXSystem_GameLevel.get_Current();
            var cc = DXGame.Current.Entities.OfType<CommandCenter>().Where(e => !e.Disposed && e.Team == ZXTeamType.Player).OrderBy(e => e.ID).FirstOrDefault();
            if (level == null || cc == null) { Log.Error("UiTest: FAIL wall test: no Command Center"); return; }
            // Several players: the game must already be paused by everyone (run-tests PauseKey on every window), as players do.
            _wallOwnPause = !DXGame.Current.Paused;
            if (_wallOwnPause && Net.Lockstep.Active && !Net.Lockstep.PeerGone) { Log.Error("UiTest: SKIP wall test: pause the session first (PauseKey on every window) or use AutoSessionPlayers=1"); return; }
            if (_wallOwnPause) Net.PauseVote.SetPausedDirect(DXGame.Current, true);
            CSelectable.UnSelectAll();
            cc.get_CSelectable().Selected = true;
            level.UpdateCommands();
            Build wall = cc.get_CCommandable()?.AvailableCommands?.OfType<Build>().FirstOrDefault(b => b.EntityType == typeof(WallWood));
            if (wall == null) { Log.Error("UiTest: FAIL wall test: the Command Center offers no wooden wall"); return; }
            bool found = false;
            for (int r = 5; r < 40 && !found; r++)
                for (int dx = -r; dx <= r && !found; dx++)
                {
                    var a = new Point(cc.Cell.X + dx, cc.Cell.Y + r);
                    level._OCellAreaCursor.Show(wall.Entity, a);
                    if (!level._OCellAreaCursor.IsValid) continue;
                    level._OCellAreaCursor.Show(wall.Entity, new Point(a.X + 1, a.Y));
                    if (level._OCellAreaCursor.IsValid) { _wallA = a; found = true; }
                }
            level._OCellAreaCursor.Hide();
            if (!found) { Log.Error("UiTest: FAIL wall test: no two free cells for walls"); return; }
            _wallRefusedBefore = BuildOverlapGuard.Refused;
            int ghosts0 = UI.PendingBuildGhosts.Count;
            void Place(Point cell)
            {
                level._CurrentCommand = wall;
                level._WasCurrentCommandActivated = false;
                level._MouseCell = cell;
                level._MouseWorldPosition = DXWorldGrid.PointFromCell_Center(cell);
                level._CurrentTarget.Clear();
                level._OCellAreaCursor.Show(wall.Entity, cell);
                level._CurrentTarget.set_CellArea(Rectangle.Truncate(level._OCellAreaCursor.Area));
                level._OCellAreaCursor.Hide();
                level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: true);
            }
            Log.Info("UiTest: wall test places walls at " + _wallA + " (twice more) and next to it, while paused");
            Place(_wallA);
            Place(_wallA);
            Check("wall: a second wall on the same pending cell is refused at the click", UI.PendingBuildGhosts.Count == ghosts0 + 1, "ghosts " + (UI.PendingBuildGhosts.Count - ghosts0));
            UI.PendingBuildGhosts.SkipOverlapCheck = true; // as another player's order in the same tick: only the simulation can refuse it
            Place(_wallA);
            Place(new Point(_wallA.X + 1, _wallA.Y));
            level._CurrentCommand = null;
            level.CancelSelectingTarget();
            level.CenterCameraAtCell(_wallA, 14);
            Log.Info("UiTest: wall test: " + (UI.PendingBuildGhosts.Count - ghosts0) + " ghost(s) on screen while paused (screenshot now)");
            _wallStep = 1;
            _wallFrames = 300; // ~5 s paused for a screenshot of the ghosts
        }

        private static void WallFrame()
        {
            if (_wallStep == 0 || --_wallFrames > 0) return;
            if (_wallStep == 1)
            {
                Check("wall: ghosts show while paused", UI.PendingBuildGhosts.Count >= 3, "ghosts " + UI.PendingBuildGhosts.Count);
                Check("wall: nothing is built while paused", WallsAt(_wallA) == 0, "walls at A " + WallsAt(_wallA));
                if (_wallOwnPause) Net.PauseVote.SetPausedDirect(DXGame.Current, false);
                _wallStep = 2;
                _wallFrames = 180;
                return;
            }
            if (DXGame.Current.Paused) { _wallFrames = 180; return; } // the players unpause (PauseKey again); check 180 frames after
            _wallStep = 0;
            int a = WallsAt(_wallA), b = WallsAt(new Point(_wallA.X + 1, _wallA.Y));
            Check("wall: exactly one wall on A (no walls on top of each other)", a == 1, "walls at A " + a);
            Check("wall: the wall next to it stands", b == 1, "walls at A+1 " + b);
            Check("wall: the simulation refused the order that passed the click", BuildOverlapGuard.Refused > _wallRefusedBefore, "refused " + (BuildOverlapGuard.Refused - _wallRefusedBefore));
        }

        // ---------------- RemoteGhostTest ----------------
        // Teammates' building ghosts (UI.PendingBuildGhosts, 2026-12-04). Two parts, on two windows:
        //  run-tests -Actions "N:2:RemoteGhostTest"          window 2 places a building (2x2 or bigger if it can) near its
        //                                                    Command Center, paused or not, through the normal click path;
        //                    "N:2:RemoteGhostTest-occupied"  the same on the Command Center's own cell (the game refuses it
        //                                                    when the order is applied: the ghost goes at that tick all the same);
        //  run-tests -Actions "N+2:1:RemoteGhostCheck"        window 1 checks that the teammate's ghost shows now, then, once
        //                                                    the game runs, that it goes: "-applied" (default: its order, built
        //                                                    or refused, took it away), "-expired" (the order never came: gone
        //                                                    10 s after unpausing) or "-none" (versus: an enemy's placement never shows).

        //                    "N:2:RemoteGhostTest-<Type>"    a building whose type name contains <Type> (e.g. -House, -Tent,
        //                                                    -Tower: to see a real sprite; the log lists the types offered).
        // The placer writes remoteghost-placed.txt (shared mod folder); a "-none" check waits for it, any check waits up to
        // 20 s for the ghost, so the -Actions times need no exact gap.

        private static int _ghostCheckStep;
        private static string _ghostExpect;
        private static long _ghostAppliedBefore, _ghostExpiredBefore, _ghostClearedBefore;
        private static readonly Stopwatch GhostUnpaused = new Stopwatch();
        private static readonly Stopwatch GhostWait = new Stopwatch();
        private static string _ghostPlacePending;

        private static string PlacedMarker => Path.Combine(ModEntry.DataPath, "remoteghost-placed.txt");

        /// <summary>
        /// Place as the local player clicks: with our own settlement loaded (its power and influence area; 2026-12-04 versus:
        /// the check ran against the other settlement's grid and found no place). Retried next frame while a tick runs.
        /// </summary>
        private static void RemoteGhostPlace(string mode)
        {
            _ghostPlacePending = null;
            if (!Settlements.Economy.RunAsLocalInput(() => RemoteGhostPlaceCore(mode))) _ghostPlacePending = mode ?? "";
        }

        private static void RemoteGhostPlaceCore(string mode)
        {
            var level = ZXSystem_GameLevel.get_Current();
            int own = Settlements.Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            var cc = DXGame.Current.Entities.OfType<CommandCenter>()
                .Where(e => !e.Disposed && e.Team == ZXTeamType.Player && (!Settlements.Settlements.Active || Settlements.Settlements.OwnerOf(e) == own))
                .OrderBy(e => e.ID).FirstOrDefault();
            if (level == null || cc == null)
            {
                // A save made for one settlement (alphabeta12) has one Command Center; co-op and versus tests need a new map,
                // where the generator gives every settlement its own (AutoSessionSave=newmap:..., AutoSessionMode=coop/versus).
                Log.Error("UiTest: FAIL remote ghost test: no own Command Center (settlement " + own + ", start cells " + string.Join(" ", Settlements.Settlements.StartCells)
                    + "): for co-op or versus use a new map (AutoSessionSave=newmap:1,0,2;AutoSessionMode=coop;AutoSessionSettlements=1,2)");
                return;
            }
            CSelectable.UnSelectAll();
            cc.get_CSelectable().Selected = true;
            level.UpdateCommands();
            List<Build> builds = cc.get_CCommandable()?.AvailableCommands?.OfType<Build>().Where(b => b.Entity != null).ToList() ?? new List<Build>();
            Log.Info("UiTest: remote ghost test: buildings offered: " + string.Join(", ", builds.OrderBy(b => b.ID).Select(b => b.Entity.GetType().Name + " " + b.Entity.CellSize.Width + "x" + b.Entity.CellSize.Height)));
            string wanted = mode == "occupied" ? "" : (mode ?? "");
            if (wanted != "")
            {
                builds = builds.Where(b => b.Entity.GetType().Name.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (builds.Count == 0) { Log.Error("UiTest: FAIL remote ghost test: no building type containing \"" + wanted + "\" is offered"); return; }
            }
            // A building of 2x2 or more first (its picture is the point of the ghost), the smallest first; a wall otherwise.
            List<Build> order = builds.Where(b => b.Entity.CellSize.Width >= 2).OrderBy(b => b.Entity.CellSize.Width * b.Entity.CellSize.Height).ThenBy(b => b.ID)
                .Concat(builds.Where(b => b.Entity.CellSize.Width < 2).OrderBy(b => b.ID)).ToList();
            if (order.Count == 0) { Log.Error("UiTest: FAIL remote ghost test: the Command Center offers no building"); return; }
            Build build = null;
            Point cell = Point.Empty;
            if (mode == "occupied")
            {
                build = order[0];
                cell = cc.Cell; // the Command Center stands there: the game refuses the order when it is applied
            }
            else
            {
                // Rings around the own Command Center, nearest first (a fresh map has energy only close to it: 2026-12-04 the
                // old search started 6 cells out on one side and found nothing on newmap). The game's own placement check, on
                // the main thread, before any order exists.
                string lastReason = null;
                foreach (Build b in order)
                {
                    for (int r = 2; r <= 25 && build == null; r++)
                        foreach (Point a in Ring(cc.Cell, r))
                        {
                            if (!ShowCursor(level, b.Entity, a)) { lastReason = ZXEntity.MessageForCannotBuildInCurrentCell ?? lastReason; continue; }
                            build = b; cell = a;
                            break;
                        }
                    if (build != null) break;
                }
                level._OCellAreaCursor.Hide();
                if (build == null) { Log.Error("UiTest: FAIL remote ghost test: no free place for a building within 25 cells of the Command Center at " + cc.Cell + " (last reason: " + (lastReason ?? "none") + ")"); return; }
            }
            level._CurrentCommand = build;
            level._WasCurrentCommandActivated = false;
            level._MouseCell = cell;
            level._MouseWorldPosition = DXWorldGrid.PointFromCell_Center(cell);
            level._CurrentTarget.Clear();
            ShowCursor(level, build.Entity, cell);
            level._CurrentTarget.set_CellArea(Rectangle.Truncate(level._OCellAreaCursor.Area));
            Log.Info("UiTest: remote ghost test: target cell area " + level._CurrentTarget.get_CellArea());
            level._OCellAreaCursor.Hide();
            int before = UI.PendingBuildGhosts.CountOf(Net.Lockstep.LocalPlayer);
            level.OnSelectedTargetForCurrentCommand(alertWhenAllSelected: true);
            level._CurrentCommand = null;
            level.CancelSelectingTarget();
            level.CenterCameraAtCell(cell, 14);
            Log.Info("UiTest: remote ghost test: player " + Net.Lockstep.LocalPlayer + " placed " + build.Entity.GetType().Name + " (" + build.Entity.CellSize.Width + "x" + build.Entity.CellSize.Height
                + ") at " + cell + (mode == "occupied" ? " on the Command Center (to be refused)" : "") + (DXGame.Current.Paused ? ", paused" : ", running"));
            Check("remote ghost: our own ghost shows at the click", UI.PendingBuildGhosts.CountOf(Net.Lockstep.LocalPlayer) == before + 1, "own ghosts " + (UI.PendingBuildGhosts.CountOf(Net.Lockstep.LocalPlayer) - before));
            try { File.WriteAllText(PlacedMarker, Net.Lockstep.LocalPlayer + " " + build.Entity.GetType().Name + " " + cell); } catch { }
        }

        /// <summary>
        /// The game's placement cursor on a cell, twice: the first Show after another building keeps the old size's left edge
        /// (SetCell runs before the size is set), the second centres it as the game's cursor stands while the mouse moves.
        /// </summary>
        private static bool ShowCursor(ZXSystem_GameLevel level, ZXEntity entity, Point cell)
        {
            level._OCellAreaCursor.Show(entity, cell);
            level._OCellAreaCursor.Show(entity, cell);
            return level._OCellAreaCursor.IsValid;
        }

        /// <summary>The cells at distance r (a square ring) around c, in a fixed order.</summary>
        private static IEnumerable<Point> Ring(Point c, int r)
        {
            for (int dx = -r; dx <= r; dx++) { yield return new Point(c.X + dx, c.Y + r); yield return new Point(c.X + dx, c.Y - r); }
            for (int dy = -r + 1; dy <= r - 1; dy++) { yield return new Point(c.X + r, c.Y + dy); yield return new Point(c.X - r, c.Y + dy); }
        }

        private static void RemoteGhostCheckStart(string expect)
        {
            _ghostExpect = string.IsNullOrEmpty(expect) ? "applied" : expect;
            Log.Info("UiTest: remote ghost check (expect " + _ghostExpect + "): " + UI.PendingBuildGhosts.RemoteCount + " teammate ghost(s) on screen" + (DXGame.Current?.Paused == true ? ", paused" : ", running")
                + "; shown so far " + UI.PendingBuildGhosts.RemoteShown + ", applied " + UI.PendingBuildGhosts.RemoteApplied + ", expired " + UI.PendingBuildGhosts.RemoteExpired + "; waiting for the placement");
            _ghostAppliedBefore = UI.PendingBuildGhosts.RemoteApplied;
            _ghostExpiredBefore = UI.PendingBuildGhosts.RemoteExpired;
            _ghostClearedBefore = UI.PendingBuildGhosts.RemoteCleared;
            GhostUnpaused.Reset();
            GhostWait.Restart();
            _ghostCheckStep = 10; // wait for the ghost (or, for -none, for the placer's marker)
        }

        private static bool PlacedMarkerFresh()
        {
            try { return File.Exists(PlacedMarker) && (DateTime.Now - File.GetLastWriteTime(PlacedMarker)).TotalMinutes < 5; }
            catch { return false; }
        }

        private static void RemoteGhostFrame()
        {
            if (_ghostPlacePending != null) RemoteGhostPlace(_ghostPlacePending);
            if (_ghostCheckStep == 0) return;
            if (_ghostCheckStep == 10)
            {
                if (_ghostExpect == "none")
                {
                    // Versus: nothing may ever show. Wait until the placer placed (its marker file), then 3 s for a stray hint.
                    if (!PlacedMarkerFresh()) { if (GhostWait.Elapsed.TotalSeconds < 60) return; _ghostCheckStep = 0; Check("remote ghost: the other window placed a building (marker)", false, "no remoteghost-placed.txt within 60 s"); return; }
                    if (GhostWait.Elapsed.TotalSeconds < 3) return;
                    if (!_markerSeenAt.HasValue) { _markerSeenAt = GhostWait.Elapsed.TotalSeconds; return; }
                    if (GhostWait.Elapsed.TotalSeconds - _markerSeenAt.Value < 3) return;
                    _ghostCheckStep = 0;
                    _markerSeenAt = null;
                    try { File.Delete(PlacedMarker); } catch { }
                    int n0 = UI.PendingBuildGhosts.RemoteCount;
                    Check("remote ghost: an enemy's placement shows no ghost (versus)", n0 == 0 && UI.PendingBuildGhosts.RemoteShown == 0, "teammate ghosts " + n0 + ", shown " + UI.PendingBuildGhosts.RemoteShown);
                    return;
                }
                int n = UI.PendingBuildGhosts.RemoteCount;
                if (n == 0 && GhostWait.Elapsed.TotalSeconds < 20) return;
                try { File.Delete(PlacedMarker); } catch { }
                Check("remote ghost: the teammate's placement shows as a ghost (after " + GhostWait.Elapsed.TotalSeconds.ToString("0.0") + " s)", n >= 1, "teammate ghosts " + n + " after 20 s");
                _ghostCheckStep = n >= 1 ? 1 : 0;
                return;
            }
            if (DXGame.Current?.Paused == true) { GhostUnpaused.Stop(); return; }
            GhostUnpaused.Start();
            if (UI.PendingBuildGhosts.RemoteCount > 0)
            {
                if (GhostUnpaused.Elapsed.TotalSeconds < 15) return;
                _ghostCheckStep = 0;
                Check("remote ghost: the teammate's ghost goes once the game runs", false, "still " + UI.PendingBuildGhosts.RemoteCount + " after 15 s unpaused");
                return;
            }
            _ghostCheckStep = 0;
            long applied = UI.PendingBuildGhosts.RemoteApplied - _ghostAppliedBefore, expired = UI.PendingBuildGhosts.RemoteExpired - _ghostExpiredBefore;
            long cleared = UI.PendingBuildGhosts.RemoteCleared - _ghostClearedBefore;
            string detail = "applied " + applied + ", expired " + expired + ", cleared by a load " + cleared + ", after " + GhostUnpaused.Elapsed.TotalSeconds.ToString("0.0") + " s unpaused";
            if (_ghostExpect == "expired") Check("remote ghost: a refused placement's ghost expires (" + detail + ")", expired >= 1 && applied == 0 && GhostUnpaused.Elapsed.TotalSeconds >= 9, detail);
            else if (cleared >= 1 && applied == 0 && expired == 0) Check("remote ghost: the teammate's ghost was cleared by a level load (resync) (" + detail + ")", true, detail);
            else Check("remote ghost: the applied order takes over the teammate's ghost (" + detail + ")", applied >= 1 && expired == 0, detail);
        }

        private static double? _markerSeenAt;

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
