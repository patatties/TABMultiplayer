using System;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Diagnostic guard: an exception in DXGame.SetCamera (the per-frame update) kills the game
    /// ("did not shut down normally"). Seen once in round 6 as a NullReferenceException.
    /// Log it with context and skip that frame instead. SetCamera releases SyncLogic in its own finally.
    /// </summary>
    [HarmonyPatch(typeof(DXGame), "SetCamera")]
    internal static class FrameGuard
    {
        private static int _count;

        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception)
        {
            if (__exception == null) return null;
            _count++;
            if (_count <= 5)
            {
                Log.Error("SetCamera threw (#" + _count + ", frame skipped). Scene=" + (DXScene.Current != null)
                          + ", root=" + DXScene.Current?.RootObject?.GetType().Name
                          + ", deterministic=" + DXGame.IsIADeterministic
                          + ", clockTicks=" + DeterministicClock.Ticks, __exception);
            }
            return null; // swallow: skip this frame
        }
    }
}
