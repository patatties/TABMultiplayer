using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Diagnostic: hash of every body's native position and velocity right before and right after
    /// DXPhysicWorld.Step (the native Space_Step). Comparing two runs tells whether a divergence comes in
    /// through the inputs (pre-step hash differs) or from the native engine itself (pre equal, post differs).
    /// Only during the traced ticks of a recording.
    /// </summary>
    [HarmonyPatch(typeof(DXPhysicWorld), nameof(DXPhysicWorld.Step))]
    internal static class PhysicsProbe
    {
        private static readonly StringBuilder Lines = new StringBuilder(1 << 14);
        private const int MaxTicks = 300;

        public static void Reset()
        {
            Lines.Clear();
            Lines.AppendLine("tick,bodies,preHash,postHash");
            FirstBodies.Clear();
            Detail.Clear();
        }

        public static string Take() => Lines.ToString();

        private static bool Active
        {
            get
            {
                if (!SequentialPhysics.InPhysicsStep) return false;
                StateRecorder r = DeterminismTest.CurrentRecorder;
                return r != null && !r.Finished && r.Tick < MaxTicks;
            }
        }

        private static readonly StringBuilder FirstBodies = new StringBuilder();

        public static string TakeFirstBodies() => FirstBodies.ToString();

        // Full per-body state before each step of the first ticks (to find which body/property differs first).
        private const int DetailTicks = 10;
        private static readonly StringBuilder Detail = new StringBuilder(1 << 20);

        public static string TakeDetail() => Detail.ToString();

        private static void WriteDetail()
        {
            int tick = DeterminismTest.CurrentRecorder.Tick;
            if (tick > DetailTicks) return;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (DXPhysicBody b in DXPhysicWorld.Bodies)
            {
                if (b == null || b.Handle == IntPtr.Zero) continue;
                PointF p = b.PhysicPosition, v = b.PhysicVelocity, f = b.PhysicForce;
                Detail.Append(tick).Append(',').Append(b.GameEntity?.Template?.Name ?? "(none)").Append('#').Append(b.GameEntity?.ID ?? 0)
                      .Append(",p=").Append(p.X.ToString("R", inv)).Append(';').Append(p.Y.ToString("R", inv))
                      .Append(",v=").Append(v.X.ToString("R", inv)).Append(';').Append(v.Y.ToString("R", inv))
                      .Append(",f=").Append(f.X.ToString("R", inv)).Append(';').Append(f.Y.ToString("R", inv))
                      .Append(",a=").Append(b.PhysicAngle.ToString("R", inv))
                      .Append(",m=").Append(b.PhysicMass.ToString("R", inv))
                      .Append(",t=").Append(b.BodyType)
                      .Append(",cat=").Append(b.CategoryMask).Append(",col=").Append(b.CollisionMask).AppendLine();
            }
        }

        [HarmonyPrefix]
        private static void Prefix(out ulong __state)
        {
            __state = Active ? Hash() : 0;
            if (__state != 0) WriteDetail();
            if (__state != 0 && FirstBodies.Length == 0)
            {
                // Which bodies exist at the first step (to find bodies that differ between runs).
                FirstBodies.AppendLine("template,id,type,x,y");
                foreach (DXPhysicBody b in DXPhysicWorld.Bodies)
                {
                    if (b == null || b.Handle == IntPtr.Zero) continue;
                    DXEntity e = b.GameEntity;
                    PointF p = b.PhysicPosition;
                    FirstBodies.Append(e?.Template?.Name ?? e?.GetType().Name ?? "(no entity)").Append(',')
                               .Append(e?.ID ?? 0).Append(',').Append(e?.GetType().Name).Append(',')
                               .Append(p.X.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
                               .Append(p.Y.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).AppendLine();
                }
            }
        }

        [HarmonyPostfix]
        private static void Postfix(ulong __state)
        {
            if (__state == 0) return;
            Lines.Append(DeterminismTest.CurrentRecorder.Tick).Append(',')
                 .Append(DXPhysicWorld.Bodies?.Count ?? 0).Append(',')
                 .Append(__state.ToString("x16")).Append(',')
                 .Append(Hash().ToString("x16")).AppendLine();
        }

        private static ulong Hash()
        {
            ulong h = 14695981039346656037UL;
            var bodies = DXPhysicWorld.Bodies;
            if (bodies == null) return h;
            for (int i = 0; i < bodies.Count; i++)
            {
                DXPhysicBody b = bodies[i];
                if (b == null || b.Handle == IntPtr.Zero) continue;
                PointF p = b.PhysicPosition;
                PointF v = b.PhysicVelocity;
                h = Mix(h, (ulong)(b.GameEntity?.ID ?? 0));
                h = Mix(h, Bits(p.X)); h = Mix(h, Bits(p.Y));
                h = Mix(h, Bits(v.X)); h = Mix(h, Bits(v.Y));
            }
            return h;
        }

        private static ulong Mix(ulong h, ulong v) => (h ^ v) * 1099511628211UL;

        [StructLayout(LayoutKind.Explicit)]
        private struct F { [FieldOffset(0)] public float f; [FieldOffset(0)] public uint u; }

        private static ulong Bits(float f) => new F { f = f }.u;
    }
}
