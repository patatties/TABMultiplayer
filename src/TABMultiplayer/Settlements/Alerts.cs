using DXVision;
using HarmonyLib;
using ZX.Commands;
using ZX.Entities;
using ZX.Systems;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// Alerts per settlement (2026-12-01): "Our units are being attacked!", "Buildings infected", "Unit trained",
    /// "Research complete" (message, sound, minimap marker) only for the local player's own settlement. These are
    /// presentation only: they already depend on each player's camera, and the game ignores their results.
    /// </summary>
    internal static class Alerts
    {
        private static int _logged;

        private static bool Foreign(DXEntity entity)
        {
            if (!Settlements.Active || entity == null) return false;
            int owner = Settlements.OwnerOf(entity);
            int own = Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            bool foreign = owner > 0 && own > 0 && owner != own;
            if (foreign && _logged++ < 3) Log.Info("Alerts: not shown here (settlement " + owner + "'s " + (entity.Template?.Name ?? entity.GetType().Name) + ", own settlement " + own + ")");
            return foreign;
        }

        [HarmonyPatch(typeof(SysEventManager), nameof(SysEventManager.NotifyEntityAttacked))]
        private static class AttackedPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(ZXEntity entity, ref bool __result) { if (!Foreign(entity)) return true; __result = false; return false; }
        }

        [HarmonyPatch(typeof(SysEventManager), nameof(SysEventManager.NotifyBuildingInfected))]
        private static class InfectedPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(ZXEntity entity, ref bool __result) { if (!Foreign(entity)) return true; __result = false; return false; }
        }

        [HarmonyPatch(typeof(SysEventManager), nameof(SysEventManager.NotifyEntityBuilt))]
        private static class BuiltPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(ZXEntity entity, ref bool __result) { if (!Foreign(entity)) return true; __result = false; return false; }
        }

        [HarmonyPatch(typeof(SysEventManager), nameof(SysEventManager.NotifyResearchComplete))]
        private static class ResearchPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(ZXEntity actor, ZXCommand command, ref bool __result) { if (!Foreign(actor)) return true; __result = false; return false; }
        }
    }
}
