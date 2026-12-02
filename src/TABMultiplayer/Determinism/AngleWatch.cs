using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using DXVision;
using HarmonyLib;
using ZX.Components;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Diagnostics, light enough not to change frame timing: for the entities in "WatchEntities = id,id" every
    /// change of DXEntity.Angle and CMovable.TargetAngle is written to angle-watch[.iN].csv with the tick, the
    /// thread (sim = logic tick, other = UI/render), old and new value and the calling methods.
    /// Compare the host's and the client's file: the first line that differs names the code that diverges.
    /// </summary>
    internal static class AngleWatch
    {
        private static HashSet<ulong> _ids = new HashSet<ulong>();

        /// <summary>Set at start (ModEntry) from the ini: the setter patches exist only when WatchEntities names entities (speed,
        /// 2026-12-02: angles are set very often; no patch at all is cheaper than a patch that returns at once).</summary>
        public static bool PatchWanted;
        private static StreamWriter _out;
        private static readonly object Gate = new object();

        public static void Reset(string ids)
        {
            lock (Gate)
            {
                _out?.Dispose();
                _out = null;
                var set = new HashSet<ulong>();
                foreach (string s in (ids ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    if (ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong id)) set.Add(id);
                _ids = set;
                if (set.Count == 0) return;
                string path = Path.Combine(ModEntry.Mod.ModPath, "angle-watch" + Instance.FileSuffix + ".csv");
                _out = new StreamWriter(path, false, new UTF8Encoding(false)) { AutoFlush = true };
                _out.WriteLine("tick,thread,entity,field,old,new,callers,context");
                Log.Info("AngleWatch: watching " + string.Join(",", set) + " -> " + path);
            }
        }

        private static string P(System.Drawing.PointF p) => p.X.ToString("R", CultureInfo.InvariantCulture) + " " + p.Y.ToString("R", CultureInfo.InvariantCulture);

        /// <summary>Own position, the behaviour's target entity (ID, template, position) and target position.</summary>
        private static string TargetContext(DXEntity e)
        {
            try
            {
                var data = (e as ZX.Entities.ZXEntity)?.get_CBehaviour()?.Behaviour?.Data as ZX.Behaviours.BData;
                var t = data?.TargetEntityRef.Entity;
                return "pos=" + P(e.Position)
                       + " target=" + (t == null ? "none" : t.ID + " " + t.Template?.Name + " @" + P(t.Position))
                       + " targetPos=" + (data?.TargetPosition.HasValue == true ? P(data.TargetPosition.Value) : "none");
            }
            catch (Exception ex) { return "context failed: " + ex.GetType().Name; }
        }

        private static void Write(ulong id, string field, float oldValue, float newValue, string context = "")
        {
            string callers = string.Join(" < ", new StackTrace(2, false).GetFrames()?
                .Select(f => f.GetMethod())
                .Where(m => m != null)
                .Take(5)
                .Select(m => (m.DeclaringType?.Name ?? "?") + "." + m.Name) ?? new string[0]);
            string thread = SimRandom.InSimulation ? "sim" : "T" + Thread.CurrentThread.ManagedThreadId;
            string line = string.Join(",", DeterministicClock.Ticks.ToString(CultureInfo.InvariantCulture), thread,
                id.ToString(CultureInfo.InvariantCulture), field,
                oldValue.ToString("R", CultureInfo.InvariantCulture), newValue.ToString("R", CultureInfo.InvariantCulture),
                "\"" + callers + "\"", "\"" + context + "\"");
            lock (Gate) _out?.WriteLine(line);
        }

        public static void Flush()
        {
            lock (Gate) _out?.Flush();
        }

        [HarmonyPatch(typeof(DXEntity), nameof(DXEntity.Angle), MethodType.Setter)]
        private static class AnglePatch
        {
            [HarmonyPrepare] private static bool Prepare() => PatchWanted;

            [HarmonyPrefix]
            private static void Prefix(DXEntity __instance, float value)
            {
                if (_ids.Count == 0 || !_ids.Contains(__instance.ID)) return;
                float old = __instance.Angle;
                if (old != value) Write(__instance.ID, "Angle", old, value);
            }
        }

        [HarmonyPatch(typeof(CMovable), nameof(CMovable.TargetAngle), MethodType.Setter)]
        private static class TargetAnglePatch
        {
            [HarmonyPrepare] private static bool Prepare() => PatchWanted;

            [HarmonyPrefix]
            private static void Prefix(CMovable __instance, float value)
            {
                if (_ids.Count == 0) return;
                DXEntity e = __instance.Entity;
                if (e == null || !_ids.Contains(e.ID)) return;
                float old = __instance.TargetAngle;
                if (old != value) Write(e.ID, "TargetAngle", old, value, TargetContext(e));
            }
        }
    }
}
