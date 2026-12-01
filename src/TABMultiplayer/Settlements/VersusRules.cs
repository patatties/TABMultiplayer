using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Components;
using ZX.Entities;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// Versus (lobby game mode): settlements fight each other. Units and towers find targets through the world grid
    /// with a category bit mask (CEntityWatcher._EnemyMask = ZXEntity.GetEnemyMask(): humans look for Zombie and
    /// Scavenger bits). In versus every settlement's living entities carry an own category bit (bits the game does not
    /// use), and a settlement's enemy mask also holds the other settlements' bits; zombies still hunt everyone.
    /// An entity gets its owner after it was made, so its category and its watcher's mask are refreshed at the next
    /// frame start (between two ticks, the same moment on every PC). The last standing settlement wins (Defeat).
    /// </summary>
    internal static class VersusRules
    {
        private static readonly uint[] Bits = { 0u, 0x40000u, 0x80000u, 0x800000u, 0x1000000u };
        private static readonly FieldInfo CategoryField = AccessTools.Field(typeof(ZXEntity), "_BodyCategoryMask");
        private static readonly List<ZXEntity> Queue = new List<ZXEntity>();
        private static bool _initialised;

        public static bool On => Settlements.Active && Settlements.Versus;

        public static void Reset()
        {
            lock (Queue) Queue.Clear();
            _initialised = false;
        }

        private static uint BitOf(int s) => s >= 1 && s < Bits.Length ? Bits[s] : 0u;

        private static uint OthersOf(int s)
        {
            uint m = 0;
            for (int o = 1; o <= Settlements.Count && o < Bits.Length; o++) if (o != s) m |= Bits[o];
            return m;
        }

        /// <summary>An entity got its owner: refresh its category and enemy mask at the next frame start.</summary>
        public static void Enqueue(DXEntity e)
        {
            if (On && e is ZXEntity z) lock (Queue) Queue.Add(z);
        }

        /// <summary>Frame start (Settlements.ProcessPending): the queued entities, in ID order.</summary>
        public static void Process()
        {
            if (!On) return;
            if (!_initialised)
            {
                // First frame of the game (also a loaded save, whose owners came from the sidecar): everyone.
                _initialised = true;
                foreach (DXEntity e in DXGame.Current.Entities) if (Settlements.OwnerOf(e) > 0) Enqueue(e);
                Log.Info("Versus: settlements " + string.Join(", ", Enumerable.Range(1, Settlements.Count).Select(s => s + " = bit 0x" + BitOf(s).ToString("x"))));
            }
            List<ZXEntity> list;
            lock (Queue)
            {
                if (Queue.Count == 0) return;
                list = Queue.Distinct().OrderBy(z => z.ID).ToList();
                Queue.Clear();
            }
            foreach (ZXEntity z in list)
            {
                if (z.Disposed) continue;
                try
                {
                    z.UpdateCategoryMask();
                    CEntityWatcher watcher = z.GetComponent<CEntityWatcher>();
                    if (watcher != null && watcher._EnemyMask != 0) watcher._EnemyMask = z.GetEnemyMask();
                }
                catch (Exception ex) { Log.Error("Versus: refreshing " + z.ID + " failed", ex); }
            }
        }

        [HarmonyPatch(typeof(ZXEntity), nameof(ZXEntity.UpdateCategoryMask))]
        private static class CategoryPatch
        {
            [HarmonyPostfix]
            private static void Postfix(ZXEntity __instance)
            {
                if (!On || CategoryField == null) return;
                int s = Settlements.OwnerOf(__instance);
                if (s == 0) return;
                uint mask = (uint)CategoryField.GetValue(__instance);
                if (mask == 8u) return; // dead
                CategoryField.SetValue(__instance, mask | BitOf(s));
            }
        }

        /// <summary>
        /// Area damage (explosions, flames, grenades): the game picks the entities in the area with a category mask; a
        /// human's attack only hits zombies (and explosive things). In versus it also hits the other settlements, never
        /// the own one. The mask is adjusted right before each area query of GetEntitiesInEffectAreaFromActor.
        /// </summary>
        public static uint AreaMask(uint mask, ZXEntity actor, ZX.Commands.ZXCommand command)
        {
            if (!On || actor == null || actor is Zombie) return mask;
            if (command?.get_Params()?.FriendlyDamage == true) return mask; // already everyone
            int s = Settlements.OwnerOf(actor);
            return s > 0 ? mask | OthersOf(s) : mask;
        }

        [HarmonyPatch(typeof(ZX.Commands.ZXCommand), nameof(ZX.Commands.ZXCommand.GetEntitiesInEffectAreaFromActor))]
        private static class AreaDamagePatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                MethodInfo query = AccessTools.Method(typeof(DXWorldGrid), nameof(DXWorldGrid.GetEntitiesInCircle),
                    new[] { typeof(System.Drawing.PointF), typeof(float), typeof(uint), typeof(List<DXEntity>) });
                MethodInfo adjust = AccessTools.Method(typeof(VersusRules), nameof(AreaMask));
                var list = instructions.ToList();
                int n = 0;
                for (int i = list.Count - 1; i >= 1; i--)
                {
                    // ... position, radius, mask, <list argument> call: the mask is adjusted before the list argument.
                    if (query == null || !list[i].Calls(query)) continue;
                    CodeInstruction listArg = list[i - 1];
                    var inserted = new[]
                    {
                        new CodeInstruction(System.Reflection.Emit.OpCodes.Ldarg_1),
                        new CodeInstruction(System.Reflection.Emit.OpCodes.Ldarg_0),
                        new CodeInstruction(System.Reflection.Emit.OpCodes.Call, adjust),
                    };
                    inserted[0].MoveLabelsFrom(listArg);
                    list.InsertRange(i - 1, inserted);
                    n++;
                }
                if (n == 0) Log.Error("Versus: no area query found in GetEntitiesInEffectAreaFromActor");
                else Log.Info("Versus: area damage hits other settlements (" + n + " area queries)");
                return list;
            }
        }
        [HarmonyPatch(typeof(ZXEntity), nameof(ZXEntity.GetEnemyMask))]
        private static class EnemyMaskPatch
        {
            [HarmonyPostfix]
            private static void Postfix(ZXEntity __instance, ref uint __result)
            {
                if (!On || __instance.get_Params()?.Nature != ZXNatureType.Empire) return;
                int s = Settlements.OwnerOf(__instance);
                if (s > 0) __result |= OthersOf(s);
            }
        }
    }
}
