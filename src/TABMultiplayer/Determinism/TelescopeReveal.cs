using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Commands;
using ZX.Entities;
using ZX.Systems;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// The Great Telescope ("The Silent Beholder", a Command Center upgrade) reveals the whole map. The game sets that
    /// flag (ZXLevelState.ShowFullMap) in CommandCenter.OnUpdateSceneObject: render code, run per drawn frame and only for
    /// entities on screen. So in a multiplayer game only the PC whose camera showed the finished telescope got the map
    /// (user 2026-12-06: the partner got it, the builder not), and since the simulation reads the flag (the fog layers in
    /// SysMiniMapUpdater.UpdateShadow/OnFinishUpdate, and FogEnabled that ZXSystem_GameLevel.OnStartFrame turns off from
    /// it: zombies that wake when watched, building on explored cells) the PCs desynced shortly after.
    ///
    /// The same render code also switched the Command Center's rotating sprite to the telescope, which the simulation's
    /// CRotatingEngine reads (seeded random draws on its frame count): a second desync at a different tick per PC.
    ///
    /// Now, in a deterministic game, those render writes do nothing; between two ticks, on every PC at the same moment and
    /// from simulation data only, the sprite follows TelescopeEnabled and the flag is set once a standing Command Center's
    /// telescope is finished.
    ///  - Co-op (fog shared): the whole map for everyone, as in the single-player game.
    ///  - Versus (own fog per settlement, VersusFog): the simulation's flag is not set, only the builder's screen shows
    ///    the whole map (VersusFog asks <see cref="Finished"/> for the own settlement). An opponent's telescope does not
    ///    lift the fog of the other settlements.
    /// </summary>
    internal static class TelescopeReveal
    {
        private static bool SessionGame => DeterministicClock.Enabled && DXGame.IsIADeterministic && !DXGame.IsInDesigner;

        /// <summary>A standing Command Center with a finished telescope, of settlement <paramref name="settlement"/> (0 = any).</summary>
        public static bool Finished(int settlement)
        {
            HashSet<DXEntity> ccs = DXGame.Current?.EntitiesOfTypeSet<CommandCenter>();
            if (ccs == null) return false;
            foreach (DXEntity e in ccs) // only a yes/no comes out: the order does not matter
            {
                if (!(e is CommandCenter cc) || cc.Disposed || !cc.TelescopeEnabled || cc.IsBeingBuilt) continue;
                ZX.Components.CLife life = cc.get_CLife();
                if (life != null && !life.IsAlive) continue;
                if (settlement > 0 && Settlements.Settlements.OwnerOf(cc) != settlement) continue;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Between two ticks (frame start, before the orders), on every PC: reads only simulation state, so every PC
        /// reveals at the same tick. Once revealed it stays, as in the game.
        /// </summary>
        public static void CheckBetweenTicks()
        {
            try
            {
                ZXLevelState level = ZXLevelState.get_Current();
                if (level == null) return;
                TestTelescope();
                SyncEngines();
                if (!level.ShowFullMap && !Settlements.VersusRules.On && Finished(0))
                {
                    level.ShowFullMap = true;
                    Log.Info("TelescopeReveal: the Great Telescope is finished: the whole map for everyone (tick " + DeterministicClock.Ticks + ")");
                }
                if (!level.ShowFullMap) return;
                // What ZXSystem_GameLevel.OnStartFrame does from the flag, here at the same moment on every PC.
                SysMiniMapUpdater mm = DXSystem.Get<SysMiniMapUpdater>();
                if (mm != null && (mm.FogEnabled || mm.ShadowEnabled))
                {
                    mm.ShadowEnabled = false;
                    mm.FogEnabled = false;
                }
            }
            catch (Exception ex) { Log.Error("TelescopeReveal failed", ex); }
        }

        /// <summary>
        /// The Command Center's rotating part: "@Telescope" once it has the telescope, else "@Engine". The game switches it
        /// in the same render code, and CRotatingEngine.OnUpdate (simulation) draws seeded random numbers on the frame count
        /// of that sprite: switched at a different tick per PC, the random draws went apart a minute later (test 2026-12-06).
        /// Here, between two ticks, on every PC at once. Each Command Center on its own: the order does not matter.
        /// </summary>
        private static void SyncEngines()
        {
            HashSet<DXEntity> ccs = DXGame.Current?.EntitiesOfTypeSet<CommandCenter>();
            if (ccs == null) return;
            foreach (DXEntity e in ccs)
            {
                if (!(e is CommandCenter cc) || cc.Disposed || !cc.InScene || !(cc.SceneObject is DXObject_ProjectClip)) continue;
                ZX.Components.CRotatingEngine engine = cc._RotatingEngine;
                if (engine == null) continue;
                string want = cc.TelescopeEnabled ? "@Telescope" : "@Engine";
                if (engine.EngineName == want) continue;
                engine.EngineName = want;
                engine.UpdateEngine();
            }
        }

        /// <summary>
        /// Test (ini TestTelescopeAtTick, the same in every window): from that tick, settlement 2's first Command Center
        /// (without settlements: the first one) gets the telescope the way the game's order does (Build.PerformBuild), and
        /// its construction is put at 99% so it finishes in about a second. Between two ticks, from simulation data only.
        /// </summary>
        private static void TestTelescope()
        {
            int at = DeterminismTest.CurrentConfig?.TestTelescopeAtTick ?? 0;
            if (at <= 0 || DeterministicClock.Ticks < at) return;
            int settlement = Settlements.Settlements.Active ? 2 : 0;
            CommandCenter cc = null;
            foreach (DXEntity e in DXGame.Current.EntitiesOfType(typeof(CommandCenter)))
                if (e is CommandCenter c && !c.Disposed && (settlement == 0 || Settlements.Settlements.OwnerOf(c) == settlement) && (cc == null || c.ID < cc.ID)) cc = c;
            if (cc == null) return;
            if (!cc.TelescopeEnabled)
            {
                Build.PerformBuild(cc, default(ZXCommandTarget), typeof(TheGreatTelescope), false, false, null);
                Log.Info("TelescopeReveal: test builds the Great Telescope on Command Center #" + cc.ID + " (settlement " + Settlements.Settlements.OwnerOf(cc) + ") at tick " + DeterministicClock.Ticks);
            }
            ZX.Components.CBuildable b = cc.GetComponent<ZX.Components.CBuildable>();
            if (b != null && b.BuildingFactor < 0.99f) b.BuildingFactor = 0.99f;
        }

        /// <summary>The render code's write: kept in single player, dropped in a deterministic game.</summary>
        public static void RenderWrite(ZXLevelState level, bool value)
        {
            if (SessionGame) return;
            level.ShowFullMap = value;
        }

        /// <summary>The render code's engine switch: kept in single player, done by <see cref="SyncEngines"/> in a deterministic game.</summary>
        public static void RenderEngineName(ZX.Components.CRotatingEngine engine, string name)
        {
            if (SessionGame) return;
            engine.EngineName = name;
        }

        public static void RenderUpdateEngine(ZX.Components.CRotatingEngine engine)
        {
            if (SessionGame) return;
            engine.UpdateEngine();
        }

        [HarmonyPatch(typeof(CommandCenter), "OnUpdateSceneObject")]
        private static class RenderWritePatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var map = new Dictionary<MethodInfo, MethodInfo>
                {
                    { AccessTools.PropertySetter(typeof(ZXLevelState), nameof(ZXLevelState.ShowFullMap)), AccessTools.Method(typeof(TelescopeReveal), nameof(RenderWrite)) },
                    { AccessTools.PropertySetter(typeof(ZX.Components.CRotatingEngine), nameof(ZX.Components.CRotatingEngine.EngineName)), AccessTools.Method(typeof(TelescopeReveal), nameof(RenderEngineName)) },
                    { AccessTools.Method(typeof(ZX.Components.CRotatingEngine), nameof(ZX.Components.CRotatingEngine.UpdateEngine)), AccessTools.Method(typeof(TelescopeReveal), nameof(RenderUpdateEngine)) },
                };
                var found = new HashSet<MethodInfo>();
                foreach (CodeInstruction ins in instructions)
                {
                    if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) && ins.operand is MethodInfo m && map.TryGetValue(m, out MethodInfo to))
                    {
                        ins.opcode = OpCodes.Call;
                        ins.operand = to;
                        found.Add(m);
                    }
                    yield return ins;
                }
                foreach (MethodInfo m in map.Keys)
                    if (!found.Contains(m)) Log.Error("TelescopeReveal: no call to " + m.Name + " found in CommandCenter.OnUpdateSceneObject");
            }
        }
    }
}
