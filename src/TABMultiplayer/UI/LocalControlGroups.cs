using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DXVision;
using TABMultiplayer.Net;
using ZX;
using ZX.Entities;

namespace TABMultiplayer.UI
{
    /// <summary>
    /// Each player keeps their own control groups (Ctrl+1..8) in a multiplayer game (user, 2026-12-03: "after a reload the
    /// control groups only work for the host"). The game keeps the groups in ZXLevelState and saves them, and every PC
    /// reloads the host's save, so after a resync or a reconnect everyone had the host's groups. Here every PC remembers its
    /// own groups (entity IDs, which survive a save and load) while the game runs, and puts them back after a reload. At
    /// the start of a session game a client starts with no groups instead of the host's. UI only: the groups never reach
    /// the simulation (Determinism.ChaseGroupsFix keeps the Chase behaviour away from them).
    /// </summary>
    internal static class LocalControlGroups
    {
        private static ulong[][] _snapshot;
        private static readonly Stopwatch Timer = Stopwatch.StartNew();

        /// <summary>Main thread, every frame while the game runs normally (not loading, not reloading).</summary>
        public static void Frame()
        {
            if (Timer.ElapsedMilliseconds < 500) return;
            Timer.Restart();
            try
            {
                ZXLevelState state = ZXLevelState.get_Current();
                if (state == null || !Determinism.DeterminismTest.LevelReady) return;
                _snapshot = state.get_EntitySelectionGroups().Select(g => g.Where(e => e != null && !e.Disposed).Select(e => e.ID).ToArray()).ToArray();
            }
            catch (Exception ex) { Log.Error("LocalControlGroups: snapshot failed", ex); }
        }

        /// <summary>
        /// A session game has just loaded (main thread). After a reload of the same game: our own groups come back. At the
        /// start of a session game: the host keeps the save's groups (its own), a client starts with none.
        /// </summary>
        public static void AfterLoad(bool reload)
        {
            if (Replay.Playing) return; // a replay loads the save exactly as it is (the recorded game had its groups)
            try
            {
                ZXLevelState state = ZXLevelState.get_Current();
                ZXSystem_GameLevel level = ZXSystem_GameLevel.get_Current();
                if (state == null) return;
                if (!reload && Lockstep.IsHost) { _snapshot = null; return; }
                List<ZXEntity>[] groups = Enumerable.Range(0, 9).Select(_ => new List<ZXEntity>()).ToArray();
                int restored = 0;
                if (reload && _snapshot != null)
                {
                    for (int n = 0; n < groups.Length && n < _snapshot.Length; n++)
                        foreach (ulong id in _snapshot[n])
                            if (DXGame.Current.GetEntityByID(id) is ZXEntity e && !e.Disposed) { groups[n].Add(e); restored++; }
                }
                state._RefEntitySelectionGroups = null; // the save's groups (the host's) would be resolved on the next read
                state._EntitySelectionGroups = groups;
                level?.CheckSelectionGroups(); // redraw the group buttons
                Log.Info("LocalControlGroups: " + (reload ? "own control groups back after the reload (" + restored + " unit(s))" : "a new game: no control groups of the host"));
                if (!reload) _snapshot = null;
            }
            catch (Exception ex) { Log.Error("LocalControlGroups: restoring failed", ex); }
        }
    }
}
