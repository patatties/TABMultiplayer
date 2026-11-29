using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using DXVision;
using HarmonyLib;
using TABMultiplayer.Determinism;
using ZX;

namespace TABMultiplayer.Net
{
    /// <summary>
    /// Phase A: no free pause in a lockstep session, only a pause vote.
    ///
    /// While a session runs (Lockstep active, other player still there, first tick done, game not ending),
    /// DXGame.Paused always equals <see cref="Paused"/>: menus, message windows and questions no longer stop
    /// the clock. The game's own pause key (Space) and pause button become the vote:
    ///   - not paused, no open request: ask for a pause (at most <see cref="RequestsPerPlayer"/> per game);
    ///   - the other player asked less than <see cref="RequestTimeoutSec"/> s ago: agree, both pause;
    ///   - paused: resume (either player may resume).
    /// A pause doesn't have to start on the same tick on both sides: lockstep makes the running side wait.
    ///
    /// Messages over the lockstep link: PAUSE|REQ|requestsLeft, PAUSE|YES, PAUSE|RESUME.
    /// </summary>
    internal static class PauseVote
    {
        public const int RequestsPerPlayer = 3;
        private const double RequestTimeoutSec = 20;
        private const int MessageMs = 6000;

        /// <summary>The voted pause state.</summary>
        public static bool Paused { get; private set; }

        private static bool _ending;
        private static int _requestsUsed;
        private static readonly Stopwatch OwnRequest = new Stopwatch();
        private static readonly Stopwatch PeerRequest = new Stopwatch();
        private static readonly ConcurrentQueue<Action> MainThread = new ConcurrentQueue<Action>();

        [ThreadStatic] private static bool _direct;

        /// <summary>True while DXGame.Paused is forced to the voted state.</summary>
        private static bool Enforced =>
            Lockstep.Active && !Lockstep.PeerGone && !_ending && DeterministicClock.Ticks > 0;

        public static void Reset()
        {
            Paused = false;
            _ending = false;
            _requestsUsed = 0;
            OwnRequest.Reset();
            PeerRequest.Reset();
            while (MainThread.TryDequeue(out _)) { }
        }

        /// <summary>Set DXGame.Paused from our own code (tests, recorder) without the vote rule. Main thread only.</summary>
        public static void SetPausedDirect(DXGame game, bool paused)
        {
            _direct = true;
            try { game.Paused = paused; }
            finally { _direct = false; }
        }

        // ---------------- network (any thread) ----------------

        /// <summary>PAUSE|kind|... from the other player.</summary>
        public static void OnMessage(string[] p)
        {
            string kind = p.Length > 1 ? p[1] : "";
            MainThread.Enqueue(() =>
            {
                switch (kind)
                {
                    case "REQ":
                        if (Paused) return;
                        if (OwnRequest.IsRunning)
                        {
                            // Both asked at the same time: that is agreement.
                            OwnRequest.Reset();
                            Lockstep.SendControl("PAUSE|YES");
                            Apply(true, "Game paused: both players agreed. Press Space to resume.");
                            return;
                        }
                        PeerRequest.Restart();
                        Show("The other player wants to pause. Press Space to agree.");
                        break;
                    case "YES":
                        OwnRequest.Reset();
                        if (!Paused) Apply(true, "Game paused: both players agreed. Press Space to resume.");
                        break;
                    case "RESUME":
                        if (Paused) Apply(false, "The other player resumed the game.");
                        break;
                }
            });
        }

        /// <summary>The other player left: drop the vote, single-player pause rules apply again.</summary>
        public static void OnPeerLost()
        {
            MainThread.Enqueue(() =>
            {
                OwnRequest.Reset();
                PeerRequest.Reset();
                Show(Paused
                    ? "The other player left the game. Press Space to continue on your own."
                    : "The other player left the game. You continue on your own.");
            });
        }

        // ---------------- main thread ----------------

        public static void Frame()
        {
            while (MainThread.TryDequeue(out Action action))
            {
                try { action(); }
                catch (Exception ex) { Log.Error("PauseVote: action failed", ex); }
            }
            if (OwnRequest.IsRunning && OwnRequest.Elapsed.TotalSeconds > RequestTimeoutSec)
            {
                OwnRequest.Reset();
                Show("Pause request expired: the other player did not agree.");
            }
            if (PeerRequest.IsRunning && PeerRequest.Elapsed.TotalSeconds > RequestTimeoutSec) PeerRequest.Reset();
            CheckTestTrigger();
        }

        private static readonly Stopwatch TriggerPoll = Stopwatch.StartNew();

        /// <summary>
        /// Test hook (run-tests.ps1 -Actions "..:PauseKey"): the file pausekey[.iN].trigger in the mod folder
        /// counts as one press of the pause key. Posted key messages don't reach a Steam-started instance.
        /// </summary>
        private static void CheckTestTrigger()
        {
            if (!Enforced || TriggerPoll.ElapsedMilliseconds < 250) return;
            TriggerPoll.Restart();
            string path = System.IO.Path.Combine(ModEntry.Mod.ModPath, "pausekey" + Instance.FileSuffix + ".trigger");
            if (!System.IO.File.Exists(path)) return;
            System.IO.File.Delete(path);
            Log.Info("PauseVote: test trigger = pause key");
            OnPauseKey();
        }

        /// <summary>The player pressed Space or clicked the pause button.</summary>
        private static void OnPauseKey()
        {
            if (Paused)
            {
                Lockstep.SendControl("PAUSE|RESUME");
                Apply(false, "You resumed the game.");
                return;
            }
            if (PeerRequest.IsRunning)
            {
                PeerRequest.Reset();
                Lockstep.SendControl("PAUSE|YES");
                Apply(true, "Game paused: both players agreed. Press Space to resume.");
                return;
            }
            if (OwnRequest.IsRunning)
            {
                Show("Waiting for the other player to agree to the pause...");
                return;
            }
            if (_requestsUsed >= RequestsPerPlayer)
            {
                Show("No pause requests left (" + RequestsPerPlayer + " per game).");
                return;
            }
            _requestsUsed++;
            int left = RequestsPerPlayer - _requestsUsed;
            OwnRequest.Restart();
            Lockstep.SendControl("PAUSE|REQ|" + left);
            Show("Pause requested (" + left + " left). Waiting for the other player to agree...");
        }

        private static void Apply(bool paused, string message)
        {
            Paused = paused;
            DXGame game = DXGame.Current;
            if (game != null)
            {
                _direct = true;
                try
                {
                    game.Paused = paused;
                    ZXLevelState.get_Current()?.OnGamePausedChanged(); // the game's own pause-time statistics
                }
                finally { _direct = false; }
            }
            Show(message);
        }

        private static void Show(string message)
        {
            Log.Info("PauseVote: " + message);
            try { ZXSystem_GameLevel.get_Current()?.ShowMessage(message, Color.Gold, MessageMs); }
            catch (Exception ex) { Log.Error("PauseVote: could not show a message", ex); }
        }

        // ---------------- patches ----------------

        /// <summary>Every frame (also while paused or on the menu): handle vote messages and expiry.</summary>
        [HarmonyPatch(typeof(DXGame), "SetCamera")]
        private static class FramePatch
        {
            [HarmonyPrefix]
            private static void Prefix()
            {
                try { Frame(); }
                catch (Exception ex) { Log.Error("PauseVote: frame failed", ex); }
            }
        }

        /// <summary>In a session, any pause or unpause by the game itself is replaced by the voted state.</summary>
        [HarmonyPatch(typeof(DXGame), nameof(DXGame.Paused), MethodType.Setter)]
        private static class PausedSetterPatch
        {
            [HarmonyPrefix]
            private static void Prefix(ref bool value)
            {
                if (_direct || !Enforced) return;
                value = Paused;
            }
        }

        /// <summary>
        /// The pause key and pause button toggle Paused (a no-op in a session, see above) and then call this.
        /// Nothing else calls it, so here it means "the player pressed pause".
        /// </summary>
        [HarmonyPatch(typeof(ZXLevelState), nameof(ZXLevelState.OnGamePausedChanged))]
        private static class PauseKeyPatch
        {
            [HarmonyPrefix]
            private static bool Prefix()
            {
                if (_direct || !Enforced) return true;
                try { OnPauseKey(); }
                catch (Exception ex) { Log.Error("PauseVote: pause key failed", ex); }
                return false;
            }
        }

        /// <summary>The end of a game may pause it as usual (win/lose screen).</summary>
        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.EndGameSurvival))]
        private static class EndSurvivalPatch
        {
            [HarmonyPrefix]
            private static void Prefix() => _ending = true;
        }

        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.EndGameCampaign))]
        private static class EndCampaignPatch
        {
            [HarmonyPrefix]
            private static void Prefix() => _ending = true;
        }
    }
}
