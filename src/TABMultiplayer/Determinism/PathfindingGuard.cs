using System;
using HarmonyLib;
using ZX.Components;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Stops an endless recursion in the game's own multiplayer branch of CMovable.FindPath (found 2026-11-29 with
    /// StackGuard after a friend's game crashed with a StackOverflowException):
    ///   if (ZXGame.IsMultiplayer) { _NewPathFound = DXWorldGrid.FindPath(...); FindPath(destiny, onlyNear); return; }
    /// The recursive call is meant to consume the path that was just computed synchronously. When no path exists (the
    /// target is unreachable and the unit is stuck), it takes the same branch again, forever. Our deterministic mode
    /// switches the game into multiplayer mode, so this dormant branch runs; single player uses the asynchronous path.
    /// One nested call is allowed (it consumes the found path); deeper calls are skipped, so the unit simply tries again
    /// on a later tick. This depends only on the simulation state, so every player skips the same calls.
    /// </summary>
    [HarmonyPatch(typeof(CMovable), nameof(CMovable.FindPath))]
    internal static class PathfindingGuard
    {
        [ThreadStatic] private static int _depth;
        public static int Skipped;

        [HarmonyPrefix]
        private static bool Prefix(out bool __state)
        {
            if (_depth >= 2)
            {
                __state = false;
                Skipped++;
                return false; // no path this tick; the next tick tries again
            }
            _depth++;
            __state = true;
            return true;
        }

        [HarmonyFinalizer]
        private static void Finalizer(bool __state)
        {
            if (__state) _depth--;
        }
    }
}
