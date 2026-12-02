using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Where does a tick's time go? (ini Profile = true; off by default, it costs a little time itself.)
    /// Every 300 ticks it logs milliseconds per tick for: every entity class's own updates, every game system's
    /// start/finish update, the end-of-tick hook (our recorder and state hash), physics, the logic task as a whole,
    /// drawing, the frame start (orders), and how many CPU cores the game process used (process CPU time / wall time).
    /// </summary>
    internal static class Profiler
    {
        public static bool Enabled;
        private static readonly Dictionary<string, long> Buckets = new Dictionary<string, long>();
        private static readonly object Gate = new object();
        private static long _lastTick;
        private static readonly Stopwatch Wall = new Stopwatch();
        private static TimeSpan _cpuAtStart;
        private static int _frames;

        public static void Reset(bool enabled, bool zombieParts = false)
        {
            Enabled = enabled;
            lock (Gate) Buckets.Clear();
            _lastTick = 0;
            _frames = 0;
            Wall.Restart();
            _cpuAtStart = Process.GetCurrentProcess().TotalProcessorTime;
            if (enabled) { Log.Info("Profiler: on"); if (zombieParts) ZombieParts.Apply(); }
        }

        /// <summary>
        /// Where a zombie's update goes (research for parallel zombies). Patched only when the profiler is on: every
        /// per-tick update method of a zombie and its components, timed per method for zombies only, plus
        /// DXEntity.Update as a whole (the difference to "entity:Zombie" is the wrapper and our patches around it).
        /// </summary>
        private static class ZombieParts
        {
            private static bool _applied;
            [ThreadStatic] private static int _depth;

            public static void Apply()
            {
                if (_applied) return;
                _applied = true;
                var harmony = new Harmony("tabmultiplayer.profiler.zombies");
                var prefix = new HarmonyMethod(typeof(ZombieParts).GetMethod(nameof(Prefix), BindingFlags.Static | BindingFlags.NonPublic));
                var finalizer = new HarmonyMethod(typeof(ZombieParts).GetMethod(nameof(Finalizer), BindingFlags.Static | BindingFlags.NonPublic));
                int n = 0;
                var targets = new List<MethodInfo> { AccessTools.Method(typeof(DXEntity), "Update") };
                var names = new[] { "OnUpdate", "Entity_EventOnUpdate", "EventOnUpdate", "Entity_EventOnUpdate2" };
                foreach (Type t in AccessTools.GetTypesFromAssembly(typeof(ZX.ZXGame).Assembly))
                {
                    bool relevant = t == typeof(ZX.Entities.Zombie) || t == typeof(ZX.Entities.ZXEntity) || t == typeof(ZX.Entities.Unit)
                                    || (t.Namespace == "ZX.Components" && typeof(DXComponent).IsAssignableFrom(t));
                    if (!relevant || t.IsAbstract) continue;
                    foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        if (names.Contains(m.Name) && m.ReturnType == typeof(void) && m.GetMethodBody() != null) targets.Add(m);
                }
                foreach (MethodInfo m in targets)
                {
                    try { harmony.Patch(m, prefix: prefix, finalizer: finalizer); n++; }
                    catch (Exception ex) { Log.Error("Profiler: could not patch " + m.DeclaringType.Name + "." + m.Name, ex); }
                }
                Log.Info("Profiler: timing " + n + " update methods of zombies");
            }

            private static readonly Dictionary<MethodBase, int> Index = new Dictionary<MethodBase, int>();
            private static readonly List<string> Names = new List<string>();
            private static long[] _time = new long[0], _calls = new long[0];

            private static DXEntity EntityOf(object instance) => instance as DXEntity ?? (instance as DXComponent)?.Entity;

            private static void Prefix(object __instance, out long __state)
            {
                __state = 0;
                if (!Enabled || !(EntityOf(__instance) is ZX.Entities.Zombie)) return;
                __state = Stopwatch.GetTimestamp();
            }

            private static void Finalizer(MethodBase __originalMethod, long __state)
            {
                if (__state == 0) return;
                long dt = Stopwatch.GetTimestamp() - __state;
                if (!Index.TryGetValue(__originalMethod, out int i))
                {
                    lock (Index)
                    {
                        if (!Index.TryGetValue(__originalMethod, out i))
                        {
                            i = Names.Count;
                            Names.Add(__originalMethod.DeclaringType.Name + "." + __originalMethod.Name);
                            Array.Resize(ref _time, i + 1);
                            Array.Resize(ref _calls, i + 1);
                            Index[__originalMethod] = i;
                        }
                    }
                }
                System.Threading.Interlocked.Add(ref _time[i], dt); // zombies may update on many threads
                System.Threading.Interlocked.Increment(ref _calls[i]);
            }

            /// <summary>ms per tick and calls per tick of each timed method; then cleared.</summary>
            public static string Report(long ticks)
            {
                if (Names.Count == 0) return "";
                var sb = new StringBuilder(" | zombie parts (ms, calls per tick):");
                for (int i = 0; i < Names.Count; i++)
                {
                    if (_calls[i] == 0) continue;
                    sb.Append(' ').Append(Names[i]).Append('=').Append((_time[i] * 1000.0 / Stopwatch.Frequency / ticks).ToString("0.00"))
                      .Append('/').Append((_calls[i] / ticks).ToString());
                    _time[i] = 0; _calls[i] = 0;
                }
                return sb.ToString();
            }
        }
        /// <summary>Zombie census (profiler): how many zombies, and how many are disabled (waiting until watched).</summary>
        public static string ZombieCensus()
        {
            int all = 0, disabled = 0, attacking = 0;
            foreach (DXEntity e in DXGame.Current.EntitiesOfType(typeof(ZX.Entities.Zombie)))
            {
                if (!(e is ZX.Entities.Zombie z) || z.Disposed) continue;
                all++;
                if (!z.Enabled) disabled++;
                if (z.AttackCommandCenter) attacking++;
            }
            return "zombies " + all + " (disabled " + disabled + ", attacking the Command Center " + attacking + ")";
        }

        public static void Add(string bucket, long ticks)
        {
            lock (Gate) Buckets[bucket] = (Buckets.TryGetValue(bucket, out long t) ? t : 0) + ticks;
        }

        /// <summary>A count per tick (e.g. how many entities moved), reported as the average per tick.</summary>
        public static void Count(string name, long n)
        {
            lock (Gate) Counts[name] = (Counts.TryGetValue(name, out long c) ? c : 0) + n;
        }

        private static readonly Dictionary<string, long> Counts = new Dictionary<string, long>();

        /// <summary>Logic thread, end of a tick.</summary>
        public static void OnTickEnd(long tick)
        {
            if (!Enabled || tick < _lastTick + 300) return;
            long n = tick - _lastTick;
            _lastTick = tick;
            double wallMs = Wall.Elapsed.TotalMilliseconds;
            TimeSpan cpu = Process.GetCurrentProcess().TotalProcessorTime;
            double cores = wallMs > 0 ? (cpu - _cpuAtStart).TotalMilliseconds / wallMs : 0;
            List<KeyValuePair<string, long>> top;
            List<KeyValuePair<string, long>> counts;
            lock (Gate)
            {
                top = Buckets.OrderByDescending(kv => kv.Value).Take(30).ToList();
                Buckets.Clear();
                counts = Counts.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
                Counts.Clear();
            }
            var sb = new StringBuilder();
            sb.Append("Profiler at tick ").Append(tick).Append(": ").Append((n * 1000.0 / Math.Max(1, wallMs)).ToString("0.0"))
              .Append(" ticks/s, ").Append((_frames * 1000.0 / Math.Max(1, wallMs)).ToString("0")).Append(" frames/s, CPU ")
              .Append(cores.ToString("0.00")).Append(" cores of ").Append(Environment.ProcessorCount).Append(", entities ")
              .Append(DXGame.Current?.Entities?.Count() ?? 0).Append(", ").Append(ZombieCensus()).Append(" | ms per tick:");
            foreach (var kv in top)
                sb.Append(' ').Append(kv.Key).Append('=').Append((kv.Value * 1000.0 / Stopwatch.Frequency / n).ToString("0.00"));
            if (counts.Count > 0)
            {
                sb.Append(" | per tick:");
                foreach (var kv in counts) sb.Append(' ').Append(kv.Key).Append('=').Append((kv.Value / (double)n).ToString("0"));
            }
            sb.Append(ZombieParts.Report(n));
            Log.Info(sb.ToString());
            Wall.Restart();
            _cpuAtStart = cpu;
            _frames = 0;
        }

        // ---------------- measuring points ----------------

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, string> EntityBuckets = new System.Collections.Concurrent.ConcurrentDictionary<Type, string>();
        private static string EntityBucket(DXEntity e) => EntityBuckets.GetOrAdd(e.GetType(), t => "entity:" + t.Name);

        [HarmonyPatch(typeof(DXGame), "UpdateEntityIsolated")]
        private static class EntityPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static void Prefix(out long __state) => __state = Enabled && !ParallelZombies.InPhaseA ? Stopwatch.GetTimestamp() : 0;

            [HarmonyFinalizer, HarmonyPriority(Priority.Last)]
            private static void Finalizer(DXEntity entity, long __state)
            {
                if (__state != 0) Add(EntityBucket(entity), Stopwatch.GetTimestamp() - __state);
            }
        }

        /// <summary>Every game system's per-tick work (DXSystem subclasses and IDXSystem implementations).</summary>
        [HarmonyPatch]
        private static class SystemsPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                var names = new[] { "OnStartUpdate", "OnFinishUpdate", "System_OnStartUpdate", "System_OnFinishUpdate" };
                foreach (Assembly asm in new[] { typeof(DXGame).Assembly, typeof(ZX.ZXGame).Assembly })
                    foreach (Type t in AccessTools.GetTypesFromAssembly(asm))
                    {
                        if (t.IsAbstract || t.IsInterface) continue;
                        bool system = typeof(DXSystem).IsAssignableFrom(t) || t.GetInterfaces().Any(i => i.Name == "IDXSystem");
                        if (!system) continue;
                        foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                            if (!m.IsAbstract && m.GetMethodBody() != null && names.Any(n => m.Name == n || m.Name.EndsWith("." + n)))
                                yield return m;
                    }
            }

            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static void Prefix(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0;

            [HarmonyFinalizer, HarmonyPriority(Priority.Last)]
            private static void Finalizer(MethodBase __originalMethod, long __state)
            {
                if (__state == 0) return;
                string name = __originalMethod.Name;
                Add("system:" + __originalMethod.DeclaringType.Name + "." + name.Substring(name.LastIndexOf('.') + 1).Replace("System_", ""), Stopwatch.GetTimestamp() - __state);
            }
        }

        private static void Time(string bucket, ref long state)
        {
            if (state != 0) Add(bucket, Stopwatch.GetTimestamp() - state);
        }

        [HarmonyPatch(typeof(DXPhysicWorld), nameof(DXPhysicWorld.UpdateDefaultTime))]
        private static class PhysicsPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)] private static void Prefix(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0;
            [HarmonyFinalizer, HarmonyPriority(Priority.Last)] private static void Finalizer(long __state) => Time("physics", ref __state);
        }

        [HarmonyPatch(typeof(DXPhysicWorld), nameof(DXPhysicWorld.Step))]
        private static class PhysicsStepPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)] private static void Prefix(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0;
            [HarmonyFinalizer, HarmonyPriority(Priority.Last)] private static void Finalizer(long __state) => Time("physics: native step", ref __state);
        }

        [HarmonyPatch(typeof(DXGame), "SetCamera")]
        private static class SetCameraPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)] private static void Prefix(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0;
            [HarmonyFinalizer, HarmonyPriority(Priority.Last)] private static void Finalizer(long __state) => Time("frame:SetCamera(systems+logic+physics)", ref __state);
        }

        [HarmonyPatch(typeof(DXGame), "RenderFrame")]
        private static class RenderPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)] private static void Prefix(out long __state) { __state = Enabled ? Stopwatch.GetTimestamp() : 0; _frames++; }
            [HarmonyFinalizer, HarmonyPriority(Priority.Last)] private static void Finalizer(long __state) => Time("frame:RenderFrame(all)", ref __state);
        }

        [HarmonyPatch(typeof(DXGame), "StartFrame")]
        private static class StartFramePatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)] private static void Prefix(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0;
            [HarmonyFinalizer, HarmonyPriority(Priority.Last)] private static void Finalizer(long __state) => Time("frame:StartFrame(orders+input)", ref __state);
        }

        [HarmonyPatch(typeof(DXGame), "WaitForGameLogic")]
        private static class WaitPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)] private static void Prefix(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0;
            [HarmonyFinalizer, HarmonyPriority(Priority.Last)] private static void Finalizer(long __state) => Time("frame:waiting for logic", ref __state);
        }
    }
}
