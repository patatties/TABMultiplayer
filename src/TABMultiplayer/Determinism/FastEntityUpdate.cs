using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Speed (2026-12-01): a 512 map has ~78,000 entities, ~70,000 of them plain DXEntity decoration (trees, grass,
    /// rocks). Their update does nothing but "LastH = _H" (DXEntity.OnUpdate is empty and they have no update handlers),
    /// yet every one went through UpdateEntityIsolated and all its patches, one by one in deterministic mode: ~9 ms per
    /// tick. The logic loop now calls this method instead: such an entity only gets its LastH set (exactly what its
    /// update did), every other entity goes through UpdateEntityIsolated as before. The same on every PC.
    /// </summary>
    internal static class FastEntityUpdate
    {
        private static readonly Action<DXEntity> Isolated =
            AccessTools.MethodDelegate<Action<DXEntity>>(AccessTools.Method(typeof(DXGame), "UpdateEntityIsolated"));
        private static readonly AccessTools.FieldRef<DXEntity, Action> UpdateHandlers =
            AccessTools.FieldRefAccess<DXEntity, Action>("EventOnUpdate");
        private static readonly AccessTools.FieldRef<DXEntity, float> H = AccessTools.FieldRefAccess<DXEntity, float>("_H");

        public static long Skipped;
        private static long _passStart;

        /// <summary>Profiler: the entity pass ends where the zombie phase starts (ParallelZombies.RunPhase).</summary>
        public static void EndPass()
        {
            if (_passStart == 0) return;
            if (Profiler.Enabled) Profiler.Add("logic: entity pass", System.Diagnostics.Stopwatch.GetTimestamp() - _passStart);
            _passStart = 0;
        }


        // ---------------- the pass on all cores (2026-12-02 night) ----------------

        /// <summary>ini TestParallelEntityPass (default on): measurement switch.</summary>
        public static bool ParallelPass = true;
        private static readonly AccessTools.FieldRef<DXGame, List<DXEntity>> Entities = AccessTools.FieldRefAccess<DXGame, List<DXEntity>>("_Entities");
        private static readonly List<DXEntity> NoEntities = new List<DXEntity>();
        private static readonly Func<DXEntity, bool> Freeing =
            AccessTools.MethodDelegate<Func<DXEntity, bool>>(AccessTools.PropertyGetter(typeof(DXEntity), "FreeingToPool"));
        private static byte[] _kind = new byte[0];
        private static long _removals;
        public static long Fallbacks;

        /// <summary>
        /// Speed: the deterministic entity loop of the logic task still visited every entity one by one (~131,000 on 512
        /// nightmare, ~9 ms per tick in cache misses alone, of which only ~1 ms real updates). The loop's two reads of
        /// DXGame._Entities call this instead. It runs the whole pass and returns an empty list, so the game's loop ends at
        /// once. The pass: first, on all cores, every entity is looked at once (reads its own fields only): skipped
        /// (none, disposed, being freed), decoration (gets its LastH, exactly what its update does; LastH is only drawn), or
        /// one to update. Then, one by one in list order as before, only the ones to update: zombies are collected for the
        /// zombie phase in the same order, every other entity runs its update. Entities added during the pass (at the end
        /// of the list) go the old way. If an entity leaves the list during the pass (the rest shifts), the rest of the pass
        /// goes the old way from that index on, as the game's loop would have.
        /// </summary>
        public static List<DXEntity> PassList(DXGame game)
        {
            List<DXEntity> list = Entities(game);
            if (!ParallelPass || !DXGame.IsIADeterministic || !ParallelZombies.Enabled || list == null || list.Count < 4096) return list;
            RunPass(list);
            return NoEntities;
        }

        private static void RunPass(List<DXEntity> list)
        {
            if (_passStart == 0 && Profiler.Enabled) _passStart = System.Diagnostics.Stopwatch.GetTimestamp();
            int n = list.Count;
            if (_kind.Length < n) _kind = new byte[n * 2];
            byte[] kind = _kind;
            ParallelZombies.For(n, i =>
            {
                DXEntity e = list[i];
                if (e == null || e.Disposed || Freeing(e)) { kind[i] = 0; return; }
                if (e.GetType() == typeof(DXEntity) && UpdateHandlers(e) == null) { e.LastH = H(e); kind[i] = 1; return; }
                kind[i] = e is ZX.Entities.Zombie ? (byte)3 : (byte)2; // 3: a zombie, collected without touching it again
            });
            long classified = System.Diagnostics.Stopwatch.GetTimestamp();
            if (Profiler.Enabled && _passStart != 0) Profiler.Add("logic: entity pass: look at all (parallel)", classified - _passStart);
            long removals = System.Threading.Volatile.Read(ref _removals);
            // The zombies first, in list order: all of them come before anything added during the pass (at the end), and
            // the other entities' updates do not collect zombies, so the zombie phase gets the same order.
            int collectedBefore = ParallelZombies.CollectedCount;
            CollectZombies(list, kind, n);
            long zombiesDone = System.Diagnostics.Stopwatch.GetTimestamp();
            if (Profiler.Enabled) Profiler.Add("logic: entity pass: zombies collected", zombiesDone - classified);
            int j = 0, updated = 0;
            long inUpdates = 0;
            for (; j < list.Count; j++)
            {
                if (System.Threading.Volatile.Read(ref _removals) != removals)
                {
                    // The list shifted: from here on the old way, which collects the zombies from j on itself.
                    int keep = collectedBefore;
                    for (int i = 0; i < j && i < n; i++) if (kind[i] == 3) keep++;
                    ParallelZombies.TrimCollected(keep);
                    Fallbacks++;
                    if (Profiler.Enabled) Profiler.Count("entity pass: old way after a removal", 1);
                    break;
                }
                if (j < n && kind[j] != 2) continue;
                DXEntity e = list[j];
                if (e != null && !e.Disposed && !Freeing(e))
                {
                    long u0 = Profiler.Enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    Update(e);
                    updated++;
                    if (u0 != 0) inUpdates += System.Diagnostics.Stopwatch.GetTimestamp() - u0;
                }
            }
            if (Profiler.Enabled) { Profiler.Count("entity pass: updated one by one", updated); Profiler.Add("logic: entity pass: inside the updates", inUpdates); Profiler.Add("logic: entity pass: one by one", System.Diagnostics.Stopwatch.GetTimestamp() - zombiesDone); }
            for (; j < list.Count; j++) // the old way
            {
                DXEntity e = list[j];
                if (e != null && !e.Disposed && !Freeing(e)) Update(e);
            }
        }


        private static void CollectZombies(List<DXEntity> list, byte[] kind, int n)
        {
            for (int i = 0; i < n; i++) if (kind[i] == 3) ParallelZombies.CollectKnownZombie(list[i]);
        }
        [HarmonyPatch(typeof(DXGame), "RemoveEntityFromList")]
        private static class RemovalPatch
        {
            [HarmonyPrefix] private static void Prefix() => System.Threading.Interlocked.Increment(ref _removals);
        }

        public static void Update(DXEntity entity)
        {
            if (_passStart == 0 && Profiler.Enabled) _passStart = System.Diagnostics.Stopwatch.GetTimestamp();
            if (ParallelZombies.Collect(entity)) return; // updated in the zombie phase right after this pass
            if (DXGame.IsIADeterministic && entity.GetType() == typeof(DXEntity) && UpdateHandlers(entity) == null)
            {
                entity.LastH = H(entity);
                Skipped++;
                return;
            }
            Isolated(entity);
        }

        /// <summary>The logic task's body (a compiler-made method of DXGame): its calls to UpdateEntityIsolated.</summary>
        [HarmonyPatch]
        private static class LogicLoopPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                var types = new List<Type> { typeof(DXGame) };
                types.AddRange(typeof(DXGame).GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public));
                foreach (Type t in types)
                    foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        if (m.Name.Contains("<UpdateGameLogic>")) yield return m;
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
            {
                MethodInfo isolated = AccessTools.Method(typeof(DXGame), "UpdateEntityIsolated");
                MethodInfo fast = AccessTools.Method(typeof(FastEntityUpdate), nameof(Update));
                MethodInfo zombiePhase = AccessTools.Method(typeof(ParallelZombies), nameof(ParallelZombies.RunPhase));
                FieldInfo onUpdate = AccessTools.Field(typeof(DXGame), "EventOnUpdate");
                FieldInfo entities = AccessTools.Field(typeof(DXGame), "_Entities");
                MethodInfo passList = AccessTools.Method(typeof(FastEntityUpdate), nameof(PassList));
                int n = 0, phase = 0, reads = 0;
                bool hasEntityPass = false;
                var list = instructions.ToList();
                foreach (CodeInstruction ins in list) if (ins.Calls(isolated)) hasEntityPass = true;
                bool mainBody = onUpdate != null && list.Any(i => i.LoadsField(onUpdate)); // not the parallel branch's closure
                foreach (CodeInstruction ins in list)
                {
                    // The zombie phase right after the entity pass, before the end-of-update handlers.
                    if (hasEntityPass && phase == 0 && onUpdate != null && ins.LoadsField(onUpdate))
                    {
                        var call = new CodeInstruction(OpCodes.Call, zombiePhase);
                        call.labels.AddRange(ins.labels);
                        ins.labels.Clear();
                        call.blocks.AddRange(ins.blocks);
                        ins.blocks.Clear();
                        yield return call;
                        phase++;
                    }
                    if (ins.Calls(isolated)) { ins.opcode = OpCodes.Call; ins.operand = fast; n++; }
                    // The deterministic loop's two reads of _Entities (the first two in the method; the third is the
                    // parallel branch for non-deterministic games): this = DXGame is on the stack, PassList takes it.
                    if (hasEntityPass && mainBody && reads < 2 && ins.LoadsField(entities)) { ins.opcode = OpCodes.Call; ins.operand = passList; reads++; }
                    yield return ins;
                }
                Log.Info("FastEntityUpdate: " + n + " call(s) replaced in " + original.Name + (phase > 0 ? ", zombie phase inserted" : "")
                         + (hasEntityPass ? ", " + reads + " entity list read(s) to the parallel pass" : ""));
            }
        }
    }
}
