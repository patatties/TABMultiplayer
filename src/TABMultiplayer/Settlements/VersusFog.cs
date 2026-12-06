using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Reflection.Emit;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Components;
using ZX.Entities;
using ZX.GameSystems;
using ZX.Systems;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// Own fog of war per settlement in versus (user, 2026-12-01; co-op shares it). Display only: the game's own fog
    /// layers (SysMiniMapUpdater.LayerShadow "watched now", LayerFog "explored") stay the union of everyone's vision,
    /// because the simulation reads them (zombies that wake up when watched, building only on explored cells, ...).
    /// For the screen, the local settlement gets its own two layers, rebuilt every few frames on the main thread from
    /// its own watchers with the game's own rule, and everything that only draws or handles the mouse reads those:
    /// the minimap's fog and shadow images (also the world's fog overlay), minimap dots, zombies fading out when not
    /// watched, life meters, what can be selected or hovered, the building cursor. The other settlements' vision lights
    /// are not drawn, and their units outside the own vision are hidden (also on the minimap).
    /// </summary>
    internal static class VersusFog
    {
        private const int Unexplored = -16777216;      // the game's value in LayerFog
        private static int[] _shadow, _fog, _work;
        private static SysMiniMapUpdater _owner;
        private static int _frame;

        public static bool Active => (VersusRules.On || Spectating) && OwnSettlement > 0 && SysMiniMapUpdater.Current != null && SysMiniMapUpdater.Current.FogEnabled;

        /// <summary>Spectator (phase E): the own settlement has fallen; the whole map and everyone are visible.</summary>
        public static bool Spectating => Settlements.Active && (Defeat.HasFallen(OwnSettlement) || Net.Replay.Playing); // a replay is watched as a spectator

        private static int OwnSettlement => Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);

        public static void Reset()
        {
            _shadow = _fog = _work = null;
            _owner = null;
        }

        // ---------------- the local layers ----------------

        private static bool Ready(SysMiniMapUpdater mm)
        {
            if (mm == null || mm.LayerShadow == null) return false;
            int n = mm.LayerShadow.Length;
            if (!ReferenceEquals(mm, _owner) || _shadow == null || _shadow.Length != n)
            {
                _owner = mm;
                _shadow = new int[n];
                _work = new int[n];
                _fog = new int[n];
                for (int i = 0; i < n; i++) { _shadow[i] = SysMiniMapUpdater._ColorShadow; _fog[i] = Unexplored; }
            }
            return true;
        }

        /// <summary>Main thread, every few frames: the own settlement's vision (the game's UpdateShadow, own watchers only).</summary>
        private static void Rebuild(SysMiniMapUpdater mm)
        {
            if (!Ready(mm)) return;
            int own = OwnSettlement;
            int[] work = _work;
            // The whole map: a spectator, the level's own reveal, or the own settlement's finished Great Telescope (versus:
            // only the builder's screen; the simulation's flag stays off, Determinism.TelescopeReveal).
            bool full = ZXLevelState.get_Current()?.ShowFullMap == true || Spectating || Determinism.TelescopeReveal.Finished(own);
            int fill = full ? 0 : SysMiniMapUpdater._ColorShadow;
            for (int i = 0; i < work.Length; i++) work[i] = fill;
            if (full) for (int i = 0; i < _fog.Length; i++) _fog[i] = 0;
            if (!full)
            {
                foreach (CMapWatcher w in DXGame.Current.ComponentsOfType<CMapWatcher>())
                {
                    if (!(w.Entity is ZXEntity z) || !z.Enabled || z.Team != ZXTeamType.Player || Settlements.OwnerOf(z) != own) continue;
                    CLife life = z.get_CLife();
                    if (life != null && !life.IsAlive) continue;
                    Watch(work, z.Cell, w.Params.WatchRange + z.RangeBonus + ZXLevelExtension.get_Current().ExtraBonusWatchRadius, w.Params.WatchThroughOpaque);
                }
            }
            _work = _shadow;
            _shadow = work;
            mm.LayerShadowUpdated = true;
            mm.LayerFogUpdated = true;
        }

        /// <summary>The game's UpdateEntityWatch, into the local layers.</summary>
        private static void Watch(int[] shadow, Point position, int watchRange, bool ignoreOpaque)
        {
            int n = DXWorldGrid.NCells;
            watchRange++;
            int r2 = watchRange * watchRange;
            int maxOpaque = ZXLevelExtension.get_Current().MaxOpaqueCellsVisible;
            Point dest = default;
            for (int i = -watchRange; i <= watchRange; i++)
            {
                int y = position.Y + i;
                if (y < 0 || y >= n) continue;
                dest.Y = y;
                int ii = i * i;
                for (int j = -watchRange; j <= watchRange; j++)
                {
                    int x = position.X + j;
                    if (x < 0 || x >= n || ii + j * j >= r2) continue;
                    dest.X = x;
                    int idx = y * n + x;
                    bool dark = shadow[idx] != 0, unexplored = _fog[idx] != 0;
                    if (!dark && !unexplored) continue;
                    if (!ignoreOpaque && !DXWorldGrid.IsCellVisibleThoughOpaqueFrom(position, dest, 2u, maxOpaque)) continue;
                    shadow[idx] = 0;
                    _fog[idx] = 0;
                }
            }
        }

        [HarmonyPatch(typeof(DXGame), "RenderFrame")]
        private static class RebuildPatch
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                if (!Active || !Determinism.DeterminismTest.LevelReady || ++_frame % 8 != 0) return;
                try { Rebuild(SysMiniMapUpdater.Current); }
                catch (Exception ex) { Log.Error("VersusFog: rebuilding the own fog failed", ex); }
            }
        }

        // ---------------- what the screen reads ----------------

        public static bool IsCellWatched(SysMiniMapUpdater mm, int x, int y)
        {
            if (!Active || !Built(mm)) return mm.IsCellWatched(x, y);
            int i = y * DXWorldGrid.NCells + x;
            return i >= 0 && i < _shadow.Length && _shadow[i] != SysMiniMapUpdater._ColorShadow;
        }

        public static bool IsCellWatchedP(SysMiniMapUpdater mm, Point cell) => IsCellWatched(mm, cell.X, cell.Y);

        public static bool IsCellExplored(SysMiniMapUpdater mm, int x, int y)
        {
            if (!Active || !Built(mm)) return mm.IsCellExplored(x, y);
            int i = y * DXWorldGrid.NCells + x;
            return i >= 0 && i < _fog.Length && _fog[i] != Unexplored;
        }

        public static bool IsCellExploredP(SysMiniMapUpdater mm, Point cell) => IsCellExplored(mm, cell.X, cell.Y);

        public static int[] ShadowLayer(SysMiniMapUpdater mm) => Active && Built(mm) ? _shadow : mm.LayerShadow;
        public static int[] FogLayer(SysMiniMapUpdater mm) => Active && Built(mm) ? _fog : mm.LayerFog;

        /// <summary>Readers (any thread): the local layers exist for this map (they are only made on the main thread).</summary>
        private static bool Built(SysMiniMapUpdater mm) => mm != null && ReferenceEquals(mm, _owner) && _shadow != null && _fog != null && mm.LayerShadow != null && _shadow.Length == mm.LayerShadow.Length;

        /// <summary>Display and mouse code: its fog reads go to the local layers (rewritten calls; the checks are inlined).</summary>
        [HarmonyPatch]
        private static class DisplayReadsPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(ZX.GUI.OMiniMap), nameof(ZX.GUI.OMiniMap.UpdateLayerShadow));
                yield return AccessTools.Method(typeof(ZX.GUI.OMiniMap), nameof(ZX.GUI.OMiniMap.UpdateLayerFog));
                yield return AccessTools.Method(typeof(SysMiniMapUpdater), nameof(SysMiniMapUpdater.UpdateEntitiesOnMiniMap));
                yield return AccessTools.Method(typeof(ZXEntity), "OnUpdate");
                yield return AccessTools.Method(typeof(CInvisibleWhenNotWatched), nameof(CInvisibleWhenNotWatched.SetVisibility));
                yield return AccessTools.Method(typeof(CInvisibleWhenNotWatched), nameof(CInvisibleWhenNotWatched.Entity_EventOnUpdate));
                yield return AccessTools.Method(typeof(CLife), nameof(CLife.OnUpdateSceneObjectParallel));
                yield return AccessTools.PropertyGetter(typeof(CSelectable), nameof(CSelectable.CanBeSelectedOnMap));
                yield return AccessTools.Method(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.OnStartFrame));
                yield return AccessTools.Method(typeof(ZX.GUI.OCellAreaCursor), nameof(ZX.GUI.OCellAreaCursor.UpdateEntity));
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            {
                var map = new Dictionary<MethodInfo, MethodInfo>
                {
                    { AccessTools.Method(typeof(SysMiniMapUpdater), nameof(SysMiniMapUpdater.IsCellWatched), new[] { typeof(int), typeof(int) }), AccessTools.Method(typeof(VersusFog), nameof(IsCellWatched)) },
                    { AccessTools.Method(typeof(SysMiniMapUpdater), nameof(SysMiniMapUpdater.IsCellWatched), new[] { typeof(Point) }), AccessTools.Method(typeof(VersusFog), nameof(IsCellWatchedP)) },
                    { AccessTools.Method(typeof(SysMiniMapUpdater), nameof(SysMiniMapUpdater.IsCellExplored), new[] { typeof(int), typeof(int) }), AccessTools.Method(typeof(VersusFog), nameof(IsCellExplored)) },
                    { AccessTools.Method(typeof(SysMiniMapUpdater), nameof(SysMiniMapUpdater.IsCellExplored), new[] { typeof(Point) }), AccessTools.Method(typeof(VersusFog), nameof(IsCellExploredP)) },
                };
                FieldInfo shadow = AccessTools.Field(typeof(SysMiniMapUpdater), nameof(SysMiniMapUpdater.LayerShadow));
                FieldInfo fog = AccessTools.Field(typeof(SysMiniMapUpdater), nameof(SysMiniMapUpdater.LayerFog));
                int n = 0;
                foreach (CodeInstruction ins in instructions)
                {
                    if (ins.operand is MethodInfo m && map.TryGetValue(m, out MethodInfo to)) { ins.opcode = OpCodes.Call; ins.operand = to; n++; }
                    else if (ins.opcode == OpCodes.Ldfld && Equals(ins.operand, shadow)) { ins.opcode = OpCodes.Call; ins.operand = AccessTools.Method(typeof(VersusFog), nameof(ShadowLayer)); n++; }
                    else if (ins.opcode == OpCodes.Ldfld && Equals(ins.operand, fog)) { ins.opcode = OpCodes.Call; ins.operand = AccessTools.Method(typeof(VersusFog), nameof(FogLayer)); n++; }
                    yield return ins;
                }
                if (n == 0) Log.Error("VersusFog: no fog read found in " + original.DeclaringType?.Name + "." + original.Name);
            }
        }

        // ---------------- the other settlements ----------------

        private static bool Foreign(DXEntity e)
        {
            int s = Settlements.OwnerOf(e);
            return s > 0 && s != OwnSettlement;
        }

        /// <summary>The other settlements' vision lights are not drawn.</summary>
        [HarmonyPatch(typeof(CMapWatcher), nameof(CMapWatcher.Entity_EventOnUpdate))]
        private static class LightPatch
        {
            [HarmonyPostfix]
            private static void Postfix(CMapWatcher __instance)
            {
                if (Active && !Spectating && __instance._OLight != null && Foreign(__instance.Entity)) __instance._OLight.Visible = false;
            }
        }

        [HarmonyPatch(typeof(CMapWatcher), nameof(CMapWatcher.Current_EventPreRender))]
        private static class LightRenderPatch
        {
            [HarmonyPostfix]
            private static void Postfix(CMapWatcher __instance)
            {
                if (Active && !Spectating && __instance._OLight != null && Foreign(__instance.Entity)) __instance._OLight.SkipRenderingInNextFrame = true;
            }
        }

        private static readonly HashSet<ulong> Hidden = new HashSet<ulong>();

        /// <summary>Colors' pass (main thread, every 10th frame): another settlement's unit is only seen where the own settlement sees.</summary>
        public static void UpdateForeign(ZXEntity e, DXObject o)
        {
            if (!Active || !(e is Unit) || !Foreign(e)) return;
            bool seen = Spectating || IsCellWatched(SysMiniMapUpdater.Current, e.CellX, e.CellY);
            if (!seen && Hidden.Add(e.ID)) o.Opacity = 0f;
            else if (seen && Hidden.Remove(e.ID)) o.Opacity = 1f;
        }

        /// <summary>Minimap: another settlement's unit only where the own settlement sees it.</summary>
        public static bool HideOnMinimap(ZXEntity e) =>
            Active && !Spectating && e is Unit && Foreign(e) && !IsCellWatched(SysMiniMapUpdater.Current, e.CellX, e.CellY);
    }
}
