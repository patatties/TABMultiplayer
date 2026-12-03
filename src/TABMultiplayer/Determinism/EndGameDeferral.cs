using System;
using System.Threading;
using DXVision;
using HarmonyLib;
using ZX;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// The game froze at a survival win (user, 2026-12-03: "we won, no victory screen, we had to Alt-F4"). The final swarm's
    /// end schedules EndGame(won) 10 s later (ZXLevelState, DXHelper_Task.ExecuteWithDelay); SimScheduler keeps such delays
    /// on game time, so the call ran on the logic tick. EndGameSurvival then sets DXGame.Paused = true, whose setter waits for
    /// the logic task: the logic task waited for itself, for ever (both PCs at the same tick; game zip 21:52). Here an end of
    /// the game called from the logic tick moves to the next frame start (InvokeOnStartFrame: the same route losses and
    /// the versus win take, the same tick on every PC), on the main thread, where the pause can wait for the finished tick.
    /// As a safety net, a pause asked for on the logic tick only stops the game speed instead of waiting for itself.
    /// </summary>
    internal static class EndGameDeferral
    {
        private static readonly AccessTools.FieldRef<bool> UpdatingGameLogic =
            AccessTools.StaticFieldRefAccess<bool>(AccessTools.Field(typeof(DXGame), "UpdatingGameLogic"));

        /// <summary>True on the logic task while it runs a tick (holding SyncLogic).</summary>
        public static bool OnLogicTick => UpdatingGameLogic() && Monitor.IsEntered(DXGame.SyncLogic);

        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.EndGame))]
        private static class EndGamePatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static bool Prefix(bool won)
            {
                if (!OnLogicTick) return true;
                Log.Info("EndGameDeferral: EndGame(won: " + won + ") from the logic tick at " + DeterministicClock.Ticks + ", moved to the next frame start");
                DXGame.Current.InvokeOnStartFrame(() => ZXSystem_GameLevel.get_Current()?.EndGame(won));
                return false;
            }
        }

        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.EndGameSurvival))]
        private static class EndGameSurvivalPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static bool Prefix(bool won, bool doAnimation)
            {
                if (!OnLogicTick) return true;
                Log.Info("EndGameDeferral: EndGameSurvival(won: " + won + ") from the logic tick at " + DeterministicClock.Ticks + ", moved to the next frame start");
                DXGame.Current.InvokeOnStartFrame(() => ZXSystem_GameLevel.get_Current()?.EndGameSurvival(won, doAnimation));
                return false;
            }
        }

        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.EndGameCampaign))]
        private static class EndGameCampaignPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static bool Prefix(bool won, bool doAnimation)
            {
                if (!OnLogicTick) return true;
                Log.Info("EndGameDeferral: EndGameCampaign(won: " + won + ") from the logic tick at " + DeterministicClock.Ticks + ", moved to the next frame start");
                DXGame.Current.InvokeOnStartFrame(() => ZXSystem_GameLevel.get_Current()?.EndGameCampaign(won, doAnimation));
                return false;
            }
        }

        /// <summary>Safety net: Paused = true on the logic tick would wait for this very tick. Only stop the game speed.</summary>
        [HarmonyPatch(typeof(DXGame), nameof(DXGame.Paused), MethodType.Setter)]
        private static class PauseOnLogicTickPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static bool Prefix(DXGame __instance, bool value)
            {
                if (!value || !OnLogicTick) return true;
                Log.Error("EndGameDeferral: a pause was asked for on the logic tick (it would wait for itself): only the game speed stops. " + Environment.StackTrace);
                __instance.GameSpeed = 0.0;
                return false;
            }
        }
    }
}
