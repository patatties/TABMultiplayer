using System;
using System.IO;
using System.Linq;
using DXVision;
using HarmonyLib;
using ZX;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// On every level/savegame load: re-read the config, set the player mode
    /// (singleplayer or the game's built-in deterministic multiplayer mode),
    /// and start a new StateRecorder run.
    /// </summary>
    [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.LoadLevel))]
    internal static class DeterminismTest
    {
        private static StateRecorder _recorder;
        private static DXGame _subscribedTo;
        private static Config _config;

        // Prefix: the player mode must be set before LoadLevel runs, because LoadLevel seeds
        // the AI behaviour RNG only when the game is in multiplayer mode.
        [HarmonyPrefix]
        private static void Prefix(DXLevel level)
        {
            try
            {
                _recorder?.Finish("aborted: new level loaded");
                _recorder = null;

                _config = Config.Load(ModEntry.Mod.ModPath);
                ZXGame.set_PlayerMode(_config.DeterministicMode
                    ? ZXGame.ZXPlayerModeType.Multiplayer
                    : ZXGame.ZXPlayerModeType.Singleplayer);
                Log.Info("LoadLevel '" + level?.Name + "' (savegame: " + ZXGame.get_Current()?.LoadingSaveGame + "). "
                         + _config + " -> IsIADeterministic=" + DXGame.IsIADeterministic);
            }
            catch (Exception ex)
            {
                Log.Error("LoadLevel prefix failed", ex);
            }
        }

        [HarmonyPostfix]
        private static void Postfix(DXLevel level)
        {
            try
            {
                if (_config == null || _config.RecordTicks <= 0) return;

                DXGame game = DXGame.Current;
                if (game != _subscribedTo)
                {
                    if (_subscribedTo != null) _subscribedTo.EventOnUpdate -= OnLogicTick;
                    game.EventOnUpdate += OnLogicTick;
                    _subscribedTo = game;
                }

                string mode = _config.DeterministicMode ? "MP" : "SP";
                string name = new string((level?.Name ?? "level").Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
                string dir = Path.Combine(ModEntry.Mod.ModPath, "runs", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + mode + "-" + name);
                _recorder = new StateRecorder(dir, _config.RecordTicks, _config.DumpEvery, _config.PauseWhenDone);
                Log.Info("Recording " + _config.RecordTicks + " ticks into " + dir + " (starts at the first logic tick; don't give any commands)");
            }
            catch (Exception ex)
            {
                Log.Error("LoadLevel postfix failed", ex);
            }
        }

        private static void OnLogicTick()
        {
            StateRecorder recorder = _recorder;
            if (recorder == null || recorder.Finished) return;
            try
            {
                recorder.OnLogicTick();
            }
            catch (Exception ex)
            {
                Log.Error("Recorder failed, stopping this run", ex);
                recorder.Finish("error");
            }
        }
    }
}
