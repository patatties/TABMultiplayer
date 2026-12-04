using System.Linq;
using DXVision;
using ZX;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// Test (ini TestLoseAtTick): at that tick every Command Center gets lethal damage, in ID order, on the logic thread of
    /// every PC. The game then takes its own route to a lost game (CLife's death queues EndGame(false) at the next frame
    /// start), so the GAME LOST screen and what follows it (no "player left" while it shows) can be tested.
    /// </summary>
    internal static class TestLose
    {
        private static bool _done; // once per process: a reloaded game starts at an earlier tick

        public static void OnTickEnd(long tick)
        {
            int at = Determinism.DeterminismTest.CurrentConfig?.TestLoseAtTick ?? 0;
            if (at <= 0 || tick != at || _done) return;
            _done = true;
            int n = 0;
            foreach (DXEntity e in DXGame.Current.EntitiesOfType(typeof(CommandCenter)).OrderBy(x => x.ID).ToList())
            {
                if (e == null || e.Disposed) continue;
                Log.Info("Test: lethal damage to Command Center #" + e.ID + " at tick " + tick + " (TestLoseAtTick)");
                e.GetComponent<CLife>()?.AddDamage(10000000, false, default(ZXDamageType));
                n++;
            }
            Log.Info("Test: " + n + " Command Center(s) destroyed at tick " + tick + "; the game should be lost");
        }
    }
}
