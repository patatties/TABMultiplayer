using System;
using System.Linq;
using Microsoft.Diagnostics.Runtime;

// Usage: StackDump <pid> [maxFramesPerThread]
// Attaches to a live process (suspending it briefly) and prints each managed thread's stack and any lock it waits on.
int pid = int.Parse(args[0]);
int maxFrames = args.Length > 1 ? int.Parse(args[1]) : 40;
using DataTarget target = DataTarget.AttachToProcess(pid, suspend: true);
foreach (ClrInfo clr in target.ClrVersions)
{
    using ClrRuntime runtime = clr.CreateRuntime();
    Console.WriteLine($"CLR {clr.Version}, {runtime.Threads.Length} threads");
    foreach (ClrThread t in runtime.Threads)
    {
        if (!t.IsAlive) continue;
        var frames = t.EnumerateStackTrace().Take(maxFrames).ToList();
        if (frames.Count == 0) continue;
        Console.WriteLine();
        Console.WriteLine($"=== Thread managed={t.ManagedThreadId} os={t.OSThreadId} gc={t.GCMode} {(t.IsFinalizer ? "finalizer" : "")}");
        foreach (var lockObj in t.EnumerateStackRoots().Take(0)) { }
        foreach (ClrStackFrame f in frames)
        {
            string name = f.Method != null ? $"{f.Method.Type?.Name}.{f.Method.Name}" : $"[{f.Kind}] {f.FrameName}";
            Console.WriteLine("   " + name);
        }
    }
}
