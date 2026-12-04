using System;
using System.Collections.Generic;
using System.Drawing;
using HarmonyLib;
using ZX;
using ZX.Commands;
using ZX.Entities;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Buildings could be built on top of each other in a multiplayer game, walls above all (user, 2026-12-03).
    /// Build.PerformBuild checks the cells, but puts the new building into the world only at the start of the next frame
    /// (InvokeOnStartFrame(AddToScene)). In single player every click is its own frame; in lockstep the input delay
    /// bundles the orders of a few frames into one tick (a wall drag, two players), so two builds in the same tick did not
    /// see each other and both passed. Here a building that passed but is not in the world yet counts as standing: a
    /// later build in the same place is refused, as the game refuses an occupied cell.
    /// Simulation code: runs on every PC in order application, and only reads simulation state (what was built, whether
    /// it is in the world yet), so every PC refuses the same build.
    /// </summary>
    [HarmonyPatch(typeof(Build), nameof(Build.PerformBuild))]
    internal static class BuildOverlapGuard
    {
        private static readonly List<KeyValuePair<Rectangle, ZXEntity>> Pending = new List<KeyValuePair<Rectangle, ZXEntity>>();
        public static long Refused;

        /// <summary>Every game start (static state must not survive a level load).</summary>
        public static void Reset()
        {
            Pending.Clear();
            Refused = 0;
        }

        [HarmonyPrefix]
        private static bool Prefix(ZXCommandTarget target, Type type, ref ZXEntity __result)
        {
            if (type == typeof(TheGreatTelescope)) return true;
            Pending.RemoveAll(p => p.Value == null || p.Value.Disposed || p.Value.InScene);
            if (Pending.Count == 0) return true;
            Rectangle area = target.get_CellArea();
            foreach (var p in Pending)
            {
                if (!p.Key.IntersectsWith(area)) continue;
                Refused++;
                BuildRefund.MarkRefused(); // the order paid already: refunded when its Execute ends
                Log.Info("BuildOverlapGuard: refused a " + type.Name + " at " + area + ": a building placed in the same tick stands there ("
                         + p.Value.GetType().Name + " at " + p.Key + ")");
                try { ZX.Systems.SysSoundSystem.Current.PlayInvalidSound(); } catch { }
                __result = null;
                return false;
            }
            return true;
        }

        [HarmonyPostfix]
        private static void Postfix(ZXEntity __result)
        {
            if (__result != null && !__result.InScene) Pending.Add(new KeyValuePair<Rectangle, ZXEntity>(__result.CellArea, __result));
        }
    }
}
