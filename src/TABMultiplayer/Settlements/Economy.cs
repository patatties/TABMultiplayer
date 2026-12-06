using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using DXVision;
using HarmonyLib;
using ZX;
using ZX.Commands;
using ZX.Entities;

namespace TABMultiplayer.Settlements
{
    /// <summary>
    /// Phase C step 3: an economy per settlement. The game keeps one colony in ZXLevelState (resources, reserved supplies,
    /// totals, production, gold, market prices). We keep a copy of those fields per settlement ("stores") and load the
    /// right one into the live object whenever the simulation works for a settlement: an entity's own update, a player's
    /// order, work queued for the next frame start. Code that works for no settlement (zombies, systems) sees whatever
    /// settlement was loaded last, the same on every PC.
    ///
    /// The screen must show the local player's settlement, which differs per PC. In deterministic mode the logic tick
    /// never overlaps drawing (UpdatePhysics waits for it inside SetCamera), so the live object holds the local player's
    /// settlement only in the UI phases (drawing and input between frames) and gets the simulation's settlement back
    /// before any simulation phase (frame start, SetCamera with logic and physics, frame finish).
    ///
    /// The totals (UpdateResourcesStats, every frame start) are computed once per settlement, with the other settlements'
    /// Player entities hidden (team None) for that moment.
    /// </summary>
    internal static class Economy
    {
        private static readonly string[] FieldNames =
        {
            "_Wood", "_Stone", "_Iron", "_Oil", "_Gold", "_Colonists", "_TotalResourcesStorage", "_ResourcesStorageUsed",
            "_TotalFood", "_TotalWorkers", "_TotalEnergy", "_FoodUsed", "_WorkersUsed", "_EnergyUsed", "_GoldGeneratedByCommandCenter",
            "_CommandCenterExtraFood", "_CommandCenterExtraEnergy", "_CommandCenterExtraWorkers",
            "_FoodReserved", "_WorkersReserved", "_EnergyReserved",
            "_WoodProductionReserved", "_StoneProductionReserved", "_IronProductionReserved", "_OilProductionReserved",
            "_NTurnsWithNegativeGold", "_NTurnsWithNegativeFood", "_ArmyGoldCost", "_ArmyFoodPenaltyCost", "_StructuresGoldCost",
            "_TotalGoldPerColonists", "_NMarkets", "_MaxGoldByExportingExcedents",
            "_MarketBaseBuyWoodPrice", "_MarketBaseBuyStonePrice", "_MarketBaseBuyIronPrice", "_MarketBaseBuyOilPrice",
            "_MarketBaseSellWoodPrice", "_MarketBaseSellStonePrice", "_MarketBaseSellIronPrice", "_MarketBaseSellOilPrice",
            "_MarketBuyFactorBase", "_MarketBuyFactorPerExtraMarket", "_MarketSellFactorBase", "_MarketSellFactorPerExtraMarket",
            "_WoodProduction", "_GoldProduction", "_IronProduction", "_StoneProduction", "_OilProduction", "_MaxColonists",
            // Phase C step 5: research (and every other "only once" command) of the level, per settlement.
            "_OnlyOneExecutedCommandsFinished",
            // Phase C step 8: mayors (chosen ones, a choice in progress, portraits used, free buildings they gave).
            "_MayorStates", "_ChoosingMayor", "_IDImagesUsedByMayors", "_BonusEntityTemplates",
        };

        private static FieldInfo[] _fields;
        private static Action<ZXLevelState, ZXLevelState> _copy; // (destination, source)
        private static ZXLevelState[] _stores;                     // index = settlement (0 unused)
        private static ZXLevelState _live;
        private static int _loaded;                                // settlement whose values are in the live object
        private static int _simLoaded;                             // ... for the simulation, while the UI phase shows ours
        private static bool _ui;
        private static readonly object Gate = new object();
        private static Dictionary<int, Dictionary<string, string>> _fromSidecar;

        public static bool Ready => _stores != null && _live != null;

        /// <summary>The settlement whose values are in the live object now (restore it with Ensure after a temporary switch).</summary>
        public static int Loaded { get { lock (Gate) return _loaded; } }

        private static void Build()
        {
            if (_copy != null) return;
            var fields = new List<FieldInfo>();
            foreach (string name in FieldNames)
            {
                FieldInfo f = AccessTools.Field(typeof(ZXLevelState), name);
                if (f == null || f.IsStatic) { Log.Error("Economy: ZXLevelState." + name + " not found"); continue; }
                fields.Add(f);
            }
            _fields = fields.ToArray();
            ParameterExpression dst = Expression.Parameter(typeof(ZXLevelState), "dst"), src = Expression.Parameter(typeof(ZXLevelState), "src");
            Expression body = Expression.Block(_fields.Select(f => (Expression)Expression.Assign(Expression.Field(dst, f), Expression.Field(src, f))));
            _copy = Expression.Lambda<Action<ZXLevelState, ZXLevelState>>(body, dst, src).Compile();
        }

        /// <summary>New session game: forget the previous level's stores.</summary>
        public static void Reset()
        {
            lock (Gate)
            {
                _stores = null;
                _live = null;
                _loaded = 0;
                _ui = false;
                _fromSidecar = null;
                _researchFromSidecar = null;
                _mayorsFromSidecar = null;
                _ownCc = null; _ownCcSettlement = 0; _uiCc = default;
            }
        }

        /// <summary>
        /// Frame start (simulation phase, the same moment on every PC): the first time with a new level, every settlement
        /// starts with the level's own values (each settlement gets the start resources), or with the save's sidecar values.
        /// </summary>
        public static void CheckLevel()
        {
            if (!Settlements.Active) return;
            ZXLevelState live = ZXLevelState.get_Current();
            if (live == null || ReferenceEquals(live, _live)) return;
            Build();
            lock (Gate)
            {
                _stores = new ZXLevelState[Settlements.Count + 1];
                for (int s = 1; s <= Settlements.Count; s++)
                {
                    _stores[s] = (ZXLevelState)FormatterServices.GetUninitializedObject(typeof(ZXLevelState));
                    _copy(_stores[s], live);
                    // Own research book: settlement 1 keeps the level's own dictionary, the others start from a copy of it.
                    if (s > 1) _stores[s]._OnlyOneExecutedCommandsFinished = new Dictionary<int, int>(live._OnlyOneExecutedCommandsFinished ?? new Dictionary<int, int>());
                    if (s > 1)
                    {
                        _stores[s]._MayorStates = new List<ZXLevelState.MayorState>(live._MayorStates ?? new List<ZXLevelState.MayorState>());
                        _stores[s]._IDImagesUsedByMayors = new List<ulong>(live._IDImagesUsedByMayors ?? new List<ulong>());
                        _stores[s]._BonusEntityTemplates = new Dictionary<ulong, int>(live._BonusEntityTemplates ?? new Dictionary<ulong, int>());
                    }
                    if (_mayorsFromSidecar != null) ApplyMayors(_stores[s], s);
                    if (_fromSidecar != null && _fromSidecar.TryGetValue(s, out var values)) Apply(_stores[s], values);
                    if (_researchFromSidecar != null)
                    {
                        Dictionary<int, int> book = _stores[s]._OnlyOneExecutedCommandsFinished ?? new Dictionary<int, int>();
                        book.Clear(); // a settlement game's save always lists every settlement's research
                        if (_researchFromSidecar.TryGetValue(s, out var done)) foreach (var kv in done) book[kv.Key] = kv.Value;
                        _stores[s]._OnlyOneExecutedCommandsFinished = book;
                    }
                    if (_fromSidecar == null && Determinism.DeterminismTest.CurrentConfig?.TestRich == true)
                    {
                        _stores[s]._Gold = 5000; _stores[s]._Wood = 400; _stores[s]._Stone = 300; _stores[s]._Iron = 150;
                    }
                    string testResearch = Determinism.DeterminismTest.CurrentConfig?.TestResearchSettlement2 ?? "";
                    if (_fromSidecar == null && s == 2 && testResearch.Length > 0)
                    {
                        foreach (string name in testResearch.Split(',').Select(n => n.Trim()))
                        {
                            ZXCommand cmd = ZXGame.get_Current().Commands.FirstOrDefault(c => c != null && c.GetType().Name == name);
                            if (cmd == null) { Log.Error("Economy: test research " + name + " not found"); continue; }
                            _stores[s]._OnlyOneExecutedCommandsFinished[cmd.ID] = 1;
                            Log.Info("Economy: test research " + name + " (" + cmd.ID + ") done for settlement 2 only");
                        }
                    }
                }
                _live = live;
                _loaded = 1;
                _simLoaded = 1;
                _ui = false;
                _copy(live, _stores[1]);
                MayorParams.UseCommandsOf(1);
            }
            Log.Info("Economy: " + Settlements.Count + " settlements" + (_fromSidecar != null ? " (from the save)" : "") + ": " + Describe());
            if (_mayorsFromSidecar == null) return;
            // A loaded settlement game: every settlement's mayors' stat bonuses again, on its own parameters only. The game's
            // own load already applied the mayors of the settlement that happened to be loaded when it saved, to the shared
            // parameters: back to the defaults first.
            ZXDefaultParams.ResetAllToDefaultValues();
            for (int s = 1; s < _stores.Length; s++)
                foreach (ZXLevelState.MayorState m in _stores[s]._MayorStates ?? new List<ZXLevelState.MayorState>())
                {
                    try { if (ZXMayor.All.TryGetValue(m.ID, out ZXMayor mayor)) MayorParams.Apply(s, mayor.Mods); }
                    catch (Exception ex) { Log.Error("Economy: mayor " + m.ID + " of settlement " + s + " could not be applied again", ex); }
                }
        }

        /// <summary>Load settlement <paramref name="s"/>'s values into the live object (no-op when it is loaded).</summary>
        public static void Ensure(int s)
        {
            if (s > 0) EnergyGrids.Use(s); // the energy map goes with the economy
            if (s <= 0 || _stores == null || s >= _stores.Length) return;
            lock (Gate)
            {
                if (s == _loaded || _live == null) return;
                _copy(_stores[_loaded], _live);
                _copy(_live, _stores[s]);
                _loaded = s;
                MayorParams.UseCommandsOf(s);
            }
        }

        private static void EnterUi()
        {
            if (!Ready || _ui) return;
            if (Determinism.DeterministicClock.LogicOverlapping) return; // a tick runs next to this frame: the live values are the simulation's
            int own = Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            if (own == 0) return;
            lock (Gate)
            {
                _simLoaded = _loaded;
                _ui = true;
            }
            Ensure(own);
            _uiCc = UseOwnCommandCenter(own);
        }

        private static void EnterSim()
        {
            if (!Ready || !_ui) return;
            int back;
            lock (Gate)
            {
                _ui = false;
                back = _simLoaded;
            }
            BackToSimCommandCenter(_uiCc);
            _uiCc = default;
            Ensure(back);
        }

        // ---------------- the game's one "current" Command Center ----------------

        /// <summary>
        /// The game knows one Command Center of "the" player (ZXSystem_GameLevel._CurrentCommandCenter: the first one at
        /// level start, so on a new map either settlement's). The command panel shows the build categories only when the
        /// selection IS that Command Center, the Command Center button and hotkey select it, and the placement check measures
        /// from it. So for the player of the other settlement the build menu fell apart (the categories vanished on mouse
        /// over; user 2026-12-02 for the host, 2026-12-04 for player 2: "after opening and cancelling the mayor it worked
        /// again"). In the UI phases (drawing, local input, the HUD updates) it is the local player's own Command Center;
        /// the simulation (zombies, colonists, energy) keeps the game's, the same on every PC. Never next to a running tick.
        /// </summary>
        private struct CcSwap { public CommandCenter Sim, Own; public bool Done; }
        private static CcSwap _uiCc;
        private static readonly AccessTools.FieldRef<ZXSystem_GameLevel, CommandCenter> LevelCc =
            AccessTools.FieldRefAccess<ZXSystem_GameLevel, CommandCenter>("_CurrentCommandCenter");
        private static CommandCenter _ownCc;
        private static int _ownCcSettlement;

        private static CcSwap UseOwnCommandCenter(int own)
        {
            if (Determinism.DeterministicClock.LogicOverlapping) return default;
            try
            {
                ZXSystem_GameLevel level = ZXSystem_GameLevel.get_Current();
                if (level == null) return default;
                CommandCenter mine = OwnCommandCenter(own);
                CommandCenter sim = LevelCc(level);
                if (mine == null || sim == null || ReferenceEquals(mine, sim)) return default;
                LevelCc(level) = mine;
                return new CcSwap { Sim = sim, Own = mine, Done = true };
            }
            catch (Exception ex) { Log.Error("Economy: own Command Center for the UI failed", ex); return default; }
        }

        private static void BackToSimCommandCenter(CcSwap swap)
        {
            if (!swap.Done) return;
            try
            {
                ZXSystem_GameLevel level = ZXSystem_GameLevel.get_Current();
                // Only if it is still ours: the game may have set a new one meanwhile (a level load); that one stays.
                if (level != null && ReferenceEquals(LevelCc(level), swap.Own)) LevelCc(level) = swap.Sim;
            }
            catch (Exception ex) { Log.Error("Economy: the game's Command Center back failed", ex); }
        }

        /// <summary>The settlement's own standing Command Center (the lowest ID: its first one), cached while it stands.</summary>
        private static CommandCenter OwnCommandCenter(int own)
        {
            CommandCenter c = _ownCc;
            if (c != null && !c.Disposed && _ownCcSettlement == own && Settlements.OwnerOf(c) == own) return c;
            c = null;
            HashSet<DXEntity> ccs = DXGame.Current?.EntitiesOfTypeSet<CommandCenter>();
            if (ccs != null)
                foreach (DXEntity e in ccs)
                    if (e is CommandCenter cc && !cc.Disposed && Settlements.OwnerOf(cc) == own && (c == null || cc.ID < c.ID)) c = cc;
            _ownCc = c;
            _ownCcSettlement = own;
            return c;
        }

        /// <summary>The settlement's current values (the live object when it is loaded there).</summary>
        private static ZXLevelState Current(int s)
        {
            lock (Gate)
            {
                if (s == _loaded) _copy(_stores[s], _live);
                return _stores[s];
            }
        }

        public static int Value(int s, string field)
        {
            if (!Ready || s < 1 || s >= _stores.Length) return 0;
            FieldInfo f = _fields.FirstOrDefault(x => x.Name == field);
            object v = f?.GetValue(Current(s));
            return v is int i ? i : v is float fl ? (int)fl : 0;
        }

        // ---------------- live desync correction (Net.LiveFix) ----------------

        private static FieldInfo[] _numberFields;

        /// <summary>The economy fields that are plain numbers (int, float, bool), in FieldNames order: the same on every PC.</summary>
        private static FieldInfo[] NumberFields()
        {
            if (_numberFields != null) return _numberFields;
            var list = new List<FieldInfo>();
            foreach (string name in FieldNames)
            {
                FieldInfo f = AccessTools.Field(typeof(ZXLevelState), name);
                if (f == null || f.IsStatic) continue;
                if (f.FieldType == typeof(int) || f.FieldType == typeof(float) || f.FieldType == typeof(bool)) list.Add(f);
            }
            return _numberFields = list.ToArray();
        }

        private static int Bits(FieldInfo f, object o)
        {
            object v = f.GetValue(o);
            if (v is int i) return i;
            if (v is float fl) return BitConverter.ToInt32(BitConverter.GetBytes(fl), 0);
            return v is bool b && b ? 1 : 0;
        }

        private static object FromBits(FieldInfo f, int bits)
        {
            if (f.FieldType == typeof(int)) return bits;
            if (f.FieldType == typeof(float)) return BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);
            return bits != 0;
        }

        /// <summary>
        /// Every settlement's plain economy numbers (resources, totals, production, reserved, market), or the one colony's when
        /// there are no settlements: [settlements, fields, values...]. Logic thread at a tick's end, or between ticks.
        /// </summary>
        public static int[] LiveFixCapture()
        {
            FieldInfo[] fs = NumberFields();
            var v = new List<int>();
            if (Ready)
            {
                int n = _stores.Length - 1;
                v.Add(n); v.Add(fs.Length);
                for (int s = 1; s <= n; s++)
                {
                    ZXLevelState st = Current(s);
                    foreach (FieldInfo f in fs) v.Add(Bits(f, st));
                }
            }
            else
            {
                ZXLevelState live = ZXLevelState.get_Current();
                if (live == null) return new[] { 0, fs.Length };
                v.Add(1); v.Add(fs.Length);
                foreach (FieldInfo f in fs) v.Add(Bits(f, live));
            }
            return v.ToArray();
        }

        /// <summary>
        /// Sets the values of <see cref="LiveFixCapture"/> (main thread, between two ticks, not in a UI phase). Returns what
        /// changed, or null when the layout differs (another number of settlements): that cannot be corrected.
        /// </summary>
        public static string LiveFixApply(int[] v, out int changed)
        {
            changed = 0;
            FieldInfo[] fs = NumberFields();
            if (v.Length < 2 || v[1] != fs.Length) return null;
            int n = v[0];
            var names = new List<string>();
            if (Ready)
            {
                lock (Gate)
                {
                    if (_ui || n != _stores.Length - 1 || v.Length != 2 + n * fs.Length) return null;
                    for (int s = 1; s <= n; s++)
                    {
                        ZXLevelState st = Current(s);
                        for (int i = 0; i < fs.Length; i++)
                        {
                            int want = v[2 + (s - 1) * fs.Length + i];
                            if (Bits(fs[i], st) == want) continue;
                            object value = FromBits(fs[i], want);
                            fs[i].SetValue(st, value);
                            if (s == _loaded) fs[i].SetValue(_live, value);
                            changed++;
                            if (names.Count < 12) names.Add("s" + s + " " + fs[i].Name + "=" + value);
                        }
                    }
                }
            }
            else
            {
                ZXLevelState live = ZXLevelState.get_Current();
                if (live == null || n != 1 || v.Length != 2 + fs.Length) return n == 0 ? "" : null;
                for (int i = 0; i < fs.Length; i++)
                {
                    if (Bits(fs[i], live) == v[2 + i]) continue;
                    object value = FromBits(fs[i], v[2 + i]);
                    fs[i].SetValue(live, value);
                    changed++;
                    if (names.Count < 12) names.Add(fs[i].Name + "=" + value);
                }
            }
            return string.Join(", ", names);
        }

        /// <summary>The economy state the live correction cannot copy (mayors, research and other "only once" commands), as one hash.</summary>
        public static ulong LiveFixRestHash()
        {
            ulong h = 14695981039346656037UL;
            if (!Ready) return h;
            for (int s = 1; s < _stores.Length; s++)
            {
                ZXLevelState st = Current(s);
                int[] vals = { MayorParams.ModsCount(s), st._MayorStates?.Count ?? 0, st._ChoosingMayor ? 1 : 0 };
                foreach (int x in vals) { h ^= (uint)x; h *= 1099511628211UL; }
                Dictionary<int, int> book = st._OnlyOneExecutedCommandsFinished;
                int sum = 0, count = 0;
                if (book != null) lock (typeof(ZXLevelState)) { count = book.Count; foreach (var kv in book) sum += kv.Key * 31 + kv.Value; }
                h ^= (uint)count; h *= 1099511628211UL;
                h ^= (uint)sum; h *= 1099511628211UL;
            }
            return h;
        }

        /// <summary>Stored resources of every settlement, for the state hash (logic thread, end of a tick).</summary>
        public static IEnumerable<int> HashValues()
        {
            if (!Ready) yield break;
            for (int s = 1; s < _stores.Length; s++)
            {
                ZXLevelState st = Current(s);
                yield return st._Wood; yield return st._Stone; yield return st._Iron; yield return st._Oil; yield return st._Gold;
                yield return st._ChoosingMayor ? 1 : 0;
                yield return MayorParams.ModsCount(s);
                yield return st._MayorStates?.Count ?? 0;
                yield return st._ChoosingMayor ? 1 : 0;
                Dictionary<int, int> book = st._OnlyOneExecutedCommandsFinished;
                if (book == null) continue;
                yield return book.Count;
                int sum = 0;
                lock (typeof(ZXLevelState)) foreach (var kv in book) sum += kv.Key * 31 + kv.Value;
                yield return sum;
            }
        }

        public static string Describe()
        {
            if (!Ready) return "";
            var sb = new StringBuilder();
            for (int s = 1; s < _stores.Length; s++)
            {
                ZXLevelState st = Current(s);
                sb.Append(s > 1 ? " | " : "").Append("s").Append(s).Append(": wood ").Append(st._Wood).Append(" stone ").Append(st._Stone)
                  .Append(" iron ").Append(st._Iron).Append(" oil ").Append(st._Oil).Append(" gold ").Append(st._Gold)
                  .Append(" colonists ").Append(st._Colonists).Append(" food ").Append(st._FoodUsed).Append('/').Append(st._TotalFood)
                  .Append(" workers ").Append(st._WorkersUsed).Append('/').Append(st._TotalWorkers)
                  .Append(" energy ").Append(st._EnergyUsed).Append('/').Append(st._TotalEnergy)
                  .Append(" research ").Append(st._OnlyOneExecutedCommandsFinished?.Count ?? 0);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Test (TestResearchSettlement2): can each settlement's Command Center see the build commands that need that
        /// research? Logic thread, end of a tick; read only.
        /// </summary>
        public static void LogResearchCheck()
        {
            if (!Ready || (Determinism.DeterminismTest.CurrentConfig?.TestResearchSettlement2 ?? "").Length == 0) return;
            int before;
            lock (Gate) before = _loaded;
            var sb = new StringBuilder("Research check:");
            try
            {
                for (int s = 1; s < _stores.Length; s++)
                {
                    Ensure(s);
                    ZXEntity cc = DXGame.Current.EntitiesOfType(typeof(CommandCenter)).OfType<ZXEntity>().FirstOrDefault(e => Settlements.OwnerOf(e) == s);
                    if (cc == null) { sb.Append(" s").Append(s).Append(": no Command Center;"); continue; }
                    List<ZXCommand> builds = cc.get_CCommandable()?.AvailableCommands?.Where(c => c is Build).ToList() ?? new List<ZXCommand>();
                    sb.Append(" s").Append(s).Append(": visible ").Append(builds.Count(c => c.IsVisibleFor(cc))).Append(" of ").Append(builds.Count)
                      .Append(" (Farm ").Append(builds.Any(c => c.GetName(cc) == "Farm" && c.IsVisibleFor(cc)) ? "yes" : "no").Append(");");
                }
            }
            catch (Exception ex) { Log.Error("Economy: research check failed", ex); }
            finally { Ensure(before); }
            Log.Info(sb.ToString());
        }

        // ---------------- sidecar ----------------

        public static void WriteSidecar(StringBuilder sb)
        {
            if (!Ready) return;
            for (int s = 1; s < _stores.Length; s++)
            {
                ZXLevelState st = Current(s);
                foreach (var kv in (st._OnlyOneExecutedCommandsFinished ?? new Dictionary<int, int>()).OrderBy(k => k.Key))
                    sb.Append("research ").Append(s).Append(' ').Append(kv.Key.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(kv.Value.ToString(CultureInfo.InvariantCulture)).AppendLine();
                foreach (ZXLevelState.MayorState m in st._MayorStates ?? new List<ZXLevelState.MayorState>())
                    sb.Append("mayor ").Append(s).Append(' ').Append((m.ID ?? "").Replace(' ', '~')).Append(' ').Append(m.Day.ToString(CultureInfo.InvariantCulture)).AppendLine();
                foreach (ulong id in st._IDImagesUsedByMayors ?? new List<ulong>())
                    sb.Append("mayorimg ").Append(s).Append(' ').Append(id.ToString(CultureInfo.InvariantCulture)).Append(" 0").AppendLine();
                foreach (var kv in (st._BonusEntityTemplates ?? new Dictionary<ulong, int>()).OrderBy(k => k.Key))
                    sb.Append("bonus ").Append(s).Append(' ').Append(kv.Key.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(kv.Value.ToString(CultureInfo.InvariantCulture)).AppendLine();
                foreach (FieldInfo f in _fields.Where(x => x.FieldType.IsPrimitive))
                    sb.Append("econ ").Append(s).Append(' ').Append(f.Name).Append(' ')
                      .Append(Convert.ToString(f.GetValue(st), CultureInfo.InvariantCulture)).AppendLine();
            }
        }

        public static void ReadSidecarLine(string[] f)
        {
            if (f.Length != 4 || !int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)) return;
            lock (Gate)
            {
                if (_fromSidecar == null) _fromSidecar = new Dictionary<int, Dictionary<string, string>>();
                if (!_fromSidecar.TryGetValue(s, out var values)) _fromSidecar[s] = values = new Dictionary<string, string>();
                values[f[2]] = f[3];
            }
        }

        private static Dictionary<int, Dictionary<int, int>> _researchFromSidecar;

        /// <summary>"mayor s id day", "mayorimg s imageId 0", "bonus s templateId count" lines, per settlement.</summary>
        private static Dictionary<int, List<string[]>> _mayorsFromSidecar;

        public static void ReadMayorLine(string[] f)
        {
            if (f.Length != 4 || !int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)) return;
            lock (Gate)
            {
                if (_mayorsFromSidecar == null) _mayorsFromSidecar = new Dictionary<int, List<string[]>>();
                if (!_mayorsFromSidecar.TryGetValue(s, out var lines)) _mayorsFromSidecar[s] = lines = new List<string[]>();
                lines.Add(f);
            }
        }

        /// <summary>A settlement game's save lists every settlement's mayors, portraits used and free buildings.</summary>
        private static void ApplyMayors(ZXLevelState target, int s)
        {
            var mayors = new List<ZXLevelState.MayorState>();
            var images = new List<ulong>();
            var bonus = new Dictionary<ulong, int>();
            if (_mayorsFromSidecar.TryGetValue(s, out var lines))
            {
                foreach (string[] f in lines)
                {
                    try
                    {
                        if (f[0] == "mayor") mayors.Add(new ZXLevelState.MayorState { ID = f[2].Replace('~', ' '), Day = int.Parse(f[3], CultureInfo.InvariantCulture) });
                        else if (f[0] == "mayorimg") images.Add(ulong.Parse(f[2], CultureInfo.InvariantCulture));
                        else if (f[0] == "bonus") bonus[ulong.Parse(f[2], CultureInfo.InvariantCulture)] = int.Parse(f[3], CultureInfo.InvariantCulture);
                    }
                    catch (Exception ex) { Log.Error("Economy: bad sidecar line " + string.Join(" ", f), ex); }
                }
            }
            target._MayorStates = mayors;
            target._IDImagesUsedByMayors = images;
            target._BonusEntityTemplates = bonus;
        }

        /// <summary>"research settlement commandId count"</summary>
        public static void ReadResearchLine(string[] f)
        {
            if (f.Length != 4 || !int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)
                || !int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)
                || !int.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count)) return;
            lock (Gate)
            {
                if (_researchFromSidecar == null) _researchFromSidecar = new Dictionary<int, Dictionary<int, int>>();
                if (!_researchFromSidecar.TryGetValue(s, out var book)) _researchFromSidecar[s] = book = new Dictionary<int, int>();
                book[id] = count;
            }
        }

        private static void Apply(ZXLevelState target, Dictionary<string, string> values)
        {
            foreach (FieldInfo f in _fields.Where(x => x.FieldType.IsPrimitive))
            {
                if (!values.TryGetValue(f.Name, out string text)) continue;
                try { f.SetValue(target, Convert.ChangeType(text, f.FieldType, CultureInfo.InvariantCulture)); }
                catch (Exception ex) { Log.Error("Economy: bad sidecar value " + f.Name + "=" + text, ex); }
            }
        }

        // ---------------- totals per settlement ----------------

        [ThreadStatic] private static bool _inStats;

        [HarmonyPatch(typeof(ZXLevelState), nameof(ZXLevelState.UpdateResourcesStats))]
        private static class StatsPatch
        {
            [HarmonyPrefix]
            private static bool Prefix(ZXLevelState __instance)
            {
                if (_inStats || !Settlements.Active || !Ready || !ReferenceEquals(__instance, _live)) return true;
                _inStats = true;
                int before = _loaded;
                try
                {
                    // Only the entity types UpdateResourcesStats reads (its loops: Building, Human, DeffensiveMachine; the
                    // team check is the only thing hidden). It used to scan every entity of the level (75k on a late
                    // co-op save, 2026-12-06: ~13% of the main thread and the logic task, at every frame and tick end).
                    List<ZXEntity> players = _statsPlayers ?? (_statsPlayers = new List<ZXEntity>(1024));
                    players.Clear();
                    AddPlayers<Building>(players);
                    AddPlayers<Human>(players);
                    AddPlayers<DeffensiveMachine>(players);
                    if (_statsOwners == null || _statsOwners.Length < players.Count) _statsOwners = new int[players.Count + 256];
                    int[] owners = _statsOwners;
                    Settlements.OwnersOf(players, owners);
                    for (int s = 1; s <= Settlements.Count; s++)
                    {
                        Ensure(s);
                        for (int i = 0; i < players.Count; i++) if (owners[i] != 0 && owners[i] != s) players[i]._Team = ZXTeamType.None;
                        try { __instance.UpdateResourcesStats(); }
                        finally { for (int i = 0; i < players.Count; i++) players[i]._Team = ZXTeamType.Player; }
                    }
                }
                catch (Exception ex) { Log.Error("Economy: totals per settlement failed", ex); }
                finally
                {
                    Ensure(before);
                    _inStats = false;
                    _statsPlayers?.Clear(); // no references kept to a level's entities
                }
                return false;
            }

            private static void AddPlayers<T>(List<ZXEntity> into) where T : ZXEntity
            {
                foreach (T e in DXGame.Current.EntitiesOfType<T>())
                    if (e != null && !e.Disposed && e._Team == ZXTeamType.Player) into.Add(e);
            }
        }

        // Per thread: the totals run on the main thread (the game's per-frame call) and on the logic task (tick end).
        [ThreadStatic] private static List<ZXEntity> _statsPlayers;
        [ThreadStatic] private static int[] _statsOwners;

        /// <summary>
        /// Phase C step 4: not enough energy switches off a settlement's own biggest consumers, judged by its own energy
        /// (the game does this once for the colony: SystemForBuildings.UpdateBuildings, every 20 ticks).
        /// </summary>
        [HarmonyPatch(typeof(SystemForBuildings), nameof(SystemForBuildings.UpdateBuildings))]
        private static class EnergyShortagePatch
        {
            [HarmonyPrefix]
            private static bool Prefix()
            {
                if (!Settlements.Active || !Ready || ZXLevelState.get_Current() == null) return true;
                int before;
                lock (Gate) before = _loaded;
                try
                {
                    List<Building> consumers = DXGame.Current.EntitiesOfType<Building>()
                        .Where(b => b.get_Params().DisableWithoutEnergy)
                        .OrderByDescending(b => b.get_Params().EnergyNeeded).ToList();
                    for (int s = 1; s <= Settlements.Count; s++)
                    {
                        Ensure(s);
                        int remaining = ZXLevelState.get_Current().get_RemainingEnergy();
                        foreach (Building b in consumers)
                        {
                            if (Settlements.OwnerOf(b) != s) continue;
                            b.DisabledByNoEnoughEnergy = remaining < 0;
                            if (remaining < 0) remaining += b.get_Params().EnergyNeeded;
                            b.CheckIfIsEnabled();
                        }
                    }
                }
                catch (Exception ex) { Log.Error("Economy: energy per settlement failed", ex); }
                finally { Ensure(before); }
                return false;
            }
        }

        // ---------------- UI and simulation phases ----------------

        [HarmonyPatch(typeof(DXGame), nameof(DXGame.OnRender))]
        private static class OnRenderPatch
        {
            [HarmonyPrefix] private static void Prefix() => EnterSim();
            [HarmonyFinalizer] private static void Finalizer() => EnterUi();
        }

        [HarmonyPatch(typeof(DXGame), "RenderFrame")]
        private static class RenderFramePatch
        {
            [HarmonyPrefix] private static void Prefix() => EnterUi();
            [HarmonyFinalizer] private static void Finalizer() => EnterSim();
        }

        [HarmonyPatch(typeof(DXGame), "SetCamera")]
        private static class SetCameraPatch
        {
            [HarmonyPrefix] private static void Prefix() => EnterSim();
            [HarmonyFinalizer] private static void Finalizer() { if (!Determinism.DeterministicClock.LogicOverlapping) EnterUi(); } // not next to a running tick
        }

        /// <summary>
        /// HUD updates that run inside a simulation phase (ZXSystem_GameLevel.OnStartFrame runs in SetCamera, before the
        /// logic tick starts): the resource bar, the command buttons (can we pay?) and the entity panel show our own
        /// settlement; the simulation's settlement is loaded back right after.
        /// </summary>
        [HarmonyPatch]
        private static class UiMethodsPatch
        {
            // 2026-12-06 (user, co-op as player 2: "enough resources for a market, but it would not let me select it; sometimes
            // it said not enough resources", flickering like the repair-all button): three more UI evaluations ran in
            // SetCamera before the tick with the simulation's settlement loaded (the last one the tick worked for):
            //  - ZXGame.OnStartFrame (ZXGame.cs r.1817): the hover tooltips. A build button's tooltip runs Build.IsEnabledFor
            //    (can we pay, colonists needed per own market, OwnCounts) and showed the other settlement's verdict;
            //  - ZXSystem_GameLevel.ShouldRefreshCommandsUi (r.5345): the command panel refresh compared the other
            //    settlement's resources and research with the own values cached by UpdateCommands, so the panel was
            //    refreshed at odd moments and not when the own resources changed;
            //  - ZXSystem_GameLevel.GetStructuresToRepairButtonState (r.1615, called r.2462): the repair-all button.
            // All three are display only. Never next to a running tick (EnterUiCall refuses then: keep the old state).
            private static IEnumerable<MethodBase> TargetMethods() =>
                new[] { "UpdateResourcesInfo", "UpdateCommands", "UpdateEntityInfo", "ShouldRefreshCommandsUi", "GetStructuresToRepairButtonState" }
                    .Select(n => (MethodBase)AccessTools.Method(typeof(ZXSystem_GameLevel), n))
                    .Concat(new[] { (MethodBase)AccessTools.Method(typeof(ZXGame), "OnStartFrame") })
                    .Where(m => m != null);

            [HarmonyPrefix]
            private static void Prefix(out (int economy, CcSwap cc) __state) => __state = EnterUiCall();

            [HarmonyFinalizer]
            private static void Finalizer((int economy, CcSwap cc) __state) => LeaveUiCall(__state);
        }

        /// <summary>
        /// One UI call inside a simulation phase: the local player's settlement (economy, energy grid, Command Center) for
        /// that call only, the simulation's back right after. Main thread, between two ticks: never next to a running tick.
        /// </summary>
        private static (int economy, CcSwap cc) EnterUiCall()
        {
            if (!Ready || _ui) return default;
            if (Determinism.DeterministicClock.LogicOverlapping || Determinism.DeterministicClock.PendingFrame) return default;
            int own = Settlements.SettlementOfPlayer(Net.Lockstep.LocalPlayer);
            if (own == 0) return default;
            int loaded;
            lock (Gate) loaded = _loaded;
            Ensure(own);
            return (loaded, UseOwnCommandCenter(own));
        }

        private static void LeaveUiCall((int economy, CcSwap cc) state)
        {
            BackToSimCommandCenter(state.cc);
            if (state.economy > 0) Ensure(state.economy);
        }

        /// <summary>
        /// The building placement cursor (user, 2026-12-05: the host could not build in his own powered area, "no energy
        /// there"; player 2 could). The game re-checks the cursor every frame in ZXSystem_GameLevel.OnStartFrame, which
        /// runs inside SetCamera, a simulation phase: OCellAreaCursor.Show -> UpdateEntity -> ZXEntity.CanBeBuiltAtCell
        /// (can we pay? reachable from the Command Center?) and Structure.CanBePlacedAtSubCell per cell (the energy map:
        /// SysMiniMapUpdater.HasCellEnergy, "ReasonNoEnergy"). The click sends the order only when that cursor is valid.
        /// There the simulation's settlement was loaded: the one of the last player entity the tick updated
        /// (Settlements.UpdateEntityPatch does not switch back), in practice settlement 2. So settlement 1's cursor read
        /// settlement 2's grid and refused its own powered cells. Now the cursor is evaluated with the local player's own
        /// economy, energy grid and Command Center, like the HUD updates above. The order is checked again in the tick, for
        /// the ordering player's settlement (Settlements.Context).
        /// </summary>
        [HarmonyPatch(typeof(ZX.GUI.OCellAreaCursor), nameof(ZX.GUI.OCellAreaCursor.UpdateEntity))]
        private static class CursorPatch
        {
            [HarmonyPrefix]
            private static void Prefix(out (int economy, CcSwap cc) __state)
            {
                __state = CursorWithOwnSettlement ? EnterUiCall() : default;
                if (!Ready) return;
                CursorChecks++;
                CursorGrid = EnergyGrids.Current;
                try { CursorCcOwner = Settlements.OwnerOf(ZXSystem_GameLevel.get_Current()?._CurrentCommandCenter); }
                catch { CursorCcOwner = -1; }
            }

            [HarmonyFinalizer]
            private static void Finalizer(ZX.GUI.OCellAreaCursor __instance, (int economy, CcSwap cc) __state)
            {
                LeaveUiCall(__state);
                if (!Ready) return;
                CursorValid = __instance._IsValid;
                CursorMessage = ZXEntity.MessageForCannotBuildInCurrentCell;
            }
        }

        /// <summary>
        /// Test diagnostics (UiTest): cursor evaluations; the energy grid and Command Center owner during the last one, and
        /// its result (valid, the game's message).
        /// </summary>
        internal static long CursorChecks;
        internal static int CursorGrid, CursorCcOwner;
        internal static bool CursorValid;
        internal static string CursorMessage;

        /// <summary>ini TestOldCursorContext=true turns the cursor's own settlement off (to see the old behaviour in a test).</summary>
        public static bool CursorWithOwnSettlement = true;

        /// <summary>
        /// Frame start: first the simulation part (owners, the boundary's orders: DeterministicClock's prefix), then the
        /// game handles the local mouse and keys (UI: a build button must see our own resources).
        /// </summary>
        [HarmonyPatch(typeof(DXGame), "StartFrame")]
        private static class StartFramePatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.First)] private static void Prefix() => EnterSim();
        }

        [HarmonyPatch(typeof(DXGame), "StartFrame")]
        private static class StartFrameInputPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.Last)] private static void Prefix() => EnterUi();
        }

        /// <summary>The start-frame and finish-frame queues are simulation (a Build order adds its building there).</summary>
        [HarmonyPatch(typeof(DXGame), "ExecutePostMethods")]
        private static class PostMethodsPatch
        {
            [HarmonyPrefix] private static void Prefix() => EnterSim();
        }

        [HarmonyPatch(typeof(DXGame), "FinishFrame")]
        private static class FinishFramePatch
        {
            [HarmonyPrefix] private static void Prefix() => EnterSim();
        }

        /// <summary>
        /// Local mouse and keys: always with our own settlement. FinishFrame ends with a second ProcessInputEvents, after
        /// its prefix (above) loaded the simulation's settlement; a hover over the build menu there re-checked the
        /// buttons against the last simulated settlement (friend game 2026-12-02: the host's build categories vanished
        /// on mouse over, player 2's did not, as settlement 2 is usually the last one simulated).
        /// </summary>
        /// <summary>ini TestOldInputContext=true turns this off (to see the old behaviour in a test).</summary>
        public static bool InputWithOwnSettlement = true;

        [HarmonyPatch(typeof(DXGame), nameof(DXGame.ProcessInputEvents))]
        private static class InputEventsPatch
        {
            [HarmonyPrefix]
            private static void Prefix(out bool __state)
            {
                __state = InputWithOwnSettlement && !_ui && !Determinism.DeterministicClock.LogicOverlapping;
                if (__state) EnterUi();
            }

            [HarmonyFinalizer]
            private static void Finalizer(bool __state) { if (__state) EnterSim(); }
        }

        /// <summary>
        /// Tests that click like a player (UiTest): run <paramref name="action"/> with our own settlement loaded, as the
        /// input phase does. False (nothing run) while a logic tick runs next to it: no economy switch then; try again later.
        /// </summary>
        internal static bool RunAsLocalInput(Action action)
        {
            if (Determinism.DeterministicClock.LogicOverlapping) return false;
            bool enter = !_ui;
            if (enter) EnterUi();
            try { action(); }
            finally { if (enter) EnterSim(); }
            return true;
        }
    }
}
