using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using DXVision;
using HarmonyLib;
using ZX.Behaviours;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Own simulation clock for deterministic mode (milestone 3, round 3). This is the core of lockstep:
    /// later the network decides when the next tick may run.
    ///
    /// Vanilla: a background task advances DXGame.GameTime in 4 ms wall-clock steps (with a load-
    /// dependent factor), a physics thread steps physics when GameTime crosses 83.33 ms, and the logic
    /// task runs ticks while GameTime >= LastGameTimeIAUpdate + 33.33. So the GameTime that logic and
    /// physics interpolation (DXPhysicBody.InterpolatedPosition, DXPhysicWorld.TimeBodyPosition) see
    /// depends on timing, and physics overlaps with the logic tick.
    ///
    /// Here, when DXGame.IsIADeterministic and OwnClock are on:
    ///  - LoadPhysics does not start the clock task or the physics thread;
    ///  - each frame (DXGame.SetCamera) GameTime moves to exactly LastGameTimeIAUpdate + one tick,
    ///    at most one tick per frame, paced by real time x GameSpeed;
    ///  - UpdatePhysics (already called from the frame in deterministic mode) first waits for the
    ///    logic tick, so physics never overlaps logic.
    /// </summary>
    internal static class DeterministicClock
    {
        // Same constant (and therefore same floating-point sum) as DXGame.UpdateGameLogic.
        private const double TickMs = 33.333333333333336;
        private const double MaxBacklogMs = 200;

        private static readonly Action<DXGame> WaitForGameLogic =
            AccessTools.MethodDelegate<Action<DXGame>>(AccessTools.Method(typeof(DXGame), "WaitForGameLogic"));

        private static readonly AccessTools.FieldRef<DXGame, Thread> PhysicsThread =
            AccessTools.FieldRefAccess<DXGame, Thread>("_ThreadPhysic");

        private static readonly AccessTools.FieldRef<DXGame, List<DXEntity>> EntityList =
            AccessTools.FieldRefAccess<DXGame, List<DXEntity>>("_Entities");

        private static readonly AccessTools.FieldRef<DXEntity, int> EntityIndex =
            AccessTools.FieldRefAccess<DXEntity, int>("_Index");

        private static readonly AccessTools.FieldRef<DXGame, Dictionary<Type, HashSet<DXEntity>>> EntitiesPerType =
            AccessTools.FieldRefAccess<DXGame, Dictionary<Type, HashSet<DXEntity>>>("_EntitiesPerType");

        private static readonly AccessTools.FieldRef<DXGame, Dictionary<Type, HashSet<DXComponent>>> ComponentsPerType =
            AccessTools.FieldRefAccess<DXGame, Dictionary<Type, HashSet<DXComponent>>>("_ComponentsPerType");

        internal static readonly AccessTools.FieldRef<List<DXEntity>[,]> EntitiesAtCell =
            AccessTools.StaticFieldRefAccess<List<DXEntity>[,]>(AccessTools.Field(typeof(DXWorldGrid), "_EntitiesAtCell"));

        private static readonly Stopwatch RealTime = Stopwatch.StartNew();
        private static double _lastFrameMs;
        private static double _backlogMs;
        private static bool _prepared;
        private static int _seed;

        public static bool Enabled { get; private set; }
        public static long Ticks;

        public static void Reset(bool enabled, int seed)
        {
            WaitForPendingTick(); // a new level never meets a running tick
            Enabled = enabled;
            _seed = seed;
            _prepared = false;
            _backlogMs = 0;
            CatchUpTicks = 0; _catchUpLogged = 0;
            _lastFrameMs = RealTime.Elapsed.TotalMilliseconds;
            Interlocked.Exchange(ref Ticks, 0);
        }

        /// <summary>
        /// Right before the first tick after a load:
        ///  - sort DXGame._Entities by ID. Loading fills it in a different order every time, and in
        ///    deterministic mode entities update in list order and share random generators.
        ///    Entities created later are appended in (deterministic) creation order.
        ///  - seed the AI behaviour random. Vanilla seeds it with level.ID, which is a new random ID
        ///    on every load (DXGuid.New).
        /// </summary>
        private static void PrepareFirstTick(DXGame game)
        {
            lock (DXGame.SyncLogic)
            {
                // The colonists' round-robin over the working buildings (which building the next walking worker goes to)
                // is a counter on the colonist system that is not saved and not reset by a level load: it went on from the
                // previous game in this process. After a resync the client had run a few ticks further than the host
                // before both loaded the host's save, so workers went to other buildings and the behaviour random drifted
                // apart (2026-12-02, alphabeta12: desync ~400 ticks after every reload). Every game starts it at 0.
                ZX.Systems.SysColonists colonists = ZX.Systems.SysColonists.get_Current();
                if (colonists != null) colonists._NWorkingBuilding = 0;

                List<DXEntity> list = EntityList(game);
                list.Sort((a, b) => a == null ? (b == null ? 0 : -1) : b == null ? 1 : a.ID.CompareTo(b.ID));
                // _Index is the search start for RemoveEntityFromList (it scans downwards from it).
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] != null) EntityIndex(list[i]) = i;
                }

                // EntitiesOfType / component lookups enumerate HashSets. Their order is insertion order,
                // which depends on the load order: re-insert in ID order.
                int sets = 0;
                foreach (HashSet<DXEntity> set in EntitiesPerType(game).Values)
                {
                    Reinsert(set, e => e?.ID ?? 0);
                    sets++;
                }
                foreach (HashSet<DXComponent> set in ComponentsPerType(game).Values)
                {
                    Reinsert(set, c => c?.Entity?.ID ?? 0);
                    sets++;
                }

                // Per-cell entity lists of the world grid (neighbour/target queries) are filled in load order too.
                int cells = 0;
                List<DXEntity>[,] grid = EntitiesAtCell();
                if (grid != null)
                {
                    foreach (List<DXEntity> cell in grid)
                    {
                        if (cell == null || cell.Count < 2) continue;
                        cell.Sort((a, b) => (a?.ID ?? 0).CompareTo(b?.ID ?? 0));
                        cells++;
                    }
                }

                // (Re-creating the native bodies in ID order was tried in round 7; it never matched any body and
                // turned out unnecessary once the level load itself was made deterministic. Removed.)
                int bodies = SequentialPhysics.SortBodies();

                DXBehaviour<BData>.Seed = _seed;
                Log.Info("DeterministicClock: sorted " + list.Count + " entities, " + sets + " per-type sets, "
                         + cells + " grid cells and " + bodies + " physics bodies by ID, behaviour seed = " + _seed);
            }
        }

        /// <summary>
        /// The render update (DXEntity.UpdateSceneObjectParallel) sets Position = Body.InterpolatedPosition, but only
        /// for entities on screen; off-screen entities keep the last physics position. The simulation reads Position
        /// everywhere, so units behaved differently depending on the camera. Before each tick, do it for every
        /// dynamic entity, in ID order, with the same GameTime the render update uses this frame. The render write
        /// then becomes a no-op (the setter ignores an unchanged value), so it no longer moves entities between
        /// grid cells from parallel threads either.
        /// </summary>
        internal static void InterpolateAllPositions(DXGame game)
        {
            List<DXEntity> list = EntityList(game);
            int n = list.Count;
            if (!ParallelZombies.Enabled || n < 4096)
            {
                for (int i = 0; i < n; i++) SetInterpolated(list[i]);
                return;
            }
            // Speed (2026-12-01): find the entities whose position changes on all cores (reads only), then set those
            // one by one in list order, as before. Setting moves an entity between grid cells (shared lists, order
            // matters); an unchanged value was a no-op anyway.
            if (_newPos.Length < n) { _newPos = new PointF[n * 2]; _moved = new bool[n * 2]; }
            PointF[] newPos = _newPos;
            bool[] moved = _moved;
            ParallelZombies.For(n, i =>
            {
                moved[i] = false;
                DXEntity e = list[i];
                if (e == null || e.Disposed || e.GetType() == typeof(DXEntity) || e.PhysicalType != DXBodyType.Dynamic) return;
                DXPhysicBody body = e.Body;
                if (body == null || body.Handle == IntPtr.Zero) return;
                try
                {
                    PointF p = body.InterpolatedPosition;
                    if (p == e.Position) return;
                    // Speed (2026-12-02): staying in its grid cell, the setter only writes the entity's own fields: here.
                    if (StaysInCell(e, p)) e.Position = p;
                    else { newPos[i] = p; moved[i] = true; }
                }
                catch { moved[i] = true; newPos[i] = PointF.Empty; } // let the one-by-one pass meet the failure, as before
            });
            long setStart = System.Diagnostics.Stopwatch.GetTimestamp();
            int setCount = 0;
            for (int i = 0; i < n; i++)
            {
                if (!moved[i]) continue;
                if (newPos[i] == PointF.Empty) { SetInterpolated(list[i]); continue; }
                try { list[i].Position = newPos[i]; }
                catch { /* same as the game's own render update, which ignores failures here */ }
            }
            if (Profiler.Enabled)
            {
                for (int i = 0; i < n; i++) if (moved[i]) setCount++;
                Profiler.Add("mod:clock step positions: set one by one", System.Diagnostics.Stopwatch.GetTimestamp() - setStart);
                Profiler.Count("positions set", setCount);
                Profiler.Count("entities scanned", n);
            }
        }

        /// <summary>
        /// True when setting <paramref name="p"/> keeps a one-cell entity in its grid cell: the Position setter then writes only
        /// the entity's own _Cell (unchanged) and _Position, and touches no shared cell list, so it may run on any thread
        /// in any order. Cell changes move the entity between shared lists and stay one by one in list order.
        /// </summary>
        internal static bool StaysInCell(DXEntity e, PointF p) => e.IsOneCellSize && DXWorldGrid.CellFromPoint(p) == e.Cell;

        private static PointF[] _newPos = new PointF[0];
        private static bool[] _pulled = new bool[0];
        private static bool[] _moved = new bool[0];

        private static void SetInterpolated(DXEntity e)
        {
            if (e == null || e.Disposed || e.GetType() == typeof(DXEntity) || e.PhysicalType != DXBodyType.Dynamic) return;
            DXPhysicBody body = e.Body;
            if (body == null || body.Handle == IntPtr.Zero) return;
            try
            {
                e.Position = body.InterpolatedPosition;
            }
            catch
            {
                // same as the game's own render update, which ignores failures here
            }
        }

        /// <summary>
        /// CSprite.CheckIfIsBeingPulled (a unit pushed by others switches to its walk animation and sets
        /// CMovable.MovementMode = Walk) is simulation logic, but the game calls it from the sprite's render update:
        /// only for units on screen, and only when their frame changes. In deterministic mode it runs here for every
        /// such sprite before each tick (simulation scope, ID order), and the render call is skipped.
        /// </summary>
        [ThreadStatic] private static bool _pulledCheckFromClock;

        private static void CheckPulledSprites(DXGame game)
        {
            List<DXEntity> list = EntityList(game);
            SimRandom.EnterLevelLoad(); // simulation scope
            _pulledCheckFromClock = true;
            try
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (!(list[i] is ZX.Entities.ZXEntity z) || z.Disposed) continue;
                    ZX.Components.CSprite sprite = z.get_CSprite();
                    if (sprite == null || z.get_Params() == null || !z.get_Params().CanBePulled) continue;
                    try
                    {
                        sprite.CheckIfIsBeingPulled();
                    }
                    catch
                    {
                        // the render update would have hit the same failure
                    }
                }
            }
            finally
            {
                _pulledCheckFromClock = false;
                SimRandom.ExitLevelLoad();
            }
        }

        /// <summary>
        /// CSprite._CurrentFactorFrame (how far the current animation is) is set by the sprite's render update, so only for
        /// units on screen; off screen it keeps an old value. The simulation reads it: CMovable's walking speed for units
        /// with a "bell" gait (CMovable._BellMovingFactor) and its jump height. So a unit walked at another speed when one
        /// player had it on screen (2026-11-30, found by replaying a fuzz-test recording with the camera on the units at
        /// one player only). Before each tick it is set here for every sprite, with the render's own formula and the same
        /// GameTime the render of this frame uses, so the render's write changes nothing.
        /// </summary>
        private static void UpdateSpriteFactorFrames(DXGame game)
        {
            int now = game.GameTimeInt;
            List<DXEntity> list = EntityList(game);
            for (int i = 0; i < list.Count; i++)
            {
                if (!(list[i] is ZX.Entities.ZXEntity z) || z.Disposed) continue;
                ZX.Components.CSprite sprite = z.get_CSprite();
                if (sprite == null) continue;
                try { sprite._CurrentFactorFrame = sprite._CurrentAnimation.GetFactorFrame(now - sprite._TimeAnimationStart); }
                catch { /* the render update would have hit the same failure */ }
            }
        }

        /// <summary>
        /// UpdateSpriteFactorFrames and CheckPulledSprites in one pass (speed, 2026-12-01: on a 512 map with ~22,000
        /// zombies the two separate passes looked up every sprite twice, ~18 ms per tick with the positions). Per entity
        /// the order is the same as before: its factor frame first, then its pulled check. Positions are all set before.
        /// </summary>
        private static void UpdateSprites(DXGame game)
        {
            int now = game.GameTimeInt;
            List<DXEntity> list = EntityList(game);
            int n = list.Count;
            if (ParallelZombies.Enabled && n >= 4096)
            {
                // Speed (2026-12-01): every sprite's own animation position on all cores (it only writes the sprite
                // itself), then the pulled checks (simulation logic) one by one in list order.
                if (_pulled.Length < n) _pulled = new bool[n * 2];
                bool[] pulled = _pulled;
                ParallelZombies.For(n, i =>
                {
                    pulled[i] = false;
                    if (!(list[i] is ZX.Entities.ZXEntity z) || z.Disposed) return;
                    ZX.Components.CSprite sprite = z.get_CSprite();
                    if (sprite == null) return;
                    try { sprite._CurrentFactorFrame = sprite._CurrentAnimation.GetFactorFrame(now - sprite._TimeAnimationStart); }
                    catch { /* the render update would have hit the same failure */ }
                    var p = z.get_Params();
                    pulled[i] = p != null && p.CanBePulled && PulledCheckActs(z, sprite);
                });
                SimRandom.EnterLevelLoad(); // simulation scope (the pulled check)
                _pulledCheckFromClock = true;
                try
                {
                    for (int i = 0; i < n; i++)
                    {
                        if (!pulled[i]) continue;
                        try { ((ZX.Entities.ZXEntity)list[i]).get_CSprite().CheckIfIsBeingPulled(); }
                        catch { /* the render update would have hit the same failure */ }
                    }
                }
                finally
                {
                    _pulledCheckFromClock = false;
                    SimRandom.ExitLevelLoad();
                }
                return;
            }
            SimRandom.EnterLevelLoad(); // simulation scope (the pulled check)
            _pulledCheckFromClock = true;
            try
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (!(list[i] is ZX.Entities.ZXEntity z) || z.Disposed) continue;
                    ZX.Components.CSprite sprite = z.get_CSprite();
                    if (sprite == null) continue;
                    try { sprite._CurrentFactorFrame = sprite._CurrentAnimation.GetFactorFrame(now - sprite._TimeAnimationStart); }
                    catch { /* the render update would have hit the same failure */ }
                    var p = z.get_Params();
                    if (p == null || !p.CanBePulled) continue;
                    try { sprite.CheckIfIsBeingPulled(); }
                    catch { /* the render update would have hit the same failure */ }
                }
            }
            finally
            {
                _pulledCheckFromClock = false;
                SimRandom.ExitLevelLoad();
            }
        }

        /// <summary>ini TestMergedClockStep (default on): measurement switch for ClockStepMerged.</summary>
        public static bool MergedClockStep = true;

        /// <summary>
        /// Speed (2026-12-03): InterpolateAllPositions and UpdateSprites in one pass on all cores. Each looked at all ~131,000
        /// entities of a 512 map (a cache miss each, ~4.5 ms per tick together, before the tick can start). The parallel
        /// parts of both now run in one go: an entity's own position when it stays in its cell, its sprite's animation
        /// position, and whether its pulled check would act. Neither of the sprite parts reads a position. Then, as
        /// before and in list order: first the positions that change cell, then the pulled checks.
        /// </summary>
        private static void ClockStepMerged(DXGame game)
        {
            int now = game.GameTimeInt;
            List<DXEntity> list = EntityList(game);
            int n = list.Count;
            if (_newPos.Length < n) { _newPos = new PointF[n * 2]; _moved = new bool[n * 2]; }
            if (_pulled.Length < n) _pulled = new bool[n * 2];
            PointF[] newPos = _newPos;
            bool[] moved = _moved, pulled = _pulled;
            ParallelZombies.For(n, i =>
            {
                moved[i] = false;
                pulled[i] = false;
                DXEntity e = list[i];
                if (e == null) return;
                // Position (as InterpolateAllPositions).
                if (!e.Disposed && e.GetType() != typeof(DXEntity) && e.PhysicalType == DXBodyType.Dynamic)
                {
                    DXPhysicBody body = e.Body;
                    if (body != null && body.Handle != IntPtr.Zero)
                    {
                        try
                        {
                            PointF p = body.InterpolatedPosition;
                            if (p != e.Position)
                            {
                                if (StaysInCell(e, p)) e.Position = p;
                                else { newPos[i] = p; moved[i] = true; }
                            }
                        }
                        catch { moved[i] = true; newPos[i] = PointF.Empty; }
                    }
                }
                // Sprite (as UpdateSprites).
                if (!(e is ZX.Entities.ZXEntity z) || z.Disposed) return;
                ZX.Components.CSprite sprite = z.get_CSprite();
                if (sprite == null) return;
                try { sprite._CurrentFactorFrame = sprite._CurrentAnimation.GetFactorFrame(now - sprite._TimeAnimationStart); }
                catch { /* the render update would have hit the same failure */ }
                var prm = z.get_Params();
                pulled[i] = prm != null && prm.CanBePulled && PulledCheckActs(z, sprite);
            });
            for (int i = 0; i < n; i++)
            {
                if (!moved[i]) continue;
                if (newPos[i] == PointF.Empty) { SetInterpolated(list[i]); continue; }
                try { list[i].Position = newPos[i]; }
                catch { /* same as the game's own render update, which ignores failures here */ }
            }
            SimRandom.EnterLevelLoad(); // simulation scope (the pulled check)
            _pulledCheckFromClock = true;
            try
            {
                for (int i = 0; i < n; i++)
                {
                    if (!pulled[i]) continue;
                    try { ((ZX.Entities.ZXEntity)list[i]).get_CSprite().CheckIfIsBeingPulled(); }
                    catch { /* the render update would have hit the same failure */ }
                }
            }
            finally
            {
                _pulledCheckFromClock = false;
                SimRandom.ExitLevelLoad();
            }
        }

        /// <summary>
        /// Speed (2026-12-02): whether CSprite.CheckIfIsBeingPulled would change anything, with the game's own conditions
        /// (reads only, so on all cores). On a 512 map nearly every zombie stands still and the check did nothing for
        /// tens of thousands of sprites one by one; now only the sprites it acts on are checked in list order.
        /// </summary>
        private static bool PulledCheckActs(DXEntity entity, ZX.Components.CSprite sprite)
        {
            DXPhysicBody body = entity.Body;
            if (body == null) return false;
            float v = body.Velocity.LengthSquared();
            ZX.ZXAnimationType action = sprite._CurrentAnimation.Action;
            if (action == ZX.ZXAnimationType.Normal || action == ZX.ZXAnimationType.Special) return v > 0.04f;
            return action == ZX.ZXAnimationType.Walk && sprite.IsPulled && v < 0.02f;
        }

        [HarmonyPatch(typeof(ZX.Components.CSprite), nameof(ZX.Components.CSprite.CheckIfIsBeingPulled))]
        private static class PulledCheckPatch
        {
            [HarmonyPrefix]
            private static bool Prefix() => !Active || _pulledCheckFromClock; // skip the render-update call
        }

        private static void Reinsert<T>(HashSet<T> set, Func<T, ulong> key)
        {
            if (set == null || set.Count < 2) return;
            var items = new List<T>(set);
            // Stable order: by ID, ties (several components on one entity) by type name.
            items.Sort((a, b) =>
            {
                int c = key(a).CompareTo(key(b));
                return c != 0 ? c : string.CompareOrdinal(a?.GetType().FullName, b?.GetType().FullName);
            });
            set.Clear(); // after Clear, enumeration order = insertion order
            foreach (T item in items) set.Add(item);
        }

        private static bool Active => Enabled && DXGame.IsIADeterministic && !DXGame.IsInDesigner;

        [HarmonyPatch(typeof(DXGame), nameof(DXGame.LoadPhysics))]
        private static class LoadPhysicsPatch
        {
            [HarmonyPrefix]
            private static bool Prefix()
            {
                if (!Active) return true;
                Log.Info("DeterministicClock: not starting the game-time task and physics thread");
                return false;
            }
        }

        [HarmonyPatch(typeof(DXGame), "SetCamera")]
        private static class FramePatch
        {
            [HarmonyPrefix]
            private static void Prefix(DXGame __instance)
            {
                if (!Active || PendingFrame) return;
                try
                {
                    // Physics may have been started before deterministic mode was switched on.
                    if (PhysicsThread(__instance) != null)
                    {
                        Log.Info("DeterministicClock: stopping the vanilla physics thread and game-time task");
                        __instance.UnloadPhysics();
                    }

                    double now = RealTime.Elapsed.TotalMilliseconds;
                    double frameMs = now - _lastFrameMs;
                    _lastFrameMs = now;

                    if (!(DXScene.Current?.RootObject is DXIsometricGridObject))
                    {
                        _backlogMs = 0;
                        return;
                    }

                    _backlogMs = Math.Min(MaxBacklogMs, _backlogMs + frameMs * __instance.GameSpeed);
                    if (Net.Replay.FastForward > 1 && _backlogMs < TickMs) _backlogMs = TickMs; // replay fast forward: a tick every frame
                    if (_backlogMs < TickMs) return;

                    // The previous logic task must be done before GameTime moves.
                    WaitForGameLogic(__instance);

                    double last = DXGame.LastGameTimeIAUpdate;
                    if (last == 0.0)
                    {
                        // UpdateGameLogic initialises it from GameTime this frame. A brand-new map starts at GameTime 0,
                        // which leaves it at 0 for ever (vanilla's game-time task, which we replace, moves GameTime on):
                        // start such a game one tick in, the same on every PC.
                        if (__instance.GameTime == 0.0) __instance.GameTime = TickMs;
                        return;
                    }

                    // Lockstep: the next tick may only run once every player's input for this boundary is applied.
                    if (Net.Lockstep.Active && !Net.Lockstep.CanStep()) return;


                    if (!_prepared)
                    {
                        PrepareFirstTick(__instance);
                        _prepared = true;
                    }

                    _backlogMs -= TickMs;
                    __instance.GameTime = last + TickMs; // exactly one logic tick this frame
                    Ticks++;
                    _tickWallMs = RealTime.Elapsed.TotalMilliseconds;
                    long clockStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (MergedClockStep && ParallelZombies.Enabled && EntityList(__instance).Count >= 4096)
                    {
                        ClockStepMerged(__instance);
                        if (Profiler.Enabled) Profiler.Add("mod:clock step (positions + sprites)", System.Diagnostics.Stopwatch.GetTimestamp() - clockStart);
                    }
                    else
                    {
                        InterpolateAllPositions(__instance);
                        long clockMid = System.Diagnostics.Stopwatch.GetTimestamp();
                        UpdateSprites(__instance);
                        if (Profiler.Enabled)
                        {
                            Profiler.Add("mod:clock step positions", clockMid - clockStart);
                            Profiler.Add("mod:clock step sprites", System.Diagnostics.Stopwatch.GetTimestamp() - clockMid);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("DeterministicClock frame step failed", ex);
                }
            }
        }

        /// <summary>
        /// Replayed player input runs at the very start of a frame (DXGame.OnRender -> StartFrame), before the
        /// InvokeOnStartFrame queue. That is where real input lands: mouse messages are handled between frames,
        /// and commands like Build add their entity through InvokeOnStartFrame, so the entity appears before
        /// the next tick. (Running it later, inside the clock step, delayed such entities by one tick.)
        /// The previous logic tick has always finished here (UpdatePhysics waits for it).
        /// </summary>
        [HarmonyPatch(typeof(DXGame), "StartFrame")]
        private static class ReplayAtFrameStartPatch
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                if (!OldOrderPlacement) return; // the orders run after the start-frame queue (OrdersAfterStartQueuePatch)
                if (!Active || PendingFrame) return; // next to a running tick: the orders wait for the frame after it
                if (!(DXScene.Current?.RootObject is DXIsometricGridObject) || DXGame.LastGameTimeIAUpdate == 0.0) return;
                try
                {
                    TelescopeReveal.CheckBetweenTicks(); // between two ticks, the same moment on every PC
                    Settlements.Settlements.ProcessPending(); // between two ticks, before this boundary's orders
                    if (InputCapture.HasPendingReplay) InputCapture.RunReplay();
                    if (Net.Lockstep.Active) Net.Lockstep.ApplyAtFrameStart(null);
                }
                catch (Exception ex)
                {
                    Log.Error("Replay at frame start failed", ex);
                }
            }
        }

        /// <summary>Test switch (ini TestOldOrderPlacement): the old frame order, orders before the start-frame queue.</summary>
        public static bool TestOldOrderPlacement;

        /// <summary>The old frame order runs: the test switch, or the playback of a replay recorded with it (format 1).</summary>
        public static bool OldOrderPlacement => TestOldOrderPlacement || (Net.Replay.Playing && Net.Replay.OldFrameOrder);

        private static bool _secondDrain;

        /// <summary>
        /// The frame order (2026-12-04, desyncs after upgrades and with Chase): [start-frame queue][orders][start-frame queue
        /// again], then the tick. Before, the orders ran in the StartFrame prefix, before the queue, but only on a PC whose
        /// boundary was committed. A PC that waited for input ran the queue (what the last tick queued: an upgrade swapping
        /// its building, a building finished, dead units removed, projectiles) and the frame start's economy totals in a
        /// frame without orders, and the orders only after that, one frame later. So the orders met another state on that PC
        /// (more or fewer resources left for "upgrade 91 walls", a dead unit still or no longer there). Now every PC runs
        /// the queue first, whether it waited or not; then the economy totals are computed again from that state (the
        /// orders check resources against them), then the orders; then the queue again, so what the orders queued (a
        /// building placed) still comes before the tick, as before. A waiting PC runs the queue in the frame it waits, and
        /// finds it empty in the frame its orders come: the same sequence.
        /// </summary>
        [HarmonyPatch(typeof(DXGame), "ExecutePostMethods")]
        private static class OrdersAfterStartQueuePatch
        {
            [HarmonyPostfix]
            private static void Postfix(DXGame __instance, DXPostMethodManager manager)
            {
                if (_secondDrain || OldOrderPlacement || manager == null || !ReferenceEquals(manager, __instance.PostMethods_OnStartFrame)) return;
                if (!Active || PendingFrame) return; // next to a running tick: the orders wait for the frame after it
                if (!(DXScene.Current?.RootObject is DXIsometricGridObject) || DXGame.LastGameTimeIAUpdate == 0.0) return;
                try
                {
                    TelescopeReveal.CheckBetweenTicks(); // between two ticks, after the queue, the same moment on every PC
                    Settlements.Settlements.ProcessPending(); // between two ticks, after the queue, before this boundary's orders
                    if (InputCapture.HasPendingReplay) InputCapture.RunReplay();
                    if (Net.Lockstep.Active) Net.Lockstep.ApplyAtFrameStart(BeforeOrders);
                }
                catch (Exception ex)
                {
                    Log.Error("Orders at frame start failed", ex);
                }
                _secondDrain = true;
                try { ExecutePostMethods(__instance, manager, "OnStartFrame"); } // what the orders queued, before the tick
                finally { _secondDrain = false; }
            }
        }

        /// <summary>Right before a boundary's orders run: the economy totals from the state the orders meet (they check resources against them).</summary>
        private static void BeforeOrders()
        {
            try
            {
                if (ZX.ZXLevelState.get_EnableUpdateResourceStats())
                {
                    EnhancerCache.SimStats++; // simulation order: may rebuild the enhancer lists
                    try { ZX.ZXLevelState.get_Current()?.UpdateResourcesStats(); }
                    finally { EnhancerCache.SimStats--; }
                }
            }
            catch (Exception ex) { Log.Error("Economy totals before the orders failed", ex); }
        }


        // ---------------- catch-up ----------------

        /// <summary>ini CatchUp (default on): run extra ticks in a frame when this PC falls behind real time.</summary>
        public static bool CatchUp = true;

        /// <summary>Test only (ini TestSlowFramesInstance2Ms): instance 2 sleeps this long in every frame.</summary>
        public static int TestSlowFramesMs;

        /// <summary>True while a catch-up frame runs (a frame without drawing).</summary>
        public static bool HeadlessFrame { get; private set; }

        public static long CatchUpTicks;
        private const int MaxExtraTicksPerFrame = 2;

        /// <summary>Catch-up starts when this PC is this many ticks behind real time (ini CatchUpBehindTicks).</summary>
        public static int CatchUpBehindTicks = 3;

        /// <summary>ini CatchUpFrameBudgetMs (default 40 = at least ~25 frames/s): catch-up only while a frame stays within it; 0 = no limit.</summary>
        public static int FrameBudgetMs = 40;
        private static double _frameStartMs, _headlessTickMs;
        private static readonly Stopwatch CatchUpLog = Stopwatch.StartNew();
        private static long _catchUpLogged;

        private static readonly Action<DXGame> StartFrameCall =
            AccessTools.MethodDelegate<Action<DXGame>>(AccessTools.Method(typeof(DXGame), "StartFrame"));
        private static readonly Action<DXGame> SetCameraCall =
            AccessTools.MethodDelegate<Action<DXGame>>(AccessTools.Method(typeof(DXGame), "SetCamera"));
        private static readonly Action<DXGame> FinishFrameCall =
            AccessTools.MethodDelegate<Action<DXGame>>(AccessTools.Method(typeof(DXGame), "FinishFrame"));
        private static readonly Action<DXGame, DXPostMethodManager, string> ExecutePostMethods =
            AccessTools.MethodDelegate<Action<DXGame, DXPostMethodManager, string>>(AccessTools.Method(typeof(DXGame), "ExecutePostMethods"));

        /// <summary>
        /// Catch-up. The clock runs at most one tick per frame, so a PC below 30 frames per second fell behind real time,
        /// and through lockstep everyone played at its pace. After a frame, while this PC still owes a whole tick
        /// and the next boundary's input is there, run up to <see cref="MaxExtraTicksPerFrame"/> frames without drawing:
        /// the same steps a normal frame runs around its tick (frame start with the input, the start-frame queue,
        /// SetCamera with the clock step, logic and physics, frame finish, the finish-frame queue), only Scene.RenderScene
        /// is left out. So between two ticks exactly the same happens as with one tick per frame.
        /// </summary>
        [HarmonyPatch(typeof(DXGame), nameof(DXGame.OnRender))]
        private static class CatchUpPatch
        {
            [HarmonyPrefix]
            private static void Prefix(DXGame __instance)
            {
                if (!HeadlessFrame && Active && DecoupledDrawing) FramePacing.FrameStart(PendingFrame);
                if (!HeadlessFrame && Active) CheckPendingTick(__instance);
                if (!HeadlessFrame) _frameStartMs = RealTime.Elapsed.TotalMilliseconds;
                if (TestSlowFramesMs > 0 && Active && !HeadlessFrame) Thread.Sleep(TestSlowFramesMs);
            }

            [HarmonyPostfix]
            private static void Postfix(DXGame __instance)
            {
                if (!HeadlessFrame) PendingFrame = false; // only inside a frame
                if (_tickPending) return; // no catch-up next to a running tick
                if (DecoupledDrawing) return; // ticks already follow each other; and physics must always run on the same kind of thread
                if (!Active || !CatchUp || HeadlessFrame || !_prepared) return;
                try
                {
                    int fastForward = Net.Replay.FastForward; // replay playback (ini FastForwardSpeed): N ticks per drawn frame
                    int maxExtra = fastForward > 1 ? fastForward - 1 : MaxExtraTicksPerFrame;
                    for (int i = 0; i < maxExtra; i++)
                    {
                        if (fastForward > 1) _backlogMs = Math.Max(_backlogMs, TickMs);
                        // Only when clearly behind (speed, 2026-12-01): a frame that draws runs its tick next to the
                        // drawing, so one tick per drawn frame is the smooth steady state; catching up on every small
                        // shortfall traded most frames for a slightly faster game (27 ticks/s at 9 frames/s).
                        if ((fastForward <= 1 && _backlogMs < TickMs * CatchUpBehindTicks) || __instance.Paused || DXGame.LastGameTimeIAUpdate == 0.0) break;
                        if (!(DXScene.Current?.RootObject is DXIsometricGridObject)) break;
                        // Keep a minimum frame rate (speed, 2026-12-02): only catch up while this frame plus one more tick
                        // stays within the budget. A PC that cannot keep up then plays a little slower, but keeps drawing
                        // (solo 512 nightmare: 2 frames/s with catch-up after every frame). Lockstep is not affected: every
                        // PC runs the same ticks, only when.
                        double spent = RealTime.Elapsed.TotalMilliseconds - _frameStartMs;
                        if (fastForward <= 1 && FrameBudgetMs > 0 && spent + _headlessTickMs > FrameBudgetMs) break;
                        if (Net.Lockstep.Active && !Net.Lockstep.NextTickReady()) break;
                        long before = Ticks;
                        double t0 = RealTime.Elapsed.TotalMilliseconds;
                        RunHeadlessFrame(__instance);
                        _headlessTickMs = _headlessTickMs * 0.8 + (RealTime.Elapsed.TotalMilliseconds - t0) * 0.2;
                        if (Ticks == before) break;
                        CatchUpTicks++;
                    }
                    if (CatchUpLog.Elapsed.TotalSeconds >= 30)
                    {
                        CatchUpLog.Restart();
                        long n = CatchUpTicks - _catchUpLogged;
                        _catchUpLogged = CatchUpTicks;
                        if (n > 0) Log.Info("DeterministicClock: " + n + " catch-up ticks in the last 30 s (tick " + Ticks + ")");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("DeterministicClock: catch-up frame failed", ex);
                }
            }
        }

        private static void RunHeadlessFrame(DXGame game)
        {
            HeadlessFrame = true;
            bool rendering = game.RenderingFrame;
            try
            {
                StartFrameCall(game);
                ExecutePostMethods(game, game.PostMethods_OnStartFrame, "OnStartFrame");
                game.RenderingFrame = true; // as inside RenderFrame, where Scene.RenderScene calls SetCamera
                try { SetCameraCall(game); }
                finally { game.RenderingFrame = rendering; }
                FinishFrameCall(game);
                ExecutePostMethods(game, game.PostMethods_OnFinishFrame, "OnFinishFrame");
            }
            finally
            {
                HeadlessFrame = false;
            }
        }
        [HarmonyPatch(typeof(DXGame), "UpdatePhysics")]
        private static class PhysicsPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(DXGame __instance)
            {
                if (!Active) return true;
                if (OverlapDrawing && !HeadlessFrame && !_runPhysicsNow && __instance.RenderingFrame)
                {
                    _physicsPending = true;
                    LogicOverlapping = true;
                    return false; // after the drawing (OverlapEndPatch)
                }
                WaitForGameLogic(__instance); // physics strictly after the logic tick
                return true;
            }
        }

        /// <summary>
        /// ini OverlapDrawing (default on; speed, 2026-12-01): the logic tick runs while the rest of the frame is drawn,
        /// as in the game's own design. SetCamera (called from inside the scene's drawing) starts the tick; physics,
        /// which must come strictly after it, waits until the drawing is done (end of RenderFrame) instead of blocking
        /// the drawing. Nothing in that window touches the simulation: orders, input and the frame queues run before
        /// SetCamera or after RenderFrame, when the tick has finished. Catch-up frames (no drawing) keep the old order.
        /// </summary>
        public static bool OverlapDrawing = true;

        /// <summary>ini SmoothDrawing (default on): moving units are drawn at a draw time between two ticks.</summary>
        public static bool SmoothDrawing = true;

        private static double _tickWallMs;

        /// <summary>
        /// Looks only (2026-12-01: the game looked like 30 FPS at a higher frame rate): the game time to draw moving things
        /// at. GameTime moves in whole ticks (33 ms), so without this units moved 30 times a second whatever the frame
        /// rate. Here: the last tick's GameTime plus the real time since that tick (x game speed), at most one tick ahead.
        /// Only RenderPosition uses it, for the display-only position; the simulation never reads it.
        /// </summary>
        public static double DrawTime(DXGame game)
        {
            double t = game.GameTime;
            if (!SmoothDrawing || !Active || game.Paused) return t;
            double ahead = (RealTime.Elapsed.TotalMilliseconds - _tickWallMs) * Math.Max(0.0, game.GameSpeed);
            return t + Math.Max(0.0, Math.Min(TickMs, ahead));
        }

        /// <summary>True while the logic tick runs next to the drawing (the economy must not be switched for the UI).</summary>
        public static volatile bool LogicOverlapping;

        private static bool _physicsPending;
        private static volatile bool _runPhysicsNow, _physicsDoneOnThread;
        /// <summary>Test (ini TestPhysicsOnTickThread): physics runs on the tick thread right after the logic, next to drawing-only frames.</summary>
        public static bool PhysicsOnTickThread;

        private static readonly Action<DXGame> UpdatePhysicsCall =
            AccessTools.MethodDelegate<Action<DXGame>>(AccessTools.Method(typeof(DXGame), "UpdatePhysics"));

        /// <summary>End of the drawing: wait for the tick, then physics, before anything else of the frame.</summary>
        [HarmonyPatch(typeof(DXGame), "RenderFrame")]
        private static class OverlapEndPatch
        {
            [HarmonyFinalizer, HarmonyPriority(Priority.First)]
            private static void Finalizer(DXGame __instance) => FinishOverlap(__instance);
        }

        public static void FinishOverlap(DXGame game)
        {
            if (!_physicsPending) return;
            _physicsPending = false;
            if (DecoupledDrawing && !HeadlessFrame && Active)
            {
                // Do not wait: the tick (and then physics) finishes on a task while the next frames only draw.
                _tickPending = true;
                PendingFrame = true; // the rest of this frame (finish frame, its queue) waits too
                // Its own thread, above normal priority: the drawing frames must not slow the tick down (on the thread pool the
                // physics step took ~40% longer next to 55 drawn frames per second).
                var done = new TaskCompletionSource<bool>();
                _tickTask = done.Task;
                var thread = new Thread(() =>
                {
                    try
                    {
                        // Only the logic runs next to the drawing frames. Physics stays on the main thread, in the first frame
                        // after it (CompletePendingTick), where it always ran: next to drawing it desynced now and then.
                        WaitForGameLogic(game);
                        if (PhysicsOnTickThread)
                        {
                            _physicsDoneOnThread = true;
                            _runPhysicsNow = true;
                            try { UpdatePhysicsCall(game); }
                            catch (Exception ex) { Log.Error("DeterministicClock: physics on the tick thread failed", ex); }
                            finally { _runPhysicsNow = false; }
                        }
                    }
                    finally { done.TrySetResult(true); }
                }) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "TABMP tick finish" };
                thread.Start();
                return;
            }
            try { WaitForGameLogic(game); }
            finally { LogicOverlapping = false; }
            _runPhysicsNow = true;
            try { UpdatePhysicsCall(game); }
            catch (Exception ex) { Log.Error("DeterministicClock: physics after the drawing failed", ex); }
            finally { _runPhysicsNow = false; }
        }

        // ---------------- drawing apart from the tick (1b) ----------------

        /// <summary>
        /// ini DecoupledDrawing (default OFF for now, opt-in; user, 2026-12-02): a slow tick no longer holds the drawing back. The frame that
        /// starts a tick hands "wait for the logic, then physics" to a task and goes on; until that task is done, frames only
        /// read input, move the camera (the game's OnSetCamera) and draw the scene as it is. They apply no orders, run none of
        /// the game's frame queues and start no tick: all of that waits for the first frame after the task, which first runs
        /// the finish-frame queue the tick frame left, then the frame as usual. So the order of everything that touches the
        /// simulation is the same on every PC, whatever its frame rate. Units are drawn where the last finished tick left
        /// them, the camera moves at the full frame rate.
        /// </summary>
        public static bool DecoupledDrawing = false;

        [System.Runtime.InteropServices.DllImport("msvcrt.dll", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
        private static extern uint _controlfp(uint newControl, uint mask);
        private static readonly HashSet<string> FpuLogged = new HashSet<string>();

        /// <summary>Diagnostics: the floating-point control word of this thread (rounding, precision, denormals), once per kind.</summary>
        private static void LogFpuOnce(string kind)
        {
            lock (FpuLogged) { if (!FpuLogged.Add(kind)) return; }
            try { Log.Info("DeterministicClock: FPU control word on the " + kind + ": 0x" + _controlfp(0, 0).ToString("x8")); } catch { }
        }

        /// <summary>True while this frame draws next to a tick that is still running (see DecoupledDrawing).</summary>
        public static bool PendingFrame { get; private set; }

        private static Task _tickTask;
        /// <summary>ini PendingFrameMs (default 25): least time between two drawing-only frames; 0 = draw as fast as possible.</summary>
        public static double PendingFrameMs = 25;
        private static double _lastPendingFrameMs;
        private static volatile bool _tickPending;

        private static readonly Func<DXGame, DXSystem[]> EnabledSystems =
            AccessTools.MethodDelegate<Func<DXGame, DXSystem[]>>(AccessTools.Method(typeof(DXGame), "SnapshotEnabledSystems"));
        private static readonly Action<DXScene> UpdateCameraArea =
            AccessTools.MethodDelegate<Action<DXScene>>(AccessTools.Method(typeof(DXScene), "UpdateCameraArea"));
        private static readonly Action<DXGame> GameOnSetCamera =
            AccessTools.MethodDelegate<Action<DXGame>>(AccessTools.Method(typeof(DXGame), "OnSetCamera"));

        /// <summary>Frame start: is the last tick done? Then its leftovers first; otherwise this frame only draws.</summary>
        private static void CheckPendingTick(DXGame game)
        {
            LogFpuOnce("main thread");
            PendingFrame = false;
            if (!_tickPending) return;
            if (!_tickTask.IsCompleted)
            {
                // At most ~40 drawing-only frames per second: more frames add little, but take time from the tick.
                double since = RealTime.Elapsed.TotalMilliseconds - _lastPendingFrameMs;
                if (PendingFrameMs > 0 && since < PendingFrameMs) Thread.Sleep(Math.Max(0, (int)(PendingFrameMs - since)));
                _lastPendingFrameMs = RealTime.Elapsed.TotalMilliseconds;
                if (!_tickTask.IsCompleted) { PendingFrame = true; return; }
            }
            double completeStart = RealTime.Elapsed.TotalMilliseconds;
            CompletePendingTick(game);
            FramePacing.Completed(RealTime.Elapsed.TotalMilliseconds - completeStart);
        }

        private static void CompletePendingTick(DXGame game)
        {
            Task task = _tickTask;
            _tickPending = false;
            _tickTask = null;
            LogicOverlapping = false;
            if (task?.Exception != null) Log.Error("DeterministicClock: the tick task failed", task.Exception);
            if (_physicsDoneOnThread) _physicsDoneOnThread = false;
            else
            {
                _runPhysicsNow = true;
                try { UpdatePhysicsCall(game); }
                catch (Exception ex) { Log.Error("DeterministicClock: physics after the tick failed", ex); }
                finally { _runPhysicsNow = false; }
            }
            // The tick frame's finish (the game's FinishFrame and its queue) waited for the tick: now, before anything of this
            // frame, exactly where it ran when the tick and the frame were one.
            try { FinishFrameCall(game); }
            catch (Exception ex) { Log.Error("DeterministicClock: finish frame after the tick failed", ex); }
            try { ExecutePostMethods(game, game.PostMethods_OnFinishFrame, "OnFinishFrame"); }
            catch (Exception ex) { Log.Error("DeterministicClock: finish-frame queue after the tick failed", ex); }
        }

        /// <summary>
        /// Before a level is unloaded (a resync, a load, the end of a game): finish the running tick completely, its finish
        /// frame and queue included, as a frame without drawing-only frames would have. Otherwise the queue kept the old level's
        /// actions and they ran in the next level, only on the PC that had a tick running (2026-12-02: desync after a resync).
        /// </summary>
        public static void FinishPendingTick()
        {
            if (!_tickPending) return;
            Log.Info("DeterministicClock: finishing the running tick before the level unloads");
            try { _tickTask?.Wait(); } catch (Exception ex) { Log.Error("DeterministicClock: the tick task failed", ex); }
            PendingFrame = false;
            DXGame game = DXGame.Current;
            if (game != null) CompletePendingTick(game);
            else { _tickPending = false; _tickTask = null; LogicOverlapping = false; }
        }

        /// <summary>A level load or unload must never meet a running tick.</summary>
        public static void WaitForPendingTick()
        {
            if (!_tickPending) return;
            try { _tickTask?.Wait(); } catch (Exception ex) { Log.Error("DeterministicClock: the tick task failed", ex); }
            // A new level is loading: the old level's finish-frame actions must not run in it (they would only on this PC).
            try { DXGame.Current?.PostMethods_OnFinishFrame.Clear(); } catch { }
            Log.Info("DeterministicClock: a running tick was finished at a level load; its finish-frame actions were dropped");
            _tickPending = false;
            _tickTask = null;
            LogicOverlapping = false;
            PendingFrame = false;
            _physicsDoneOnThread = false;
        }

        /// <summary>A frame next to a running tick: camera and the game's camera-time work only, no simulation.</summary>
        [HarmonyPatch(typeof(DXGame), "SetCamera")]
        private static class PendingSetCameraPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static bool Prefix(DXGame __instance)
            {
                if (!PendingFrame) { if (DecoupledDrawing) PendingRenderKeep.NewRealFrame(); return true; }
                // The camera reads the mouse (edge scrolling) and keys from the input state. A copy of the live input stands in
                // for the game's own state during this call, so the next real frame still sees every press and release as new.
                DXInputState own = __instance.InputState;
                try
                {
                    var now = new DXInputState();
                    try { __instance.Platform.ReadInputState(now); } catch { now = own; }
                    __instance.InputState = now;
                    if (DXScene.Current != null) UpdateCameraArea(DXScene.Current);
                    // Only the level system: it moves the camera. The other systems' camera-time work (sounds of units on screen,
                    // minimap...) ran before the tick before; next to a running tick it desynced (2026-12-02, camera on units).
                    ZX.ZXSystem_GameLevel.get_Current()?.OnSetCamera();
                    PendingRenderKeep.Cull(); // off-screen entities: skip again (the engine marks them in SetCamera only)
                    PendingRenderKeep.SwitchOnAgain(); // floors, selection circles: switched on per scene update (display only)
                }
                catch (Exception ex) { Log.Error("DeterministicClock: camera of a drawing-only frame failed", ex); }
                finally { __instance.InputState = own; }
                return false;
            }
        }

        [HarmonyPatch(typeof(ZX.ZXSystem_GameLevel), nameof(ZX.ZXSystem_GameLevel.UnLoadLevel))]
        private static class UnloadWaitsPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static void Prefix() => FinishPendingTick();
        }

        /// <summary>
        /// No input next to a running tick (2026-12-02: desyncs): clicks, keys and hovers run the game's command and selection
        /// code, which reads and writes state the tick uses. They wait for the next real frame, which compares with the last
        /// real frame, so a press that is still held is not lost.
        /// </summary>
        [HarmonyPatch(typeof(DXGame), "StartFrame")]
        private static class PendingStartFramePatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static bool Prefix() => !PendingFrame;
        }

        [HarmonyPatch(typeof(DXGame), "FinishFrame")]
        private static class PendingFinishFramePatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static bool Prefix() => !PendingFrame;
        }

        [HarmonyPatch(typeof(DXGame), "ExecutePostMethods")]
        private static class PendingPostMethodsPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static bool Prefix() => !PendingFrame;
        }
    }
}
