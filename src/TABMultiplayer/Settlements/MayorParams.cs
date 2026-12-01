using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Commands;
using ZX.Entities;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// A mayor's bonuses to unit, building and command stats count only for the own settlement (user, 2026-12-01).
    /// The game keeps one parameter object per entity template and per command (ZXDefaultParams._All) and a mayor's
    /// ZXDefaultParams.ApplyMods changes those shared objects. In a settlement game a settlement gets its own copies of
    /// all parameter objects the first time one of its mayors has stat bonuses; ApplyMods then runs with _All and
    /// _ModsApplied pointing at that settlement's copies. Afterwards:
    ///  - its entities point at its copies (ZXEntity._Params): set before each entity's update and when an entity joins,
    ///    so a zombie hitting its soldier sees that soldier's own armour;
    ///  - commands (training, building costs and times) are global objects: their _Params is switched with the economy
    ///    (Economy.Ensure), so orders, entity updates and the screen see the settlement's own values.
    /// Loading a save applies every settlement's mayors again from its saved mayor list.
    /// </summary>
    internal static class MayorParams
    {
        private sealed class Copies
        {
            public readonly List<ZXDefaultParams> All = new List<ZXDefaultParams>();
            public readonly Dictionary<ZXEntityDefaultParams, ZXEntityDefaultParams> Entities = new Dictionary<ZXEntityDefaultParams, ZXEntityDefaultParams>();
            public readonly Dictionary<ZXCommand, ZXCommandDefaultParams> Commands = new Dictionary<ZXCommand, ZXCommandDefaultParams>();
            public HashSet<ZXParameterModificator> Mods = new HashSet<ZXParameterModificator>();
        }

        private static readonly MethodInfo Clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly Dictionary<int, Copies> BySettlement = new Dictionary<int, Copies>();
        private static readonly Dictionary<ZXCommand, ZXCommandDefaultParams> OriginalCommandParams = new Dictionary<ZXCommand, ZXCommandDefaultParams>();
        private static int _commandsFor; // settlement whose command params are in the commands now (0 = the originals)

        /// <summary>The settlement whose mayor is being applied (Mayors.Decide); 0 = none.</summary>
        [ThreadStatic] public static int Target;

        public static void Reset()
        {
            RestoreCommands();
            BySettlement.Clear();
            OriginalCommandParams.Clear();
        }

        public static bool Any => BySettlement.Count > 0;

        public static int ModsCount(int s) => BySettlement.TryGetValue(s, out Copies c) ? c.Mods.Count : 0;

        private static Copies For(int s)
        {
            if (BySettlement.TryGetValue(s, out Copies c)) return c;
            c = new Copies();
            Dictionary<ZXCommandDefaultParams, ZXCommand> commandOf = new Dictionary<ZXCommandDefaultParams, ZXCommand>();
            foreach (ZXCommand cmd in ZXGame.get_Current().Commands)
            {
                if (cmd == null) continue;
                if (!OriginalCommandParams.ContainsKey(cmd)) OriginalCommandParams[cmd] = cmd.get_Params();
                ZXCommandDefaultParams p = OriginalCommandParams[cmd];
                if (p != null && !commandOf.ContainsKey(p)) commandOf[p] = cmd;
            }
            foreach (ZXDefaultParams original in ZXDefaultParams.get_All())
            {
                var copy = (ZXDefaultParams)Clone.Invoke(original, null);
                c.All.Add(copy);
                if (original is ZXEntityDefaultParams e) c.Entities[e] = (ZXEntityDefaultParams)copy;
                else if (original is ZXCommandDefaultParams cp && commandOf.TryGetValue(cp, out ZXCommand cmd)) c.Commands[cmd] = (ZXCommandDefaultParams)copy;
            }
            BySettlement[s] = c;
            Log.Info("MayorParams: settlement " + s + " has its own parameters now (" + c.All.Count + " objects, " + c.Commands.Count + " commands)");
            return c;
        }

        /// <summary>Apply stat bonuses to settlement <paramref name="s"/> only (simulation, the same on every PC).</summary>
        public static void Apply(int s, IEnumerable<ZXParameterModificator> mods)
        {
            List<ZXParameterModificator> list = mods?.ToList() ?? new List<ZXParameterModificator>();
            if (list.Count == 0) return;
            Copies c = For(s);
            List<ZXDefaultParams> all = ZXDefaultParams.get_All();
            HashSet<ZXParameterModificator> applied = ZXDefaultParams.get_ModsApplied();
            RestoreCommands(); // ApplyMods looks commands up by type; their own params objects are the originals' copies anyway
            try
            {
                ZXDefaultParams.set_All(c.All);
                ZXDefaultParams.set_ModsApplied(c.Mods);
                ZXDefaultParams.ApplyMods(list);
            }
            finally
            {
                ZXDefaultParams.set_All(all);
                ZXDefaultParams.set_ModsApplied(applied);
            }
            Log.Info("MayorParams: " + list.Count + " stat bonus(es) for settlement " + s + " only (" + c.Mods.Count + " in total)");
            foreach (ZXParameterModificator mod in list)
            {
                try
                {
                    // Proof in the log: the settlement's copy changed, the shared original did not.
                    int i = c.All.FindIndex(p => mod.Property.DeclaringType.IsInstanceOfType(p) && !Equals(mod.Property.GetValue(p), mod.Property.GetValue(all[c.All.IndexOf(p)])));
                    if (i >= 0)
                        Log.Info("MayorParams:   " + all[i].ID + "." + mod.Property.Name + ": settlement " + s + " " + mod.Property.GetValue(c.All[i])
                                 + ", others " + mod.Property.GetValue(all[i]));
                }
                catch { }
            }
            int pointed = 0;
            foreach (DXEntity e in DXGame.Current.Entities)
            {
                object before = (e as ZXEntity)?._Params;
                PointAtOwn(e);
                if (before != null && !ReferenceEquals(before, (e as ZXEntity)._Params)) pointed++;
            }
            if (pointed > 0) Log.Info("MayorParams:   " + pointed + " entities of settlement " + s + " use its own parameters");
            UseCommandsOf(Economy.Loaded);
        }

        /// <summary>An entity of a settlement with own parameters points at them.</summary>
        public static void PointAtOwn(DXEntity entity)
        {
            if (BySettlement.Count == 0 || !(entity is ZXEntity z) || z._Params == null) return;
            int s = Settlements.OwnerOf(z);
            if (s == 0 || !BySettlement.TryGetValue(s, out Copies c)) return;
            if (c.Entities.TryGetValue(z._Params, out ZXEntityDefaultParams own)) z._Params = own;
        }

        /// <summary>Economy.Ensure: commands use the loaded settlement's parameters.</summary>
        public static void UseCommandsOf(int s)
        {
            if (BySettlement.Count == 0 || s == _commandsFor) return;
            RestoreCommands();
            if (BySettlement.TryGetValue(s, out Copies c))
                foreach (var kv in c.Commands) kv.Key.set_Params(kv.Value);
            _commandsFor = s;
        }

        private static void RestoreCommands()
        {
            if (_commandsFor == 0) return;
            foreach (var kv in OriginalCommandParams) kv.Key.set_Params(kv.Value);
            _commandsFor = 0;
        }

        /// <summary>The mayor being applied goes to its settlement's own parameters (Mayors sets Target).</summary>
        [HarmonyPatch(typeof(ZXDefaultParams), nameof(ZXDefaultParams.ApplyMods))]
        private static class ApplyModsPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(IEnumerable<ZXParameterModificator> mods)
            {
                int s = Target;
                if (s <= 0 || !Settlements.Active) return true;
                Target = 0; // our own call below runs the original
                try { Apply(s, mods); }
                catch (Exception ex) { Log.Error("MayorParams: applying settlement " + s + "'s bonuses failed", ex); }
                finally { Target = s; }
                return false;
            }
        }
    }
}
