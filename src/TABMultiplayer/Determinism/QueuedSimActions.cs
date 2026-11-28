using System;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Simulation code often defers work with DXGame.InvokeOnStartFrame / InvokeOnFinishFrame (and the physics
    /// post-method queue). Those queues run on the UI thread between ticks, i.e. at a deterministic point, but
    /// outside the simulation scope, so the deferred work used the unseeded generators: e.g. colonists (workers)
    /// spawned by a building got random IDs, and with them a different update position.
    /// An action queued while simulation code runs is wrapped so it runs in the simulation scope later.
    /// Actions queued by presentation code (render, animations) are left alone.
    /// </summary>
    [HarmonyPatch(typeof(DXPostMethodManager), nameof(DXPostMethodManager.Invoke))]
    internal static class QueuedSimActions
    {
        public static long Wrapped;

        [HarmonyPrefix]
        private static void Prefix(ref Action method)
        {
            if (method == null || !SimRandom.InSimulation) return;
            Action inner = method;
            method = () =>
            {
                SimRandom.EnterLevelLoad(); // simulation scope
                try
                {
                    inner();
                }
                finally
                {
                    SimRandom.ExitLevelLoad();
                }
            };
            Wrapped++;
        }
    }
}
