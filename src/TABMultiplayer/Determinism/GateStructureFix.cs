using System;
using System.Diagnostics;
using DXVision;
using HarmonyLib;
using ZX.Entities;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// A new building drops in with a 200 ms animation (Build.Execute), and every animation step and its end call
    /// Gate.UpdateGateStructure through InvokeOnStartFrame. Besides the picture, that disposes and re-creates the gate's
    /// pillar and door physics bodies. Animation steps follow the drawn frames, so one player re-created them 15 times
    /// and another not at all: the bodies ended up at other places in DXPhysicWorld.Bodies, the native engine solved the
    /// contacts of nearby units in another order and they walked a little differently (2026-11-30, fuzz test, found by
    /// replaying the recording and logging every body).
    /// In deterministic mode the call now only updates the picture (also when it is queued as simulation work, the
    /// animation steps still follow the frames): the physics bodies stay
    /// as OnSceneAdded made them (on the logic tick, the same for everyone), and the rotation of a gate cannot change
    /// after it is built.
    /// Also logs (diagnostics, at most 20 per game) any other physics change queued from outside the simulation.
    /// </summary>
    internal static class GateStructureFix
    {
        [ThreadStatic] private static bool _pictureOnly;
        public static int Skipped;
        private static int _logged;

        private static bool Active => SimRandom.Enabled && DXGame.IsIADeterministic && !DXGame.IsInDesigner;

        public static void Reset() { Skipped = 0; _logged = 0; }

        [HarmonyPatch(typeof(Gate), nameof(Gate.UpdateGateStructure))]
        private static class UpdateGateStructurePatch
        {
            [HarmonyPrefix]
            private static void Prefix(out bool __state)
            {
                __state = Active; // also when the call is wrapped as simulation work: its timing still follows the frames
                if (__state) _pictureOnly = true;
            }

            [HarmonyFinalizer]
            private static void Finalizer(bool __state)
            {
                if (__state) _pictureOnly = false;
            }
        }

        // DXPhysicWorld.Invoke is a one-line method the JIT inlines, so the queue itself is patched.
        [HarmonyPatch(typeof(DXPostMethodManager), nameof(DXPostMethodManager.Invoke))]
        private static class PhysicsInvokePatch
        {
            [HarmonyPrefix]
            [HarmonyPriority(Priority.First)]
            private static bool Prefix()
            {
                if (_pictureOnly) { Skipped++; return false; }
                return true;
            }
        }
    }
}
