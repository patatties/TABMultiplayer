using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Microsoft.Diagnostics.Runtime;

// Usage: StackSampler <pid> [samples=200] [intervalMs=40] [top=35]
// Suspends the process briefly per sample, reads every managed thread's stack and counts, per kind of thread
// (zombie phase workers, logic task, main thread, other), how often each method is on the stack (inclusive) and on
// top of it (exclusive). Sampling slows the game while it runs; the proportions are what matter.
// Usage: StackSampler heap <pid> [snapshots=5] [top=40]
// Counts the young (generation 0) objects on the heap by type: what the game allocates right now.
if (args[0] == "heap")
{
    int hpid = int.Parse(args[1]);
    int snaps = args.Length > 2 ? int.Parse(args[2]) : 5;
    int htop = args.Length > 3 ? int.Parse(args[3]) : 40;
    var cnt = new Dictionary<string, (long N, long Bytes)>();
    long total = 0;
    for (int s = 0; s < snaps; s++)
    {
        using (DataTarget target = DataTarget.AttachToProcess(hpid, suspend: true))
        using (ClrRuntime runtime = target.ClrVersions[0].CreateRuntime())
        {
            ClrHeap heap = runtime.Heap;
            foreach (ClrSegment seg in heap.Segments)
            {
                if (seg.Kind != GCSegmentKind.Ephemeral && seg.Kind != GCSegmentKind.Generation0) continue;
                foreach (ClrObject o in seg.EnumerateObjects())
                {
                    if (!o.IsValid || seg.GetGeneration(o.Address) != Generation.Generation0) continue;
                    string name = o.Type?.Name ?? "?";
                    ulong size = o.Size;
                    cnt[name] = cnt.TryGetValue(name, out var v) ? (v.N + 1, v.Bytes + (long)size) : (1, (long)size);
                    total += (long)size;
                }
            }
        }
        Thread.Sleep(700);
    }
    Console.WriteLine($"gen0 objects over {snaps} snapshot(s): {total / 1024} KB");
    foreach (var kv in cnt.OrderByDescending(k => k.Value.Bytes).Take(htop))
        Console.WriteLine($"  {kv.Value.Bytes * 100.0 / Math.Max(1, total),5:0.0}%  {kv.Value.Bytes / 1024,8} KB  {kv.Value.N,9}  {kv.Key}");
    return;
}
int pid = int.Parse(args[0]);
int samples = args.Length > 1 ? int.Parse(args[1]) : 200;
int interval = args.Length > 2 ? int.Parse(args[2]) : 40;
int top = args.Length > 3 ? int.Parse(args[3]) : 35;
var incl = new Dictionary<string, Dictionary<string, int>>();
var excl = new Dictionary<string, Dictionary<string, int>>();
var stacksPerKind = new Dictionary<string, int>();
var pairs = new Dictionary<string, Dictionary<string, int>>();
void Add(Dictionary<string, Dictionary<string, int>> d, string kind, string m)
{
    if (!d.TryGetValue(kind, out var k)) d[kind] = k = new Dictionary<string, int>();
    k[m] = k.TryGetValue(m, out int c) ? c + 1 : 1;
}
var sw = Stopwatch.StartNew();
int taken = 0;
for (int s = 0; s < samples; s++)
{
    try
    {
        using DataTarget target = DataTarget.AttachToProcess(pid, suspend: true);
        using ClrRuntime runtime = target.ClrVersions[0].CreateRuntime();
        foreach (ClrThread t in runtime.Threads)
        {
            if (!t.IsAlive) continue;
            var names = t.EnumerateStackTrace().Take(80).Select(f => f.Method != null ? $"{f.Method.Type?.Name}.{f.Method.Name}" : null).Where(n => n != null).ToList();
            if (names.Count == 0) continue;
            string joined = string.Join("|", names);
            string kind = joined.Contains("RunQuiet") ? "zombie phase A worker"
                : joined.Contains("<UpdateGameLogic>") ? "logic task"
                : joined.Contains("Window_Paint") || joined.Contains("Application.Run") ? "main thread"
                : "other";
            // Idle pool threads waiting for work are not interesting.
            if (kind == "other" && (names[0].Contains("Wait") || names[0].Contains("Sleep") || names[0].Contains("Join"))) continue;
            stacksPerKind[kind] = stacksPerKind.TryGetValue(kind, out int n) ? n + 1 : 1;
            Add(excl, kind, names[0]);
            Add(pairs, kind, string.Join(" <- ", names.Take(4)));
            foreach (string m in names.Distinct()) Add(incl, kind, m);
        }
        taken++;
    }
    catch (Exception ex) { Console.Error.WriteLine("sample failed: " + ex.Message); }
    Thread.Sleep(interval);
}
Console.WriteLine($"{taken} samples in {sw.Elapsed.TotalSeconds:0.0} s");
foreach (string kind in stacksPerKind.Keys.OrderByDescending(k => stacksPerKind[k]))
{
    int total = stacksPerKind[kind];
    Console.WriteLine();
    Console.WriteLine($"=== {kind}: {total} stacks");
    Console.WriteLine("  -- on top (exclusive):");
    foreach (var kv in excl[kind].OrderByDescending(kv => kv.Value).Take(top)) Console.WriteLine($"  {100.0 * kv.Value / total,5:0.0}%  {kv.Key}");
    Console.WriteLine("  -- top four frames:");
    foreach (var kv in pairs[kind].OrderByDescending(kv => kv.Value).Take(top)) Console.WriteLine($"  {100.0 * kv.Value / total,5:0.0}%  {kv.Key}");
    Console.WriteLine("  -- on the stack (inclusive):");
    foreach (var kv in incl[kind].OrderByDescending(kv => kv.Value).Take(top)) Console.WriteLine($"  {100.0 * kv.Value / total,5:0.0}%  {kv.Key}");
}
