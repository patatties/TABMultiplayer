using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DXVision;
using HarmonyLib;
using ZX;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Test: "TestDifferentSettingsInstance2 = true" makes window 2 see a completely different set of options than
    /// window 1, as two real players would have (user's idea after the grass desync, 2026-11-29). Both windows share
    /// one Configuration.txt, so the options are changed where they are read: the property getters of
    /// ZXGameConfiguration and DXGameConfiguration. Left alone: monitor, refresh rate, window mode and size (they
    /// would break the window, and the camera is covered by the camera tests).
    /// </summary>
    internal static class SettingsVariation
    {
        public static bool Active { get; private set; }

        /// <summary>Called at mod load (before the game reads its options).</summary>
        public static void Configure(Config config)
        {
            Active = config.TestDifferentSettingsInstance2 && Instance.Id == 2;
            if (!Active) return;
            GrassQuality.TestOverride = DXQuality4Type.VeryLow; // no grass at all (multiplayer still forces Medium)
            Log.Info("SettingsVariation: this window uses different options (shader, textures, language, VSync, timing, colour-blind mode, alerts, keys, volumes, grass)");
        }

        private static IEnumerable<MethodBase> Getters(Type returnType, params string[] names) =>
            new[] { typeof(ZXGameConfiguration), typeof(DXGameConfiguration) }
                .SelectMany(t => t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                .Where(p => p.PropertyType == returnType && names.Contains(p.Name) && p.GetGetMethod() != null)
                .Select(p => (MethodBase)p.GetGetMethod());

        private static T Other<T>(T current) where T : struct
        {
            T[] values = (T[])Enum.GetValues(typeof(T));
            return values.FirstOrDefault(v => !v.Equals(current) && !v.ToString().Contains("Custom")) is T other && !other.Equals(default(T)) ? other : values.First(v => !v.Equals(current));
        }

        [HarmonyPatch]
        private static class BoolPatch
        {
            private static IEnumerable<MethodBase> TargetMethods() =>
                Getters(typeof(bool), "VSync", "HighPerformanceTiming", "BlindnessMode", "DisplayAlertsVisibleOnScreen", "LockMouseOnScreen");

            [HarmonyPostfix]
            private static void Postfix(ref bool __result) { if (Active) __result = !__result; }
        }

        [HarmonyPatch]
        private static class VolumePatch
        {
            private static IEnumerable<MethodBase> TargetMethods() =>
                Getters(typeof(float), "VolumeGlobal", "VolumeMusic", "VolumeInterface", "VolumeEffects", "VolumeAmbient",
                    "VolumeUnitVoices", "VolumeNotifications", "VolumeCinematics");

            [HarmonyPostfix]
            private static void Postfix(ref float __result) { if (Active) __result = 0f; }
        }

        [HarmonyPatch]
        private static class MaxTexturesPatch
        {
            private static IEnumerable<MethodBase> TargetMethods() => Getters(typeof(int), "MaxTextures");

            [HarmonyPostfix]
            private static void Postfix(ref int __result) { if (Active) __result = Math.Max(4, __result / 3); }
        }

        [HarmonyPatch]
        private static class ShaderQualityPatch
        {
            private static IEnumerable<MethodBase> TargetMethods() => Getters(typeof(DXQuality4Type), "ShaderQuality");

            [HarmonyPostfix]
            private static void Postfix(ref DXQuality4Type __result)
            {
                if (Active) __result = __result == DXQuality4Type.Low || __result == DXQuality4Type.VeryLow ? DXQuality4Type.High : DXQuality4Type.Low;
            }
        }

        [HarmonyPatch]
        private static class TextureQualityPatch
        {
            private static IEnumerable<MethodBase> TargetMethods() => Getters(typeof(DXAtlasQualityType), "TextureQuality");

            [HarmonyPostfix]
            private static void Postfix(ref DXAtlasQualityType __result) { if (Active) __result = Other(__result); }
        }

        [HarmonyPatch]
        private static class LanguagePatch
        {
            private static IEnumerable<MethodBase> TargetMethods() => Getters(typeof(DXLanguageType), "Language");

            [HarmonyPostfix]
            private static void Postfix(ref DXLanguageType __result) { if (Active) __result = Other(__result); }
        }

        [HarmonyPatch]
        private static class KeyboardPatch
        {
            private static IEnumerable<MethodBase> TargetMethods() => Getters(typeof(ZXKeyboardLayoutType), "KeyboardLayout");

            [HarmonyPostfix]
            private static void Postfix(ref ZXKeyboardLayoutType __result) { if (Active) __result = ZXKeyboardLayoutType.CameraWASD; }
        }
    }
}
