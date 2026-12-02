using System;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Commands;
using ZX.Entities;
using ZX.GUI;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// The Great Telescope (Command Center upgrade) reveals the whole map, so every zombie on it gets drawn: on very big maps
    /// that costs a lot of frames per second. It stays allowed, but on big maps a yes/no warning comes first (user,
    /// 2026-12-02: "own risk"). UI only: the click goes on unchanged after "Yes".
    /// </summary>
    internal static class TelescopeWarning
    {
        private const int BigMapCells = 256;
        private static bool _confirmed;

        /// <summary>The warning itself (also the ui-check command "telescope").</summary>
        internal static void Ask(Action onYes) =>
            ZXMessageBox.AskYesNo("The Great Telescope",
                "The Great Telescope reveals the whole map, so every zombie on it is drawn. On very big maps this can cost a lot "
                + "of frames per second, on every player's PC. At your own risk. Build it anyway?",
                onYes, null);

        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel._CommandsManager_OnOptionActivated))]
        private static class ClickPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(ZXSystem_GameLevel __instance, ZXControlCommand cc)
            {
                try
                {
                    if (_confirmed || !(cc?.Tag is Build build) || build.EntityType != typeof(TheGreatTelescope)) return true;
                    if (DXWorldGrid.NCells < BigMapCells) return true;
                    Ask(() =>
                    {
                        _confirmed = true;
                        try { __instance._CommandsManager_OnOptionActivated(cc); }
                        finally { _confirmed = false; }
                    });
                    return false;
                }
                catch (Exception ex)
                {
                    Log.Error("TelescopeWarning failed", ex);
                    return true;
                }
            }
        }
    }
}
