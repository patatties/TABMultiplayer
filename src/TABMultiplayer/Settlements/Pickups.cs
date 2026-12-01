using HarmonyLib;
using ZX.Entities;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// Picked-up items (gold, wood, energy, food... lying on the map) go to the settlement of the unit that takes them
    /// (user, 2026-12-01: picked-up gold never arrived). PickableItem.TakeBy runs in the item's own update, which has no
    /// owner, so its AddGold etc. went to whatever settlement the economy had loaded then. Simulation: the same on every PC.
    /// </summary>
    internal static class Pickups
    {
        [HarmonyPatch(typeof(PickableItem), nameof(PickableItem.TakeBy))]
        private static class TakePatch
        {
            [HarmonyPrefix]
            private static void Prefix(Human unit, out int __state)
            {
                __state = -1;
                if (!Settlements.Active || unit == null) return;
                int owner = Settlements.OwnerOf(unit);
                if (owner > 0) __state = Settlements.Swap(owner);
            }

            [HarmonyFinalizer]
            private static void Finalizer(int __state)
            {
                if (__state >= 0) Settlements.Swap(__state);
            }
        }
    }
}
