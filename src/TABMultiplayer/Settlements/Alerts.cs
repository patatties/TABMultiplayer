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

        /// <summary>The entity belongs to another player's settlement (its alerts are not shown here).</summary>
        internal static bool Foreign(DXEntity entity)
        {
            if (!Settlements.Active || entity == null) return false;
            int owner = Settlements.OwnerOf(entity);
            // A player entity without an owner yet (still pending, e.g. just trained or built) works for the settlement
            // whose update made it (Settlements.Context: the training building's own update).
            if (owner == 0 && entity is ZX.Entities.ZXEntity z && z._Team == ZX.ZXTeamType.Player) owner = Settlements.Context;
            int own = Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            bool foreign = owner > 0 && own > 0 && owner != own;
            if (foreign && _logged++ < 3) Log.Info("Alerts: not shown here (settlement " + owner + "'s " + (entity.Template?.Name ?? entity.GetType().Name) + ", own settlement " + own + ")");
            return foreign;
        }

        // Another player's order runs on every PC through the game's own input handlers, which give the ordering player
        // feedback: the unit's voice ("Yes sir"), the green target marker and the "invalid" sound. Only that player hears
        // and sees it (presentation; also in co-op and with one shared colony).
        [HarmonyPatch(typeof(ZX.Systems.SysSoundSystem), nameof(ZX.Systems.SysSoundSystem.PlayUnitVoiceSoft))]
        private static class RemoteVoicePatch
        {
            [HarmonyPrefix]
            private static bool Prefix(ref int __result) { if (!Determinism.InputCapture.ApplyingRemote) return true; __result = 0; return false; }
        }

        [HarmonyPatch(typeof(ZX.Systems.SysSoundSystem), nameof(ZX.Systems.SysSoundSystem.PlayInvalidSound))]
        private static class RemoteInvalidPatch
        {
            [HarmonyPrefix]
            private static bool Prefix() => !Determinism.InputCapture.ApplyingRemote;
        }

        // The rest of the ordering player's feedback (user, 2026-12-03: "when the other gives orders I hear them as if I gave
        // them"): unit voices on a move/attack/hire, the build placement and demolish sounds, the building's click on Train
        // or Research. They all end in the engine's flat (not 3D) sound; the game's own Sys sound methods are inlined, so
        // the engine's private PlaySound(DXSound) is the one place to catch them. World sounds at a map position (3D: shots,
        // the command's execute sound) still play for everyone.
        [HarmonyPatch(typeof(DXSoundSystem), "PlaySound", new[] { typeof(DXSound) })]
        private static class RemoteFlatSoundPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(DXSound soundInfo, ref int __result)
            {
                if (!(Determinism.InputCapture.ApplyingRemote || _foreignFeedback) || soundInfo == null || soundInfo.Is3D) return true;
                __result = 0;
                return false;
            }
        }

        [HarmonyPatch(typeof(ZX.ZXSystem_GameLevel), nameof(ZX.ZXSystem_GameLevel.ShowTravelTargetAnimation))]
        private static class RemoteMarkerPatch
        {
            [HarmonyPrefix]
            private static bool Prefix() => !Determinism.InputCapture.ApplyingRemote;
        }

        // Feedback the game gives inline, not through a SysEventManager.Notify method (user, 2026-12-06: both players got the
        // veterancy announcement, and the ally's trained units). While one of these runs for another settlement's entity,
        // ShowEventMessage and the flat (not 3D) sounds are skipped here; everything else in them (experience, IsVeteran,
        // the new unit, the sound selection) still runs identically on every PC. With one shared colony
        // (Settlements.Active false) there is no owner, and nothing is filtered.
        // - Human.AddExperience: "Unit is now veteran" + the Interface sound VeteranLevelUp (only when it turns veteran).
        // - Train.OnFinish: the new unit's SoundsOnCreation voice, then NotifyEntityBuilt's "Unit trained" (the new unit may
        //   still be pending without an owner there; the training building's owner is known).
        [System.ThreadStatic] private static bool _foreignFeedback;
        [System.ThreadStatic] private static string _foreignWhat;
        private static int _feedbackLogged;

        private static void Enter(bool foreign, string what, out bool previous)
        {
            previous = _foreignFeedback;
            if (foreign) { _foreignFeedback = true; _foreignWhat = what; }
        }

        [HarmonyPatch(typeof(Human), nameof(Human.AddExperience))]
        private static class VeteranPatch
        {
            [HarmonyPrefix]
            private static void Prefix(Human __instance, out bool __state) =>
                Enter(Settlements.Active && !__instance.IsVeteran && Foreign(__instance), "veteran", out __state);

            [HarmonyFinalizer]
            private static void Finalizer(bool __state) => _foreignFeedback = __state;
        }

        [HarmonyPatch(typeof(ZX.Commands.Train), "OnFinish")]
        private static class TrainedPatch
        {
            [HarmonyPrefix]
            private static void Prefix(ZXEntity actor, out bool __state) =>
                Enter(Settlements.Active && Foreign(actor), "trained", out __state);

            [HarmonyFinalizer]
            private static void Finalizer(bool __state) => _foreignFeedback = __state;
        }

        // The big overload every ShowEventMessage(cell, ...) ends in (the small one may be inlined into its caller).
        [HarmonyPatch(typeof(ZX.ZXSystem_GameLevel), nameof(ZX.ZXSystem_GameLevel.ShowEventMessage),
            new[] { typeof(string), typeof(System.Drawing.Color), typeof(DXProjectImage), typeof(System.Action) })]
        private static class FeedbackMessagePatch
        {
            [HarmonyPrefix]
            private static bool Prefix(string message)
            {
                if (!_foreignFeedback) return true;
                if (_feedbackLogged++ < 8) Log.Info("Alerts: not shown here (" + _foreignWhat + " message \"" + message + "\" of another settlement's unit)");
                return false;
            }
        }

        // A unit's own voice from its own update (user, 2026-12-06: "Sterf geluiden van mijn soldiers ... komen OOK door bij
        // mijn coop partner"): CLife plays SoundsOnDie as a flat UnitVoices EntityVoice, heard on every PC wherever the camera
        // is. Only the owner hears it now. World sounds at the unit (SoundsOnDestroy, shots: 3D) still play for everyone.
        // The voice's pick uses DXRandom.Global inside SysSoundSystem, which SimRandom keeps off the simulation's generators.
        [HarmonyPatch(typeof(SysSoundSystem), nameof(SysSoundSystem.PlayUniqueSound),
            new[] { typeof(ZX.ZXSoundCategory), typeof(ZX.ZXUniqueSoundType), typeof(System.Collections.Generic.List<string>) })]
        private static class OwnVoicePatch
        {
            [HarmonyPrefix]
            private static bool Prefix(ZX.ZXUniqueSoundType type, ref int __result)
            {
                if (type != ZX.ZXUniqueSoundType.EntityVoice || !Settlements.Active) return true;
                DXEntity e = Settlements.Updating;
                if (e == null || !Foreign(e)) return true;
                if (_feedbackLogged++ < 8) Log.Info("Alerts: not heard here (voice of settlement " + Settlements.OwnerOf(e) + "'s " + (e.Template?.Name ?? e.GetType().Name) + ")");
                __result = 0;
                return false;
            }
        }

        // Messages about an entity (the Inn's new mercenaries, the train arriving at a Command Center): only for its owner.
        [HarmonyPatch(typeof(ZX.ZXSystem_GameLevel), nameof(ZX.ZXSystem_GameLevel.ShowEventMessageEntity))]
        private static class EntityMessagePatch
        {
            [HarmonyPrefix]
            private static bool Prefix(DXEntity entity) => !Foreign(entity);
        }

        // The big "Wonder Completed" window (user, 2026-12-06: "Als ik een wonder bouw dan krijg ik die met een grote melding
        // in beeld", the ally got it too): Wonder.OnEnabledChanged sets WonderWindowShown and queues ShowWonderWindow for
        // the next frame start on every PC (not through NotifyEntityBuilt, so BuiltPatch never saw it). The window, its
        // WonderCompleted sound and its pause-like modal are now only for the wonder's owner. The flag and the entity's
        // SetParams (the first thing the window does) still run on every PC, so nothing of the simulation differs.
        // The Great Telescope's window comes from NotifyEntityBuilt (a Command Center), which BuiltPatch already filters.
        /// <summary>Wonder windows of another settlement not shown here (test: UiTest's ArmyTest).</summary>
        internal static int WonderWindowsSkipped;

        [HarmonyPatch(typeof(ZX.ZXSystem_GameLevel), nameof(ZX.ZXSystem_GameLevel.ShowWonderWindow))]
        private static class WonderWindowPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(ZXEntity entity)
            {
                if (entity == null || !Foreign(entity)) return true;
                WonderWindowsSkipped++;
                Log.Info("Alerts: wonder window not shown here (settlement " + Settlements.OwnerOf(entity) + "'s " + (entity.Template?.Name ?? entity.GetType().Name) + ")");
                entity.SetParams();
                return false;
            }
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
