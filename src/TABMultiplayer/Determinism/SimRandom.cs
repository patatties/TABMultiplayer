using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Threading;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Deterministic randomness for the simulation (milestone 3b).
    ///
    /// Problem: DXRandom.Global is [ThreadStatic] and seeded from a time-based System.Random,
    /// and DXGuid.New() (entity IDs) uses a time-seeded System.Random. Both differ per run.
    ///
    /// Fix, only while DXGame.IsIADeterministic is on and only on the logic tick:
    /// hand out a shared DXRandom with a fixed seed instead, and derive new entity IDs from a
    /// second seeded generator. Calls from other threads (render, sound, UI) keep the original,
    /// non-deterministic generators so they don't consume simulation random numbers.
    ///
    /// "On the logic tick" = DXGame.UpdatingGameLogic is set and this thread holds DXGame.SyncLogic.
    /// Only the logic task does both: it takes SyncLogic for the whole tick (in deterministic mode
    /// entities update sequentially on that same thread).
    /// </summary>
    internal static class SimRandom
    {
        private static readonly AccessTools.FieldRef<bool> UpdatingGameLogic =
            AccessTools.StaticFieldRefAccess<bool>(AccessTools.Field(typeof(DXGame), "UpdatingGameLogic"));

        private static DXRandom _random;
        private static DXRandom _ids;
        private static DXRandom _scene;

        public static bool Enabled { get; private set; }
        public static long RandomCalls;
        public static long IdCalls;
        /// <summary>Diagnostics (ini TestTraceLoadIds): who draws seeded IDs while a level loads, logged at the first tick.</summary>
        public static System.Collections.Generic.Dictionary<string, int> LoadIdCallers;
        public static long SceneCalls;
        private static int _sceneScopeLogs; // diagnostics: scene draws outside the logic task (reset per load)

        /// <summary>Replacement for reads of DXScene.GlobalRandom (wired in by SceneRandomPatcher).</summary>
        public static DXRandom SceneRandom()
        {
            if (ParallelZombies.InPhaseA && _presentationDepth == 0) { Interlocked.Increment(ref SceneCalls); return ParallelZombies.SceneRandom(); }
            if (!OnLogicTick) return DXScene.GlobalRandom;
            SceneCalls++;
            Trace("scene");
            if (TestBot.EveryMs > 0 && _sceneScopeLogs++ < 3000) // fuzz tests: every seeded scene draw, to diff two players
                Log.Info("SceneRandom tick " + DeterministicClock.Ticks + " draw " + SceneCalls + (_loadDepth > 0 ? " scope" : "") + (SequentialPhysics.InPhysicsStep ? " physics" : "") + " entity " + (_currentEntity == null ? "-" : _currentEntity.ID + " " + (_currentEntity.Template?.Name ?? _currentEntity.GetType().Name) + (( _currentEntity as ZX.Entities.ZXEntity)?.get_CSelectable()?.Selected == true ? " SELECTED" : "")) + ": " + CallerName(3));
            return _scene;
        }

        // ---- Call tracing: which code asks for seeded random numbers / IDs during the first ticks ----

        private static readonly StringBuilder TraceLog = new StringBuilder(1 << 16);
        private static int _traceTicks;

        /// <summary>First tick of the diagnostic windows (trace, rng states, body detail, dense dumps). Config ProbeFromTick.</summary>
        public static int ProbeFrom;

        /// <summary>True when the given 1-based tick lies in [ProbeFrom+1, ProbeFrom+length].</summary>
        public static bool InProbeWindow(int tick, int length) => tick > ProbeFrom && tick <= ProbeFrom + length;

        /// <summary>The entity whose Update is running on the logic tick (for the trace).</summary>
        [ThreadStatic] private static DXEntity _currentEntity;
        public static DXEntity CurrentEntity => _currentEntity;

        // Generator state probe: independent of call interception (which JIT inlining can bypass).
        private static readonly AccessTools.FieldRef<DXRandom, int> Mti = AccessTools.FieldRefAccess<DXRandom, int>("mti");
        private static readonly StringBuilder StateLog = new StringBuilder(1 << 16);

        private static string RngState(DXRandom r)
        {
            if (r == null) return "null";
            int mti = Mti(r);
            uint[] mt = r.Mt;
            return mti + ":" + (mt[(mti + 623) % 624]).ToString("x8");
        }

        public static string TakeStateLog() => StateLog.ToString();

        /// <summary>
        /// Live desync correction (Net.LiveFix): the four seeded generators (their Mersenne Twister state) and the draw
        /// counters, so the host can hand its exact random state to a client. Main thread, between two ticks only.
        /// </summary>
        internal static void WriteState(System.IO.BinaryWriter w)
        {
            DXRandom[] gens = { _random, _ids, _scene, _behaviour };
            w.Write(gens.Length);
            foreach (DXRandom r in gens)
            {
                bool has = r != null;
                w.Write(has);
                if (!has) continue;
                w.Write(Mti(r));
                uint[] mt = r.Mt;
                w.Write(mt.Length);
                foreach (uint v in mt) w.Write(v);
            }
            w.Write(RandomCalls); w.Write(IdCalls); w.Write(SceneCalls); w.Write(BehaviourCalls);
        }

        /// <summary>Applies <see cref="WriteState"/>; returns what differed ("" = nothing).</summary>
        internal static string ReadState(System.IO.BinaryReader r)
        {
            DXRandom[] gens = { _random, _ids, _scene, _behaviour };
            string[] names = { "random", "ids", "scene", "behaviour" };
            var changed = new List<string>();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                if (!r.ReadBoolean()) continue;
                int mti = r.ReadInt32();
                int len = r.ReadInt32();
                var mt = new uint[len];
                for (int k = 0; k < len; k++) mt[k] = r.ReadUInt32();
                DXRandom g = i < gens.Length ? gens[i] : null;
                if (g == null) continue;
                if (Mti(g) != mti || !g.Mt.SequenceEqual(mt))
                {
                    Mti(g) = mti;
                    Array.Copy(mt, g.Mt, Math.Min(mt.Length, g.Mt.Length));
                    changed.Add(names[i]);
                }
            }
            long rc = r.ReadInt64(), ic = r.ReadInt64(), sc = r.ReadInt64(), bc = r.ReadInt64();
            if (rc != RandomCalls || ic != IdCalls || sc != SceneCalls || bc != BehaviourCalls)
            {
                changed.Add("draw counters " + RandomCalls + "/" + IdCalls + "/" + SceneCalls + "/" + BehaviourCalls
                            + " -> " + rc + "/" + ic + "/" + sc + "/" + bc);
                Interlocked.Exchange(ref RandomCalls, rc);
                Interlocked.Exchange(ref IdCalls, ic);
                Interlocked.Exchange(ref SceneCalls, sc);
                Interlocked.Exchange(ref BehaviourCalls, bc);
            }
            return string.Join(", ", changed);
        }

        // DXBehaviour<BData>._GlobalRandom is [ThreadStatic]: every thread gets its own generator, freshly seeded
        // on first use. The logic tick runs as a new Task each frame on whatever pool thread is free, so the
        // behaviour sequence silently restarted or continued depending on the thread. One shared generator,
        // installed on the current thread before simulation code runs, fixes that.
        private static DXRandom _behaviour;

        /// <summary>Call on the thread that is about to run simulation code (entity update, physics step).</summary>
        public static void UseSharedBehaviourRandom()
        {
            if (_behaviour == null || !Enabled || !DXGame.IsIADeterministic) return;
            if (ParallelZombies.InPhaseA) return; // the zombie's own generator is installed
            if (!ReferenceEquals(DXBehaviour<ZX.Behaviours.BData>._GlobalRandom, _behaviour))
            {
                DXBehaviour<ZX.Behaviours.BData>._GlobalRandom = _behaviour;
            }
        }

        [HarmonyPatch(typeof(DXGame), "UpdateEntityIsolated")]
        private static class CurrentEntityPatch
        {
            [HarmonyPrefix]
            private static void Prefix(DXEntity entity, out string __state)
            {
                _currentEntity = entity;
                UseSharedBehaviourRandom();
                __state = Tracing && !ParallelZombies.InPhaseA ? RngStates() : null;
            }

            [HarmonyFinalizer]
            private static void Finalizer(DXEntity entity, string __state)
            {
                _currentEntity = null;
                if (__state == null) return;
                string after = RngStates();
                if (after == __state) return;
                StateLog.Append(DeterminismTest.CurrentRecorder.Tick + 1).Append(',')
                        .Append(entity.Template?.Name ?? entity.GetType().Name).Append('#').Append(entity.ID).Append(',')
                        .Append(after).AppendLine();
            }
        }

        /// <summary>behaviour|global|scene generator positions.</summary>
        private static string RngStates() =>
            RngState(DXBehaviour<ZX.Behaviours.BData>._GlobalRandom) + "|" + RngState(_random) + "|" + RngState(_scene);

        private static bool Tracing
        {
            get
            {
                if (_traceTicks <= 0 || !Enabled || !DXGame.IsIADeterministic) return false;
                StateRecorder recorder = DeterminismTest.CurrentRecorder;
                return recorder != null && !recorder.Finished && InProbeWindow(recorder.Tick + 1, _traceTicks);
            }
        }

        /// <summary>Trace the first N ticks of the current recording.</summary>
        public static void StartTrace(int ticks)
        {
            TraceLog.Clear();
            TraceLog.AppendLine("tick,kind,entity,caller,callerOfCaller");
            StateLog.Clear();
            StateLog.AppendLine("tick,entity,behaviour|global|scene (mti:lastWord after the entity's update)");
            _traceTicks = ticks;
        }

        public static string TakeTrace() => TraceLog.ToString();

        private static void Trace(string kind)
        {
            if (_traceTicks <= 0) return;
            StateRecorder recorder = DeterminismTest.CurrentRecorder;
            if (recorder == null || recorder.Finished) return;
            int tick = recorder.Tick + 1; // the recorder counts a tick when it ends
            if (!InProbeWindow(tick, _traceTicks)) return;

            string caller = null, callerOfCaller = null;
            StackFrame[] frames = new StackTrace(1, false).GetFrames() ?? new StackFrame[0];
            foreach (StackFrame f in frames)
            {
                MethodBase m = f.GetMethod();
                Type t = m?.DeclaringType;
                if (t == null || t == typeof(SimRandom) || t.DeclaringType == typeof(SimRandom)
                    || t == typeof(DXRandom) || t == typeof(DXGuid) || t.Namespace == "HarmonyLib") continue;
                string name = t.FullName + "." + m.Name;
                if (caller == null) caller = name;
                else { callerOfCaller = name; break; }
            }
            DXEntity e = _currentEntity;
            TraceLog.Append(tick).Append(',').Append(kind).Append(',')
                    .Append(e == null ? "-" : (e.Template?.Name ?? e.GetType().Name) + "#" + e.ID).Append(',')
                    .Append(caller).Append(',').Append(callerOfCaller).AppendLine();
        }

        /// <summary>Call on level load. Both peers must use the same seed.</summary>
        public static int Seed { get; private set; }

        public static void Reset(bool enabled, int seed)
        {
            Enabled = enabled;
            Seed = seed;
            _random = new DXRandom(seed);
            _ids = new DXRandom(seed ^ 0x5bd1e995);
            _scene = new DXRandom(seed ^ 0x2545f491);
            _behaviour = new DXRandom(seed ^ 0x6c8e9cf5);
            Interlocked.Exchange(ref RandomCalls, 0);
            Interlocked.Exchange(ref IdCalls, 0);
            Interlocked.Exchange(ref SceneCalls, 0);
            _sceneScopeLogs = 0;
            Interlocked.Exchange(ref BehaviourCalls, 0);
            Interlocked.Exchange(ref BehaviourCallsOffTick, 0);
            Interlocked.Exchange(ref _unseededStackBudget, 500);
            lock (UnseededCallers) UnseededCallers.Clear();
        }

        /// <summary>True while simulation code runs in deterministic mode (logic tick, physics step or level load).</summary>
        public static bool InSimulation => OnLogicTick;

        // Level load: decoration (trees, rocks, grass) is scattered randomly on every load and not saved;
        // trees and rocks block cells, so the static obstacle bodies differed per load. Loading must use
        // the seeded generators too.
        [ThreadStatic] private static int _loadDepth;

        public static bool InLevelLoad => _loadDepth > 0;

        public static void EnterLevelLoad() => _loadDepth++;

        public static void ExitLevelLoad()
        {
            if (_loadDepth > 0) _loadDepth--;
        }

        // Presentation code called from the simulation (sound): every player hears something different (it depends
        // on the camera), so it must not draw from the simulation's generators.
        [ThreadStatic] private static int _presentationDepth;

        [HarmonyPatch]
        private static class SoundScopePatch
        {
            private static IEnumerable<MethodBase> TargetMethods() =>
                AccessTools.GetDeclaredMethods(typeof(ZX.Systems.SysSoundSystem))
                    .Where(m => !m.IsAbstract && !m.IsGenericMethodDefinition && !m.IsConstructor && m.GetMethodBody() != null)
                    .Cast<MethodBase>();

            [HarmonyPrefix]
            private static void Prefix() => _presentationDepth++;

            [HarmonyFinalizer]
            private static void Finalizer()
            {
                if (_presentationDepth > 0) _presentationDepth--;
            }
        }

        // Notifications (minimap markers, "under attack" messages and their sounds): SysEventManager only creates a
        // ZXMapEvent when the spot is NOT on the local player's screen (ShouldNotifyOnMiniMap checks the camera), and
        // ZXMapEvent's constructor draws an ID. Called from the tick, that ID came from the simulation's generator on
        // one player's machine only, so every later entity got a different ID (found 2026-11-29: a harpy attack
        // notification; seen as a picked-up gold pile staying on the other screen). The callers ignore the results.
        [HarmonyPatch]
        private static class EventScopePatch
        {
            private static IEnumerable<MethodBase> TargetMethods() =>
                AccessTools.GetDeclaredMethods(typeof(ZX.Systems.SysEventManager))
                    .Where(m => !m.IsAbstract && !m.IsGenericMethodDefinition && !m.IsConstructor && m.GetMethodBody() != null)
                    .Cast<MethodBase>()
                    .Concat(AccessTools.GetDeclaredConstructors(typeof(ZX.Systems.ZXMapEvent)));

            [HarmonyPrefix]
            private static void Prefix() => _presentationDepth++;

            [HarmonyFinalizer]
            private static void Finalizer()
            {
                if (_presentationDepth > 0) _presentationDepth--;
            }
        }

        // Shot effect parameters (CShotEffect.UpdateDicParameters): the first unit with a shot effect that enters the world
        // in a game process makes the game load its "TemplateUnits" level once into a static cache, and every template
        // entity in it draws an ID (171 on alphabeta12). In a fresh process that happens during the first level load, on a
        // reload in the same process never: so a PC that loaded for the first time drew other entity IDs than one that
        // reloaded (a rejoin or a restarted game desynced at once), and every replay of a reloaded game (replays always
        // start a fresh process) failed at tick 1 (found 2026-12-03 with the user's evening games). Only looks: no draws
        // from the simulation's generators.
        [HarmonyPatch(typeof(ZX.Components.CShotEffect), nameof(ZX.Components.CShotEffect.UpdateDicParameters))]
        private static class ShotEffectScopePatch
        {
            [HarmonyPrefix]
            private static void Prefix() => _presentationDepth++;

            [HarmonyFinalizer]
            private static void Finalizer()
            {
                if (_presentationDepth > 0) _presentationDepth--;
            }
        }

        // Objects that are made once per process, or taken from a pool, and are not simulated: an entity template (e.g. the
        // cliff template, made the first time a map with cliffs loads), a template's prototype entity (made the first time
        // the template is used), and the drawing objects of the scene (sprites, clips: DXProjectObject). They drew IDs
        // from the simulation's generator, so a PC that loaded a game for the first time in its process drew other IDs
        // than one that reloaded (found 2026-12-04 with TestTraceLoadIds: 2 IDs more in a fresh process), and every unit
        // made afterwards got another ID there. Only presentation: no draws from the simulation's generators.
        [HarmonyPatch]
        private static class OncePerProcessScopePatch
        {
            private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                yield return AccessTools.Constructor(typeof(DXEntityTemplate), System.Type.EmptyTypes);
                yield return AccessTools.Constructor(typeof(DXProjectObject), System.Type.EmptyTypes);
                yield return AccessTools.PropertyGetter(typeof(DXEntityTemplate), nameof(DXEntityTemplate.Entity));
            }

            [HarmonyPrefix]
            private static void Prefix() => _presentationDepth++;

            [HarmonyFinalizer]
            private static void Finalizer()
            {
                if (_presentationDepth > 0) _presentationDepth--;
            }
        }

        // Simulation code = the logic tick (UpdatingGameLogic + holding SyncLogic), the sequential physics
        // step, or the level load (on the loading thread) - but not presentation code called from it.
        private static bool OnLogicTick =>
            Enabled && DXGame.IsIADeterministic && _presentationDepth == 0
            && ((UpdatingGameLogic() && Monitor.IsEntered(DXGame.SyncLogic)) || SequentialPhysics.InPhysicsStep || _loadDepth > 0
                || ParallelZombies.InPhaseA);

        [HarmonyPatch(typeof(DXRandom), nameof(DXRandom.Global), MethodType.Getter)]
        private static class GlobalPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(ref DXRandom __result)
            {
                if (ParallelZombies.InPhaseA && _presentationDepth == 0)
                {
                    Interlocked.Increment(ref RandomCalls);
                    __result = ParallelZombies.GlobalRandom();
                    return false;
                }
                if (!OnLogicTick)
                {
                    if (Enabled && DXGame.IsIADeterministic) NoteUnseeded("global random");
                    return true;
                }
                RandomCalls++;
                Trace("global");
                __result = _random;
                return false;
            }
        }

        // ---- Behaviour random (DXBehaviour<BData>.GlobalRandom): seeded in DeterministicClock. Only observed here. ----

        public static long BehaviourCalls;
        public static long BehaviourCallsOffTick;
        private static readonly System.Collections.Generic.HashSet<string> OffTickCallers =
            new System.Collections.Generic.HashSet<string>();

        // Harmony cannot patch members of the generic DXBehaviour<T>, so observe the generator itself:
        // every DXRandom draw goes through the private genrand_uint32.
        [HarmonyPatch(typeof(DXRandom), "genrand_uint32")]
        private static class BehaviourRandomPatch
        {
            [HarmonyPrefix]
            private static void Prefix(DXRandom __instance)
            {
                StackGuard.Check();
                if (!Enabled || !DXGame.IsIADeterministic) return;
                if (ParallelZombies.InPhaseA)
                {
                    // A zombie's own generators: fresh for this zombie and tick on their first draw.
                    if (ParallelZombies.IsZombieGenerator(__instance))
                    {
                        ParallelZombies.BeforeDraw(__instance);
                        if (ReferenceEquals(__instance, DXBehaviour<ZX.Behaviours.BData>._GlobalRandom)) Interlocked.Increment(ref BehaviourCalls);
                    }
                    return;
                }
                if (!ReferenceEquals(__instance, DXBehaviour<ZX.Behaviours.BData>._GlobalRandom)) return;
                if (OnLogicTick)
                {
                    BehaviourCalls++;
                    Trace("behaviour");
                    return;
                }
                // Simulation random used outside the simulation: this shifts the shared sequence.
                Interlocked.Increment(ref BehaviourCallsOffTick);
                string caller = CallerName();
                lock (OffTickCallers)
                {
                    if (OffTickCallers.Count < 20 && OffTickCallers.Add(caller))
                    {
                        Log.Info("Behaviour random used OFF the logic tick (thread " + Thread.CurrentThread.ManagedThreadId
                                 + ", updatingLogic=" + UpdatingGameLogic() + "): " + caller);
                    }
                }
            }
        }

        private static string CallerName(int depth = 4)
        {
            var sb = new StringBuilder();
            int n = 0;
            foreach (StackFrame f in new StackTrace(1, false).GetFrames() ?? new StackFrame[0])
            {
                Type t = f.GetMethod()?.DeclaringType;
                if (t == null || t.DeclaringType == typeof(SimRandom) || t == typeof(SimRandom) || t.Namespace == "HarmonyLib") continue;
                if (n > 0) sb.Append(" <- ");
                sb.Append(t.FullName).Append('.').Append(f.GetMethod().Name);
                if (++n == depth) break;
            }
            return sb.ToString();
        }

        // A taken entity ID: AddEntityToList then gives the entity a new DXGuid.New() ID, which can differ per player
        // (the restore desync of 2026-11-30 was this). Logged as an error in a deterministic game.

        [HarmonyPatch(typeof(DXGame), "AddEntityToList")]
        private static class AddEntityPatch
        {
            private static readonly AccessTools.FieldRef<DXGame, Dictionary<ulong, DXEntity>> EntitiesById =
                AccessTools.FieldRefAccess<DXGame, Dictionary<ulong, DXEntity>>("_EntitiesByID");

            [HarmonyPrefix]
            private static void Prefix(DXGame __instance, DXEntity entity)
            {
                if (!Enabled || !DXGame.IsIADeterministic || entity == null) return;
                // A taken ID makes AddEntityToList give the entity a new DXGuid.New() ID (its catch block).
                try
                {
                    Dictionary<ulong, DXEntity> byId = EntitiesById(__instance);
                    if (byId != null && byId.TryGetValue(entity.ID, out DXEntity other) && !ReferenceEquals(other, entity))
                        Log.Error("Entity ID " + entity.ID + " is taken: " + (entity.Template?.Name ?? entity.GetType().Name) + " at " + entity.Position
                                 + " vs " + (other.Template?.Name ?? other.GetType().Name) + " at " + other.Position + " (same object type: "
                                 + (other.GetType() == entity.GetType()) + ", simulation scope: " + OnLogicTick + ", thread "
                                 + Thread.CurrentThread.ManagedThreadId + ", tick " + (DeterminismTest.CurrentRecorder?.Tick ?? -1) + ") <- " + CallerName(8));
                }
                catch (Exception ex)
                {
                    Log.Error("AddEntityPatch: duplicate check failed", ex);
                }
            }
        }

        // Diagnostics: unseeded IDs / global random in a deterministic game, with their callers (distinct, logged once).
        // Presentation code does this every frame, so only the first draws after a level load get a stack trace.
        public static long UnseededCalls;
        private static int _unseededStackBudget = 500;
        private static readonly HashSet<string> UnseededCallers = new HashSet<string>();

        private static void NoteUnseeded(string kind)
        {
            Interlocked.Increment(ref UnseededCalls);
            if (Interlocked.Decrement(ref _unseededStackBudget) < 0) return;
            string caller = kind + ": " + CallerName(8);
            lock (UnseededCallers)
            {
                if (UnseededCallers.Count < 40 && UnseededCallers.Add(caller))
                    Log.Info("Unseeded " + kind + " in a deterministic game (thread " + Thread.CurrentThread.ManagedThreadId
                             + ", updatingLogic=" + UpdatingGameLogic() + ", tick " + (DeterminismTest.CurrentRecorder?.Tick ?? -1) + "): " + caller);
            }
        }

        [HarmonyPatch(typeof(DXGuid), nameof(DXGuid.New))]
        private static class GuidPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(ref ulong __result)
            {
                StackGuard.Check();
                if (ParallelZombies.InPhaseA && _presentationDepth == 0)
                {
                    Interlocked.Increment(ref IdCalls);
                    __result = ParallelZombies.NextId();
                    return false;
                }
                if (!OnLogicTick)
                {
                    // An unseeded ID in a deterministic game: harmless for presentation objects, a desync for entities.
                    if (Enabled && DXGame.IsIADeterministic) NoteUnseeded("ID");
                    return true;
                }
                IdCalls++;
                Trace("id");
                if (LoadIdCallers != null) lock (LoadIdCallers) { string c = CallerName(7); LoadIdCallers.TryGetValue(c, out int n); LoadIdCallers[c] = n + 1; }
                ulong id;
                do
                {
                    id = ((ulong)(uint)_ids.Next() << 32) | (uint)_ids.Next();
                } while (id == 0);
                __result = id;
                return false;
            }
        }
    }
}
