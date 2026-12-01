using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// Phase C step 6: a settlement whose Command Center is destroyed or infected has fallen, but the game goes on while
    /// another settlement still has one. The game ends a level through ZXSystem_GameLevel.EndGame(won: false), queued at
    /// the next frame start by the Command Center's death (CLife) or infection (CInfected): the same moment on every PC.
    /// There we look which settlements still have a standing Command Center. A fallen settlement's players watch from
    /// then on: they can no longer select or order anything. When no settlement is left, the game is lost as usual.
    /// </summary>
    internal static class Defeat
    {
        private static readonly HashSet<int> Fallen = new HashSet<int>();

        public static void Reset() => Fallen.Clear();

        public static bool HasFallen(int settlement) => settlement > 0 && Fallen.Contains(settlement);

        /// <summary>Settlements with a standing (alive, not infected) Command Center.</summary>
        private static HashSet<int> Standing()
        {
            var result = new HashSet<int>();
            foreach (DXEntity e in DXGame.Current.EntitiesOfType(typeof(CommandCenter)))
            {
                if (e == null || e.Disposed || !(e is Building b) || b.Infected) continue;
                CLife life = e.GetComponent<CLife>();
                if (life == null || !life.IsAlive) continue;
                int s = Settlements.OwnerOf(e);
                if (s > 0) result.Add(s);
            }
            return result;
        }

        private static string Members(int settlement)
        {
            var names = new List<string>();
            foreach (Net.Session.Slot slot in Net.Session.Slots)
                if (slot.Taken && Settlements.SettlementOfPlayer(slot.Player) == settlement) names.Add(slot.Name);
            return names.Count == 0 ? "" : " (" + string.Join(", ", names) + ")";
        }

        public static IEnumerable<int> FallenList => Fallen.OrderBy(s => s);

        public static void MarkFallen(int settlement) => Fallen.Add(settlement);

        /// <summary>Test (TestDestroySettlement2AtTick): destroy settlement 2's Command Center at that tick (logic thread, every PC).</summary>
        public static void OnTickEnd(long tick)
        {
            int swarmAt = Determinism.DeterminismTest.CurrentConfig?.TestSwarmAtTick ?? 0;
            if (Settlements.Active && swarmAt > 0 && (tick == swarmAt || tick == swarmAt + 600 || tick == swarmAt + 1200))
            {
                // Test (TestSwarmAtTick): every zombie becomes part of a swarm; how they spread, and later where they are.
                var targets = new int[Settlements.Count + 1];
                var near = new int[Settlements.Count + 1];
                int n = 0;
                foreach (DXEntity e in DXGame.Current.EntitiesOfType(typeof(Zombie)).OrderBy(x => x.ID).ToList())
                {
                    if (!(e is Zombie z) || z.Disposed) continue;
                    if (tick == swarmAt) z.AttackCommandCenter = true;
                    n++;
                    CommandCenter cc = SwarmTargets.TargetFor(z);
                    if (cc != null) targets[Settlements.OwnerOf(cc)]++;
                    for (int s = 1; s <= Settlements.Count; s++)
                        if (s <= Settlements.StartCells.Count && Math.Abs(z.CellX - Settlements.StartCells[s - 1].X) + Math.Abs(z.CellY - Settlements.StartCells[s - 1].Y) <= 40) near[s]++;
                }
                Log.Info("Swarm test at tick " + tick + ": " + n + " zombies; targets " + string.Join(" ", Enumerable.Range(1, Settlements.Count).Select(s => "s" + s + "=" + targets[s]))
                         + "; within 40 cells " + string.Join(" ", Enumerable.Range(1, Settlements.Count).Select(s => "s" + s + "=" + near[s])));
            }
            int veteransAt = Determinism.DeterminismTest.CurrentConfig?.TestVeteransAtTick ?? 0;
            if (Settlements.Active && veteransAt > 0 && tick == veteransAt)
            {
                // Test (TestVeteransAtTick): every player unit that can be a veteran becomes one (chevrons on screen).
                int n = 0;
                foreach (DXEntity e in DXGame.Current.EntitiesOfType(typeof(Human)).OrderBy(x => x.ID).ToList())
                    if (e is Human h && !h.Disposed && h._Team == ZXTeamType.Player && h.CanBeVeteran && !h.IsVeteran) { h.IsVeteran = true; n++; }
                Log.Info("Settlements: test made " + n + " veteran(s) at tick " + tick);
            }
            int at = Determinism.DeterminismTest.CurrentConfig?.TestDestroySettlement2AtTick ?? 0;
            if (!Settlements.Active || at <= 0 || tick != at) return;
            foreach (DXEntity e in DXGame.Current.EntitiesOfType(typeof(CommandCenter)).ToList())
            {
                if (e == null || e.Disposed || Settlements.OwnerOf(e) != 2) continue;
                Log.Info("Settlements: test destroys settlement 2's Command Center #" + e.ID + " at tick " + tick);
                e.GetComponent<CLife>()?.AddDamage(10000000, false, default(ZXDamageType));
            }
        }

        [HarmonyPatch(typeof(ZXSystem_GameLevel), nameof(ZXSystem_GameLevel.EndGame))]
        private static class EndGamePatch
        {
            [HarmonyPrefix]
            private static bool Prefix(bool won)
            {
                if (won || !Settlements.Active) return true;
                try
                {
                    HashSet<int> standing = Standing();
                    List<int> newlyFallen = Enumerable.Range(1, Settlements.Count).Where(s => !standing.Contains(s) && !Fallen.Contains(s)).ToList();
                    if (standing.Count == 0) { Log.Info("Settlements: no settlement is left; the game is lost"); return true; }
                    if (newlyFallen.Count == 0)
                    {
                        // Every settlement still stands: a loss for another reason (a level event); the game's own rule.
                        if (Fallen.Count == 0) return true;
                        return false; // a late duplicate of an earlier fall
                    }
                    int own = Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
                    foreach (int s in newlyFallen)
                    {
                        Fallen.Add(s);
                        Log.Info("Settlements: settlement " + s + Members(s) + " has fallen at tick " + Determinism.DeterministicClock.Ticks
                                 + "; standing: " + string.Join(",", standing.OrderBy(x => x)));
                        string text = s == own
                            ? "Your settlement has fallen. You can watch the others play on."
                            : "Settlement " + s + Members(s) + " has fallen.";
                        try { ZXSystem_GameLevel.get_Current()?.ShowMessage(text, Color.OrangeRed, 12000); }
                        catch (Exception ex) { Log.Error("Settlements: could not show the fall message", ex); }
                    }
                    return false;
                }
                catch (Exception ex)
                {
                    Log.Error("Settlements: defeat check failed; the game's own rule applies", ex);
                    return true;
                }
            }
        }
    }
}
