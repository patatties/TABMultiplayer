using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace TABMultiplayer.Extras
{
    /// <summary>
    /// Optional game rules (user, 2026-12-03: "load extra libraries only when such an option is on, so the vanilla mod is
    /// not affected by this extra work"). The rules live in their own assembly, TABMultiplayer.Extras (src\
    /// TABMultiplayer.Extras), embedded in this DLL: releases and the build id cover it. It is loaded from memory the first
    /// time a game with such a rule starts, and each rule's game patches are set before that level loads and removed when
    /// a game without it starts. A game without any rule never loads it.
    /// </summary>
    internal static class ExtrasLoader
    {
        private const string Resource = "TABMultiplayer.Extras.dll";
        private static Type _entry;
        private static bool _failed;
        private static Func<object, int> _rankOf;
        private static Action<long> _tickEnd;

        /// <summary>Before every level load (main thread, no tick): the rules of this game.</summary>
        public static void BeforeLevelLoad(bool sessionGame)
        {
            bool veterancy = sessionGame && Net.Session.ExpertVeterancy;
            if (_entry == null && !veterancy) return; // never needed so far: stays unloaded
            if (!Load()) return;
            try { _entry.GetMethod("Set").Invoke(null, new object[] { "veterancy", veterancy }); }
            catch (Exception ex) { Log.Error("Extras: could not switch Expert Veterancy " + (veterancy ? "on" : "off"), ex); }
        }

        /// <summary>End of every logic tick (logic thread): the rules' own per-tick work (abilities). Nothing before the first load.</summary>
        public static void OnTickEnd(long tick)
        {
            if (_tickEnd == null) return;
            try { _tickEnd(tick); } catch (Exception ex) { Log.Error("Extras: tick end failed", ex); }
        }

        /// <summary>A unit's Expert Veterancy rank, 0 when the rule is off (UI: chevrons).</summary>
        public static int RankOf(object entity)
        {
            if (_rankOf == null) return 0;
            try { return _rankOf(entity); } catch { return 0; }
        }

        private static bool Load()
        {
            if (_entry != null) return true;
            if (_failed) return false;
            try
            {
                byte[] bytes;
                using (Stream s = typeof(ExtrasLoader).Assembly.GetManifestResourceStream(Resource))
                {
                    if (s == null) { _failed = true; Log.Error("Extras: this build has no " + Resource + " inside"); return false; }
                    bytes = new byte[s.Length];
                    s.Read(bytes, 0, bytes.Length);
                }
                // Its references (the game, DXVision, Harmony) are already loaded: hand those over by name.
                AppDomain.CurrentDomain.AssemblyResolve += Resolve;
                Assembly asm = Assembly.Load(bytes);
                _entry = asm.GetType("TABMultiplayer.Extras.ExtrasEntry", true);
                var services = new Dictionary<string, object>
                {
                    ["log"] = (Action<string>)(m => Log.Info(m)),
                    ["error"] = (Action<string, Exception>)((m, e) => { if (e != null) Log.Error(m, e); else Log.Error(m); }),
                    // Presentation only: another player's unit (rank-up message and sound stay with its owner).
                    ["foreign"] = (Func<object, bool>)(o => o is DXVision.DXEntity de && TABMultiplayer.Settlements.Alerts.Foreign(de)),
                };
                _entry.GetMethod("Init").Invoke(null, new object[] { services });
                _rankOf = (Func<object, int>)Delegate.CreateDelegate(typeof(Func<object, int>), _entry.GetMethod("RankOf"));
                _tickEnd = (Action<long>)Delegate.CreateDelegate(typeof(Action<long>), _entry.GetMethod("OnTickEnd"));
                Log.Info("Extras: loaded " + asm.GetName().Name + " (" + bytes.Length + " bytes)");
                return true;
            }
            catch (Exception ex)
            {
                _failed = true;
                Log.Error("Extras: could not load the optional rules; the game runs without them", ex);
                return false;
            }
        }

        private static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }
}
