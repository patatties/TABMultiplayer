using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using DXVision;
using HarmonyLib;
using ZX.Behaviours;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Diagnostics for the first-ticks desync of new co-op maps (ini RecordHiddenState=true; off by default, nothing is
    /// patched then). 2026-12-04: idle zombies turn a few ticks earlier or later, or to another side, in one run than in
    /// another, also when one PC replays its own recording; positions and velocities stay equal. The turn follows the
    /// moment the zombie walks (sprite action Walk, "pulled" by the push of its neighbours, or a roam), which the state
    /// hash does not see. Two parts:
    ///  - hidden.csv in the recording folder: per tick of the dense window (the first 60), for every zombie, the state that
    ///    decides a turn: sprite action and its start time, pulled flag, movement mode and speed, target angle and
    ///    position, path length, and the behaviour's node, wait and target. Diff two runs (sort by tick,id) to find the
    ///    first field that differs.
    ///  - writes to that state from outside the simulation (a thread that is not the logic tick, the physics step, the
    ///    zombie phase or the clock step: the drawing, UI, network): logged with tick, thread and callers (first 40 kinds),
    ///    as "HiddenStateProbe: off-simulation write".
    /// </summary>
    internal static class HiddenStateProbe
    {
        /// <summary>Set at start (ModEntry) from the ini: the patches exist only then.</summary>
        public static bool Wanted;

        private static readonly HashSet<string> Logged = new HashSet<string>();

        /// <summary>Last tick each zombie's update ran (not skipped as a far zombie), first 60 ticks only.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, long> LastRun =
            new System.Collections.Concurrent.ConcurrentDictionary<ulong, long>();

        /// <summary>Zombie phase (any thread): this zombie's update runs this tick.</summary>
        public static void MarkRun(DXEntity e, long tick)
        {
            if (tick <= 60) LastRun[e.ID] = tick;
        }

        /// <summary>Level load (ParallelZombies.Reset).</summary>
        public static void Reset() => LastRun.Clear();

        private static string[] _rows = new string[0];

        /// <summary>End of a tick (logic thread, StateRecorder): one row per zombie, sorted by ID.</summary>
        public static void AppendRows(List<DXEntity> list, int tick, StringBuilder into)
        {
            if (!Wanted || list == null) return;
            int n = list.Count;
            if (_rows.Length < n) _rows = new string[n * 2];
            string[] rows = _rows;
            ParallelZombies.For(n, i =>
            {
                rows[i] = null;
                if (!(list[i] is Zombie z) || z.Disposed) return;
                try { rows[i] = Row(z); }
                catch (Exception ex) { rows[i] = z.ID.ToString(CultureInfo.InvariantCulture) + ",row failed " + ex.GetType().Name; }
            });
            var sorted = new List<string>(n / 2);
            for (int i = 0; i < n; i++) if (rows[i] != null) sorted.Add(rows[i]);
            sorted.Sort(StringComparer.Ordinal);
            foreach (string r in sorted) into.Append(tick).Append(',').AppendLine(r);
        }

        public const string Header = "tick,id,template,action,spriteAction,timeAnimStart,pulled,moveMode,speed,targetAngle,targetPos,path,far,node,waitStart,waitDuration,bTargetPos,bTargetAngle,cellActivity";

        private static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        private static string P(System.Drawing.PointF? p) => p.HasValue ? F(p.Value.X) + ";" + F(p.Value.Y) : "-";

        private static string Row(Zombie z)
        {
            CSprite s = z.get_CSprite();
            CMovable m = z.get_CMovable();
            BData d = z.get_CBehaviour()?._Behaviour?.Data;
            var sb = new StringBuilder(160);
            sb.Append(z.ID.ToString(CultureInfo.InvariantCulture)).Append(',').Append(z.Template?.Name ?? z.GetType().Name).Append(',');
            if (s != null) sb.Append(s._CurrentAnimation.Action).Append(',').Append(s._CurrentAnimation.SpriteAction).Append(',').Append(s._TimeAnimationStart).Append(',').Append(s._IsPulled ? 1 : 0).Append(',');
            else sb.Append("-,-,-,-,");
            if (m != null)
                sb.Append(m._MovementMode).Append(',').Append(F(m._CurrentSpeed)).Append(',').Append(F(m._TargetAngle)).Append(',')
                  .Append(P(m.TargetPosition)).Append(',').Append(m.Path?.Count ?? -1).Append(',');
            else sb.Append("-,-,-,-,-,");
            sb.Append(ParallelZombies.IsFar(z) ? 1 : 0).Append(LastRun.TryGetValue(z.ID, out long ran) ? "/ran" + ran : "/ran-").Append(',');
            if (d != null)
            {
                sb.Append(d.CurrentNode?.Name?.Replace(',', ';') ?? "-").Append(',')
                  .Append(d.WaitStart.HasValue ? d.WaitStart.Value.ToString("R", CultureInfo.InvariantCulture) : "-").Append(',')
                  .Append(d.WaitDuration).Append(',')
                  .Append(P(d.TargetPosition)).Append(',')
                  .Append(d.TargetAngle.HasValue ? F(d.TargetAngle.Value) : "-").Append(',')
                  .Append(d.CellActivity.HasValue ? d.CellActivity.Value.X + ";" + d.CellActivity.Value.Y : "-");
            }
            else sb.Append("-,-,-,-,-,-");
            return sb.ToString();
        }

        // ---------------- writes from outside the simulation ----------------

        private static void Check(DXEntity e, string field)
        {
            if (!(e is Zombie) || !DXGame.IsIADeterministic) return;
            if (SimRandom.InSimulation) return; // logic tick, physics step, zombie phase, level load and the clock step
            string callers = string.Join(" < ", (new StackTrace(2, false).GetFrames() ?? new StackFrame[0])
                .Select(f => f.GetMethod()).Where(m => m != null).Take(7)
                .Select(m => (m.DeclaringType?.Name ?? "?") + "." + m.Name));
            string key = field + "|" + callers;
            lock (Logged)
            {
                if (Logged.Count >= 40 || !Logged.Add(key)) return;
            }
            Log.Info("HiddenStateProbe: off-simulation write of " + field + " (tick " + DeterministicClock.Ticks + ", thread "
                     + Thread.CurrentThread.ManagedThreadId + ", zombie #" + e.ID + "): " + callers);
        }

        [HarmonyPatch(typeof(CSprite), nameof(CSprite.SetAnimation))]
        private static class SetAnimationPatch
        {
            [HarmonyPrepare] private static bool Prepare() => Wanted;
            [HarmonyPrefix] private static void Prefix(CSprite __instance) => Check(__instance.Entity, "sprite animation");
        }

        [HarmonyPatch(typeof(CMovable), nameof(CMovable.MovementMode), MethodType.Setter)]
        private static class MovementModePatch
        {
            [HarmonyPrepare] private static bool Prepare() => Wanted;
            [HarmonyPrefix] private static void Prefix(CMovable __instance) => Check(__instance.Entity, "movement mode");
        }

        [HarmonyPatch(typeof(CMovable), nameof(CMovable.TargetAngle), MethodType.Setter)]
        private static class TargetAnglePatch
        {
            [HarmonyPrepare] private static bool Prepare() => Wanted;
            [HarmonyPrefix] private static void Prefix(CMovable __instance) => Check(__instance.Entity, "target angle");
        }

        [HarmonyPatch(typeof(CMovable), nameof(CMovable.TargetPosition), MethodType.Setter)]
        private static class TargetPositionPatch
        {
            [HarmonyPrepare] private static bool Prepare() => Wanted;
            [HarmonyPrefix] private static void Prefix(CMovable __instance) => Check(__instance.Entity, "target position");
        }

        [HarmonyPatch(typeof(DXEntity), nameof(DXEntity.Angle), MethodType.Setter)]
        private static class AnglePatch
        {
            [HarmonyPrepare] private static bool Prepare() => Wanted;
            [HarmonyPrefix] private static void Prefix(DXEntity __instance) => Check(__instance, "angle");
        }
    }
}
