using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Finds endless recursion before it kills the game. A StackOverflowException ends the process without any trace
    /// (2026-11-29: a desynced client crashed right after a right-click, and no debugger dump could be made). Called
    /// from our hottest patches (every DXRandom draw, every entity ID): when the stack is nearly full,
    /// EnsureSufficientExecutionStack throws a normal exception; the first time, the stack is written to
    /// stackguard[.iN].log (top frames and the most repeated methods = the loop), then the exception goes on, so game
    /// code may still stop the recursion instead of crashing.
    /// </summary>
    internal static class StackGuard
    {
        private static int _reported;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Check()
        {
            try { RuntimeHelpers.EnsureSufficientExecutionStack(); }
            catch (InsufficientExecutionStackException)
            {
                Report();
                throw;
            }
        }

        /// <summary>
        /// Test only ("TestStackGuardWide = true"): put the check in front of every method of the game's command,
        /// level-screen, component and behaviour code, to catch a recursion that draws no random numbers or IDs.
        /// Each method is patched separately; failures are counted, not fatal.
        /// </summary>
        public static void ApplyWide(HarmonyLib.Harmony harmony)
        {
            var prefix = new HarmonyLib.HarmonyMethod(typeof(StackGuard).GetMethod(nameof(WidePrefix), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic));
            System.Reflection.Assembly game = typeof(ZX.ZXGame).Assembly;
            int patched = 0, failed = 0;
            foreach (Type t in HarmonyLib.AccessTools.GetTypesFromAssembly(game))
            {
                string ns = t.Namespace ?? "";
                bool wanted = ns == "ZX.Commands" || ns == "ZX.Components" || ns == "ZX.Behaviours" || t == typeof(ZX.ZXSystem_GameLevel)
                              || (t.DeclaringType != null && (t.DeclaringType.Namespace == "ZX.Behaviours" || t.DeclaringType == typeof(ZX.ZXSystem_GameLevel)));
                if (!wanted || t.IsGenericTypeDefinition || t.IsInterface) continue;
                foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                {
                    if (m.IsAbstract || m.IsGenericMethodDefinition || m.GetMethodBody() == null || m.ContainsGenericParameters) continue;
                    try { harmony.Patch(m, prefix: prefix); patched++; }
                    catch { failed++; }
                }
            }
            Log.Info("StackGuard: wide test mode, guarded " + patched + " game methods (" + failed + " could not be patched)");
        }

        private static void WidePrefix() => Check();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Report()
        {
            if (Interlocked.Exchange(ref _reported, 1) != 0) return;
            try
            {
                StackFrame[] frames = new StackTrace(2, false).GetFrames() ?? new StackFrame[0];
                string Name(StackFrame f)
                {
                    var m = f.GetMethod();
                    return m == null ? "?" : (m.DeclaringType?.FullName ?? "?") + "." + m.Name;
                }
                var text = new StringBuilder();
                text.AppendLine("Stack nearly full at " + DateTime.Now.ToString("HH:mm:ss.fff") + ", tick " + DeterministicClock.Ticks + ", " + frames.Length + " frames, thread " + Thread.CurrentThread.ManagedThreadId);
                text.AppendLine("== most repeated methods (the recursion):");
                foreach (var g in frames.Select(Name).GroupBy(n => n).OrderByDescending(g => g.Count()).Take(15))
                    text.AppendLine("  " + g.Count().ToString().PadLeft(6) + "  " + g.Key);
                text.AppendLine("== top 80 frames:");
                foreach (StackFrame f in frames.Take(80)) text.AppendLine("  " + Name(f));
                text.AppendLine("== bottom 40 frames (how it started):");
                foreach (StackFrame f in frames.Skip(Math.Max(0, frames.Length - 40))) text.AppendLine("  " + Name(f));
                File.WriteAllText(Path.Combine(ModEntry.Mod.ModPath, "stackguard" + Instance.FileSuffix + ".log"), text.ToString());
                Log.Error("StackGuard: endless recursion detected, stack written to stackguard" + Instance.FileSuffix + ".log");
            }
            catch
            {
                // nothing more we can do this deep in the stack
            }
        }
    }
}
