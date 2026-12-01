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

        public static void Reset(bool enabled)
        {
            Enabled = enabled;
            lock (Gate) Buckets.Clear();
            _lastTick = 0;
            _frames = 0;
            Wall.Restart();
            _cpuAtStart = Process.GetCurrentProcess().TotalProcessorTime;
            if (enabled) Log.Info("Profiler: on");
        }

        public static void Add(string bucket, long ticks)
        {
            lock (Gate) Buckets[bucket] = (Buckets.TryGetValue(bucket, out long t) ? t : 0) + ticks;
        }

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
            lock (Gate)
            {
                top = Buckets.OrderByDescending(kv => kv.Value).Take(16).ToList();
                Buckets.Clear();
            }
            var sb = new StringBuilder();
            sb.Append("Profiler at tick ").Append(tick).Append(": ").Append((n * 1000.0 / Math.Max(1, wallMs)).ToString("0.0"))
              .Append(" ticks/s, ").Append((_frames * 1000.0 / Math.Max(1, wallMs)).ToString("0")).Append(" frames/s, CPU ")
              .Append(cores.ToString("0.00")).Append(" cores of ").Append(Environment.ProcessorCount).Append(", entities ")
              .Append(DXGame.Current?.Entities?.Count() ?? 0).Append(" | ms per tick:");
            foreach (var kv in top)
                sb.Append(' ').Append(kv.Key).Append('=').Append((kv.Value * 1000.0 / Stopwatch.Frequency / n).ToString("0.00"));
            Log.Info(sb.ToString());
            Wall.Restart();
            _cpuAtStart = cpu;
            _frames = 0;
        }

        // ---------------- measuring points ----------------

        [HarmonyPatch(typeof(DXGame), "UpdateEntityIsolated")]
        private static class EntityPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static void Prefix(out long __state) => __state = Enabled ? Stopwatch.GetTimestamp() : 0;

            [HarmonyFinalizer, HarmonyPriority(Priority.Last)]
            private static void Finalizer(DXEntity entity, long __state)
            {
                if (__state != 0) Add("entity:" + entity.GetType().Name, Stopwatch.GetTimestamp() - __state);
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
