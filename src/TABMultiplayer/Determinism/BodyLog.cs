using System;
using System.Diagnostics;
using System.Text;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Diagnostic (only with ProbeFromTick set): logs every physics body that is created or disposed from that tick on,
    /// with the entity, tick, its index in DXPhysicWorld.Bodies and the caller. The order of that list is the order the
    /// native engine solves contacts in, so two players must create and remove bodies in the same order.
    /// </summary>
    internal static class BodyLog
    {
        private static bool On => SimRandom.ProbeFrom > 0 && DeterministicClock.Ticks >= SimRandom.ProbeFrom && DXGame.IsIADeterministic;

        private static string Caller()
        {
            var sb = new StringBuilder();
            int n = 0;
            foreach (StackFrame f in new StackTrace(2, false).GetFrames() ?? new StackFrame[0])
            {
                var m = f.GetMethod();
                if (m?.DeclaringType == null || m.DeclaringType.Namespace == "HarmonyLib" || m.DeclaringType == typeof(BodyLog)) continue;
                if (n > 0) sb.Append(" <- ");
                sb.Append(m.DeclaringType.Name).Append('.').Append(m.Name);
                if (++n == 6) break;
            }
            return sb.ToString();
        }

        private static void Write(string what, DXPhysicBody body)
        {
            DXEntity e = body?.GameEntity;
            Log.Info("BodyLog " + what + " tick " + DeterministicClock.Ticks + " index " + DXPhysicWorld.Bodies.IndexOf(body) + "/" + DXPhysicWorld.Bodies.Count
                     + " " + (e?.Template?.Name ?? "-") + "#" + (e?.ID ?? 0) + " headless=" + DeterministicClock.HeadlessFrame + ": " + Caller());
        }

        [HarmonyPatch(typeof(DXPhysicBody), nameof(DXPhysicBody.CreateRectangle))]
        private static class RectanglePatch
        {
            [HarmonyPostfix]
            private static void Postfix(DXPhysicBody __result) { if (On) Write("created", __result); }
        }

        [HarmonyPatch(typeof(DXPhysicBody), nameof(DXPhysicBody.CreateCircle))]
        private static class CirclePatch
        {
            [HarmonyPostfix]
            private static void Postfix(DXPhysicBody __result) { if (On) Write("created", __result); }
        }

        [HarmonyPatch(typeof(DXPhysicBody), nameof(DXPhysicBody.Create))]
        private static class CreatePatch
        {
            [HarmonyPostfix]
            private static void Postfix(DXPhysicBody __result) { if (On) Write("created", __result); }
        }


        [HarmonyPatch(typeof(ZX.Entities.Gate), nameof(ZX.Entities.Gate.UpdateGateStructure))]
        private static class GateStructurePatch
        {
            [HarmonyPrefix]
            private static void Prefix(ZX.Entities.Gate __instance)
            {
                if (!On) return;
                var sb = new StringBuilder();
                foreach (StackFrame f in new StackTrace(1, false).GetFrames() ?? new StackFrame[0])
                {
                    var m = f.GetMethod();
                    if (m?.DeclaringType == null || m.DeclaringType.Namespace == "HarmonyLib") continue;
                    sb.Append(" <- ").Append(m.DeclaringType.Name).Append('.').Append(m.Name);
                }
                Log.Info("BodyLog UpdateGateStructure tick " + DeterministicClock.Ticks + " #" + __instance.ID + " rotated=" + __instance.IsRotated + sb);
            }
        }
        [HarmonyPatch(typeof(DXPhysicBody), nameof(DXPhysicBody.Dispose))]
        private static class DisposePatch
        {
            [HarmonyPrefix]
            private static void Prefix(DXPhysicBody __instance) { if (On) Write("disposed", __instance); }
        }
    }
}
