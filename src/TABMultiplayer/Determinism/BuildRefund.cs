using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using ZX;
using ZX.Commands;
using ZX.Entities;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// A build order the tick refuses is refunded (2026-12-04). ZXCommand.Execute pays a Build order
    /// (ZXLevelState.PayResources: wood, stone, iron, oil, gold, plus food/energy/workers "used" until the next frame start
    /// recounts them) before Build.PerformBuild checks the cells. When PerformBuild then refuses the placement (a cell the
    /// game refuses: Structure.CanBePlacedAtSubCell, which includes Settlements.EnergyAreas; or BuildOverlapGuard), the
    /// player lost the cost for nothing. Here the refusal undoes exactly what that PayResources call took: the amounts
    /// actually taken from the stock (measured before and after it, so a clamp can not make the refund differ) and the
    /// "used" supplies it added.
    ///
    /// One Execute is one payment and one PerformBuild (a wall drag gives one Execute per piece), so each refused piece is
    /// refunded on its own. Only orders lockstep applies (Settlements.ApplyingOrder): the same order on every PC, between
    /// ticks, from simulation data only, never in the cursor path. The economy loaded then is the ordering settlement's
    /// (Lockstep swaps it in), so the refund goes to the settlement that paid. Not refunded: a PerformBuild that defers
    /// itself to the next frame start (it first destroys something in the way), the telescope (no building, but done),
    /// and the bonus builds (gifts, contracts) that never pay.
    /// </summary>
    internal static class BuildRefund
    {
        private sealed class Order
        {
            public Type Type;
            public int Settlement;
            public bool Paid;
            public int Wood, Stone, Iron, Oil, Gold, Food, Energy, Workers; // what PayResources actually took / added
            public bool Built, Refused;
            public int[] Before; // the stock before Execute (test record)
        }

        /// <summary>One applied build order (tests): its net charge = stock before Execute minus stock after it.</summary>
        public struct Record
        {
            public long Tick;
            public int Settlement;
            public Type Type;
            public bool Built, Refunded;
            public int[] Net; // wood, stone, iron, oil, gold
        }

        [ThreadStatic] private static Order _current;
        private static readonly List<Record> Records = new List<Record>();
        private static int _dropped; // records dropped from the front (the list keeps the last 500-1000)
        private static readonly object Gate = new object();
        public static long Refunds;

        /// <summary>Every game start (static state must not survive a level load).</summary>
        public static void Reset()
        {
            lock (Gate) { Records.Clear(); _dropped = 0; }
            Refunds = 0;
            _current = null;
        }

        /// <summary>The build orders applied since <paramref name="from"/> records (tests).</summary>
        public static List<Record> RecordsFrom(int from)
        {
            lock (Gate)
            {
                int i = Math.Max(0, from - _dropped);
                return i >= Records.Count ? new List<Record>() : Records.GetRange(i, Records.Count - i);
            }
        }

        public static int RecordCount { get { lock (Gate) return _dropped + Records.Count; } }

        /// <summary>BuildOverlapGuard refused the PerformBuild of the order being applied.</summary>
        public static void MarkRefused()
        {
            if (_current != null) _current.Refused = true;
        }

        private static int[] Stock(ZXLevelState s) => s == null ? null : new[] { s.Wood, s.Stone, s.Iron, s.Oil, s.Gold };

        [HarmonyPatch(typeof(ZXCommand), nameof(ZXCommand.Execute))]
        private static class ExecutePatch
        {
            [HarmonyPrefix]
            private static void Prefix(ZXCommand __instance, out Order __state)
            {
                __state = _current;
                if (__instance is Build b && Settlements.Settlements.ApplyingOrder)
                    _current = new Order { Type = b.EntityType, Settlement = Settlements.Settlements.Context, Before = Stock(ZXLevelState.get_Current()) };
                else _current = null;
            }

            [HarmonyFinalizer]
            private static void Finalizer(Exception __exception, Order __state)
            {
                Order o = _current;
                _current = __state;
                if (o == null) return;
                try { Finish(o, __exception == null); }
                catch (Exception ex) { Log.Error("Build refund: failed for a " + o.Type?.Name, ex); }
            }
        }

        private static void Finish(Order o, bool ok)
        {
            bool refund = ok && o.Paid && o.Refused && !o.Built;
            if (refund)
            {
                int s = o.Settlement;
                int loaded = s > 0 && Settlements.Economy.Ready ? Settlements.Economy.Loaded : 0;
                if (loaded != s && loaded > 0)
                {
                    // Never expected (nothing in Execute switches the economy): refund to the payer all the same.
                    Log.Error("Build refund: settlement " + loaded + " loaded instead of the paying settlement " + s);
                    Settlements.Economy.Ensure(s);
                }
                ZXLevelState level = ZXLevelState.get_Current();
                level.AddResources(new ZXResourcesCost { Wood = o.Wood, Stone = o.Stone, Iron = o.Iron, Oil = o.Oil, Gold = o.Gold });
                level._FoodUsed -= o.Food;
                level._EnergyUsed -= o.Energy;
                level._WorkersUsed -= o.Workers;
                if (loaded != s && loaded > 0) Settlements.Economy.Ensure(loaded);
                Refunds++;
                Log.Info("Build refund: " + o.Type?.Name + " of settlement " + s + " refused, refunded " + Amounts(o) + " (tick " + DeterministicClock.Ticks + ")");
            }
            int[] after = Stock(ZXLevelState.get_Current());
            int[] net = new int[5];
            if (o.Before != null && after != null) for (int i = 0; i < 5; i++) net[i] = o.Before[i] - after[i];
            lock (Gate)
            {
                if (Records.Count >= 1000) { Records.RemoveRange(0, 500); _dropped += 500; }
                Records.Add(new Record { Tick = DeterministicClock.Ticks, Settlement = o.Settlement, Type = o.Type, Built = o.Built, Refunded = refund, Net = net });
            }
        }

        public static string Amounts(int wood, int stone, int iron, int oil, int gold, int food = 0, int energy = 0, int workers = 0)
        {
            var sb = new StringBuilder();
            void Add(string name, int v) { if (v != 0) sb.Append(sb.Length > 0 ? ", " : "").Append(name).Append(' ').Append(v); }
            Add("gold", gold); Add("wood", wood); Add("stone", stone); Add("iron", iron); Add("oil", oil);
            Add("workers", workers); Add("food", food); Add("energy", energy);
            return sb.Length == 0 ? "nothing" : sb.ToString();
        }

        private static string Amounts(Order o) => Amounts(o.Wood, o.Stone, o.Iron, o.Oil, o.Gold, o.Food, o.Energy, o.Workers);

        /// <summary>What the order's PayResources call actually took (the stock clamps) and added to the used supplies.</summary>
        [HarmonyPatch(typeof(ZXLevelState), nameof(ZXLevelState.PayResources))]
        private static class PayPatch
        {
            [HarmonyPrefix]
            private static void Prefix(ZXLevelState __instance, out int[] __state)
            {
                Order o = _current;
                __state = o != null && !o.Paid && ReferenceEquals(__instance, ZXLevelState.get_Current())
                    ? new[] { __instance.Wood, __instance.Stone, __instance.Iron, __instance.Oil, __instance.Gold, __instance._FoodUsed, __instance._EnergyUsed, __instance._WorkersUsed }
                    : null;
            }

            [HarmonyPostfix]
            private static void Postfix(ZXLevelState __instance, int[] __state)
            {
                Order o = _current;
                if (__state == null || o == null || o.Paid) return;
                o.Paid = true;
                o.Wood = __state[0] - __instance.Wood;
                o.Stone = __state[1] - __instance.Stone;
                o.Iron = __state[2] - __instance.Iron;
                o.Oil = __state[3] - __instance.Oil;
                o.Gold = __state[4] - __instance.Gold;
                o.Food = __instance._FoodUsed - __state[5];
                o.Energy = __instance._EnergyUsed - __state[6];
                o.Workers = __instance._WorkersUsed - __state[7];
            }
        }

        /// <summary>A cell the game refuses while the order's PerformBuild checks its area (EnergyAreas answers here too).</summary>
        [HarmonyPatch(typeof(Structure), nameof(Structure.CanBePlacedAtSubCell))]
        private static class CellPatch
        {
            [HarmonyPostfix]
            private static void Postfix(bool __result)
            {
                if (!__result && _current != null) _current.Refused = true;
            }
        }

        [HarmonyPatch(typeof(Build), nameof(Build.PerformBuild))]
        private static class PerformBuildPatch
        {
            [HarmonyPostfix]
            private static void Postfix(Type type, ZXEntity __result)
            {
                Order o = _current;
                if (o == null) return;
                if (__result != null || type == typeof(TheGreatTelescope)) o.Built = true;
            }
        }
    }
}
