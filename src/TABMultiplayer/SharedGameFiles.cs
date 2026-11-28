using System;
using System.IO;
using HarmonyLib;
using ICSharpCode.SharpZipLib.Zip;

namespace TABMultiplayer
{
    /// <summary>
    /// Several game instances run at the same time (multiplayer on one PC, parallel tests). The engine's
    /// ZipResourceManager opens ZXGame.dxgal (image gallery of the project) read-only, but if that fails it
    /// re-creates the file with ZipFile.Create: that truncates the shared file in the game folder and keeps it
    /// locked, so a second instance can't start (and the file lost its content once during testing).
    /// Never let the game re-create a .dxgal: use an empty in-memory zip instead.
    /// </summary>
    [HarmonyPatch(typeof(ZipFile), nameof(ZipFile.Create), new[] { typeof(string) })]
    internal static class SharedGameFiles
    {
        [HarmonyPrefix]
        private static bool Prefix(string name, ref ZipFile __result)
        {
            if (name == null || !name.EndsWith(".dxgal", StringComparison.OrdinalIgnoreCase)) return true;
            Log.Info("Not re-creating shared " + Path.GetFileName(name) + "; using an empty in-memory gallery");
            __result = ZipFile.Create(new MemoryStream());
            return false;
        }
    }
}
