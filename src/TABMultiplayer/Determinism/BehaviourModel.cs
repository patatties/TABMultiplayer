using System;
using System.Runtime.CompilerServices;
using DXVision;
using HarmonyLib;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// The behaviour trees of units and towers are static nodes (ZXBehaviour's static fields), built the first time the
    /// class is touched. Every node's ID comes from the number of nodes that exist at its creation, and a save keeps each
    /// unit's behaviour state (current node, waits) by node ID together with a "model checksum": the sum of all node IDs,
    /// computed lazily the first time a save is written or read. When it was first computed in the middle of loading the
    /// first save (only part of the trees built yet), it stayed wrong for the whole process, and a save whose checksum did
    /// not match got every unit's behaviour state thrown away on load: towers and units started their trees anew (an idle
    /// look-around with a random angle) on one PC and went on with their saved state on another. Found 2026-12-04: a part
    /// of a game after a reload never replayed in a fresh process (towers turned at tick 2 in one run only); the same
    /// happens to a player who joins with a freshly started game while the others reload in their running one.
    /// At mod start every tree is built in one fixed order, and the checksum is computed from that complete set, the same
    /// in every process.
    /// </summary>
    internal static class BehaviourModel
    {
        public static void Prepare()
        {
            try
            {
                int before = DXNode.DicNodeByID.Count;
                RuntimeHelpers.RunClassConstructor(typeof(ZX.Behaviours.ZXBehaviour).TypeHandle);
                AccessTools.Field(typeof(DXBehaviourData), "_BehaviourModelCheckSum").SetValue(null, 0u);
                uint sum = (uint)AccessTools.Property(typeof(DXBehaviourData), "BehaviourModelCheckSum").GetValue(null, null);
                Log.Info("BehaviourModel: " + before + " node(s) before, " + DXNode.DicNodeByID.Count + " after building the trees; model checksum " + sum);
            }
            catch (Exception ex) { Log.Error("BehaviourModel: preparing the behaviour trees failed", ex); }
        }
    }
}
