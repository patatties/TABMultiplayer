using System;
using System.Collections.Generic;
using HarmonyLib;

namespace TABMultiplayer.Extras
{
    /// <summary>
    /// The only door between the core mod and the optional game rules (called by reflection from the core's
    /// Extras.ExtrasLoader). The core hands a few services as delegates (log, error); this assembly never references the
    /// core, so the core's multiplayer code cannot be changed from here. Every rule patches the game under its own Harmony
    /// id, set before a level loads and removed when a game without that rule starts.
    /// </summary>
    public static class ExtrasEntry
    {
        internal static Action<string> Info = _ => { };
        internal static Action<string, Exception> Error = (_, __) => { };

        /// <summary>The entity belongs to another player's settlement (UI and sound only: never decide simulation with it).</summary>
        internal static Func<object, bool> Foreign = _ => false;

        private static readonly Dictionary<string, Harmony> Active = new Dictionary<string, Harmony>();

        /// <summary>Services of the core: "log" (Action&lt;string&gt;), "error" (Action&lt;string, Exception&gt;), "foreign" (Func&lt;object, bool&gt;).</summary>
        public static void Init(IDictionary<string, object> services)
        {
            if (services.TryGetValue("log", out object log) && log is Action<string> l) Info = l;
            if (services.TryGetValue("error", out object err) && err is Action<string, Exception> e) Error = e;
            if (services.TryGetValue("foreign", out object fo) && fo is Func<object, bool> f) Foreign = f;
        }

        /// <summary>Turn a rule on or off for the level about to load (main thread, no tick running).</summary>
        public static void Set(string rule, bool on)
        {
            bool isOn = Active.ContainsKey(rule);
            if (on == isOn)
            {
                if (on) Reset(rule); // a new level with the rule still on: its per-game state starts fresh
                return;
            }
            if (on)
            {
                var harmony = new Harmony("TABMultiplayer.Extras." + rule);
                switch (rule)
                {
                    case "veterancy": Veterancy.ExpertVeterancy.Patch(harmony); break;
                    default: Error("Extras: unknown rule " + rule, null); return;
                }
                Active[rule] = harmony;
                Reset(rule);
                Info("Extras: " + rule + " on");
            }
            else
            {
                Active[rule].UnpatchAll(Active[rule].Id);
                Active.Remove(rule);
                Info("Extras: " + rule + " off (its patches removed)");
            }
        }

        public static bool IsOn(string rule) => Active.ContainsKey(rule);

        /// <summary>End of every logic tick (logic thread, called by the core while this assembly is loaded).</summary>
        public static void OnTickEnd(long tick)
        {
            if (Active.ContainsKey("veterancy")) Veterancy.Abilities.OnTickEnd(tick);
        }

        private static void Reset(string rule)
        {
            if (rule == "veterancy") { Veterancy.ExpertVeterancy.Reset(); Veterancy.Abilities.Reset(); }
        }

        /// <summary>For the core's chevrons: a unit's rank 0..5 (0 when the rule is off or the unit has none).</summary>
        public static int RankOf(object entity) => IsOn("veterancy") ? Veterancy.ExpertVeterancy.RankOf(entity) : 0;
    }
}
