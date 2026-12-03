using System;
using System.Collections.Generic;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Static state of the game that survives a level load and steers the simulation of the next one (CLAUDE.md: reset
    /// such state at every game start). Called before every level load.
    ///
    /// CEnergyTransferer.RecomputeWorldEnergy skips its work when the "signature" of all energy buildings equals the one of
    /// its previous run, kept in a static list. After a reload of the same game (same buildings) the signature matched, so
    /// the energy network of the freshly loaded level was not computed (towers stayed off for a while), while a fresh game
    /// process computed it: a PC that loaded for the first time, or whose last signature differed (after a desync), went
    /// another way than the others (found 2026-12-03: every replay of a reloaded part of the user's evening failed at
    /// tick 30 with towers that turned in one run and not in the other; desyncs came back right after a reload).
    /// </summary>
    internal static class LoadLeftovers
    {
        private static readonly AccessTools.FieldRef<List<long>> EnergySignature =
            AccessTools.StaticFieldRefAccess<List<long>>(AccessTools.Field(typeof(ZX.Components.CEnergyTransferer), "_SignaturePrevious"));

        public static void Reset()
        {
            try
            {
                EnergySignature()?.Clear(); // the first energy computation after the load is a full one, on every PC
            }
            catch (Exception ex) { Log.Error("LoadLeftovers: reset failed", ex); }
        }
    }
}
