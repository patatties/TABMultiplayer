using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using DXVision;
using ZX.Components;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Live desync correction (Net.LiveFix, 2026-12-04): one entity's simulation state as bytes on the host, and the same
    /// bytes applied to that entity on a client. Idea taken from TABMP's repair (StateSync: every plain field of the entity
    /// and its components, plus the physics body), kept narrower:
    ///  - the physics body (position, velocities, force, the two computed positions, angle);
    ///  - DXEntity's position (through its setter, which moves the entity between grid cells), last position and angle;
    ///  - every plain field (numbers, enums, bools, structs of those) of the entity's game classes and of its components,
    ///    references to other entities by ID (also DXEntityRef), and lists of plain values (a path);
    ///  - the behaviour (AI) state: BData's plain fields and the behaviour tree's open nodes, node states and wait times,
    ///    through the game's own node-ID form (DXBehaviourData.InternalData);
    ///  - "far zombies" bookkeeping (rest count; asleep without a body must match);
    ///  - the order of the entity's grid cell list (searches walk it).
    /// Not copied: presentation (sprite, selection, fog visibility, minimap), commands and orders as objects (a different
    /// command is not corrected: the host's hash rows compare it, and then the full reload runs), other object fields.
    /// Main thread, between two ticks (Lockstep.ApplyAtFrameStart), never next to a running tick.
    /// </summary>
    internal static class LiveFixState
    {
        private enum Kind : byte { Plain, EntityRef, RefStruct, PlainList }

        private sealed class Slot
        {
            public FieldInfo F;
            public Kind K;
            public Type Item;
            public PropertyInfo Id;
            public string Name;
        }

        /// <summary>Never copied: identity, pooling, threads, the owner link, UI meters.</summary>
        private static readonly HashSet<string> SkipNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "_Index", "_ID", "HashCode", "<HashCode>k__BackingField", "CurrentThreadID", "_PoolClaim", "_HasBeenReset",
            "_TempList", "_Entity", "_meterAttachPending", "_meterAttached",
        };

        /// <summary>Components that hold presentation or this PC's own view (fog, selection): never copied.</summary>
        private static readonly HashSet<string> SkipComponents = new HashSet<string>(StringComparer.Ordinal)
        {
            "CSelectable", "CSprite", "CInvisibleUnderFog", "CInvisibleWhenNotWatched", "CInvisibleWhenFarAway", "CMiniMapInfo",
            "CParallaxLayer", "CActivitySound", "CDebugWorkLoad",
        };

        private static readonly Dictionary<(Type, Type), Slot[]> Plans = new Dictionary<(Type, Type), Slot[]>();
        private static readonly Dictionary<Type, bool> PlainTypes = new Dictionary<Type, bool>();
        private static readonly Dictionary<Type, FieldInfo[]> StructFields = new Dictionary<Type, FieldInfo[]>();

        private static readonly PropertyInfo CurrentFixedNodeProp = typeof(DXBehaviourData).GetProperty("CurrentFixedNode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly PropertyInfo CurrentNodeProp = typeof(DXBehaviourData).GetProperty("CurrentNode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        // ---------------- plans ----------------

        private static FieldInfo[] FieldsOfStruct(Type t)
        {
            if (!StructFields.TryGetValue(t, out var fs))
                StructFields[t] = fs = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return fs;
        }

        private static bool IsPlain(Type t, int depth = 0)
        {
            if (PlainTypes.TryGetValue(t, out bool known)) return known;
            bool plain;
            if (t == typeof(IntPtr) || t == typeof(UIntPtr)) plain = false;
            else if (t.IsPrimitive || t.IsEnum) plain = true;
            else
            {
                Type under = Nullable.GetUnderlyingType(t);
                plain = under != null ? IsPlain(under, depth + 1)
                    : t.IsValueType && depth < 3 && FieldsOfStruct(t).All(f => IsPlain(f.FieldType, depth + 1));
            }
            PlainTypes[t] = plain;
            return plain;
        }

        /// <summary>The copied fields of <paramref name="t"/> and its bases up to (not including) <paramref name="stop"/>, in a fixed order.</summary>
        private static Slot[] Plan(Type t, Type stop)
        {
            if (Plans.TryGetValue((t, stop), out var plan)) return plan;
            var list = new List<Slot>();
            for (Type c = t; c != null && c != stop && c != typeof(object); c = c.BaseType)
            {
                foreach (FieldInfo f in c.GetFields(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (f.IsInitOnly || f.IsLiteral || SkipNames.Contains(f.Name)) continue;
                    Type ft = f.FieldType;
                    if (typeof(Delegate).IsAssignableFrom(ft)) continue;
                    var s = new Slot { F = f, Name = c.Name + "." + f.Name };
                    if (IsPlain(ft)) s.K = Kind.Plain;
                    else if (typeof(DXEntity).IsAssignableFrom(ft)) s.K = Kind.EntityRef;
                    else if (ft.IsValueType && ft.Name.StartsWith("DXEntityRef", StringComparison.Ordinal)
                             && (s.Id = ft.GetProperty("IDEntity", BindingFlags.Instance | BindingFlags.Public)) != null
                             && s.Id.PropertyType == typeof(ulong) && s.Id.CanWrite) s.K = Kind.RefStruct;
                    else if (ft.IsGenericType && ft.GetGenericTypeDefinition() == typeof(List<>) && IsPlain(ft.GetGenericArguments()[0]))
                    {
                        s.K = Kind.PlainList;
                        s.Item = ft.GetGenericArguments()[0];
                    }
                    else continue;
                    list.Add(s);
                }
            }
            plan = list.ToArray();
            Plans[(t, stop)] = plan;
            return plan;
        }

        // ---------------- plain values ----------------

        private static void WriteValue(BinaryWriter w, Type t, object v)
        {
            if (t.IsEnum) { w.Write(Convert.ToInt64(v)); return; }
            switch (Type.GetTypeCode(t))
            {
                case TypeCode.Boolean: w.Write((bool)v); return;
                case TypeCode.Byte: w.Write((byte)v); return;
                case TypeCode.SByte: w.Write((sbyte)v); return;
                case TypeCode.Int16: w.Write((short)v); return;
                case TypeCode.UInt16: w.Write((ushort)v); return;
                case TypeCode.Int32: w.Write((int)v); return;
                case TypeCode.UInt32: w.Write((uint)v); return;
                case TypeCode.Int64: w.Write((long)v); return;
                case TypeCode.UInt64: w.Write((ulong)v); return;
                case TypeCode.Single: w.Write((float)v); return;   // the exact bits
                case TypeCode.Double: w.Write((double)v); return;
                case TypeCode.Char: w.Write((ushort)(char)v); return;
            }
            Type under = Nullable.GetUnderlyingType(t);
            if (under != null)
            {
                w.Write(v != null);
                if (v != null) WriteValue(w, under, v);
                return;
            }
            foreach (FieldInfo f in FieldsOfStruct(t)) WriteValue(w, f.FieldType, f.GetValue(v));
        }

        private static object ReadValue(BinaryReader r, Type t)
        {
            if (t.IsEnum) return Enum.ToObject(t, r.ReadInt64());
            switch (Type.GetTypeCode(t))
            {
                case TypeCode.Boolean: return r.ReadBoolean();
                case TypeCode.Byte: return r.ReadByte();
                case TypeCode.SByte: return r.ReadSByte();
                case TypeCode.Int16: return r.ReadInt16();
                case TypeCode.UInt16: return r.ReadUInt16();
                case TypeCode.Int32: return r.ReadInt32();
                case TypeCode.UInt32: return r.ReadUInt32();
                case TypeCode.Int64: return r.ReadInt64();
                case TypeCode.UInt64: return r.ReadUInt64();
                case TypeCode.Single: return r.ReadSingle();
                case TypeCode.Double: return r.ReadDouble();
                case TypeCode.Char: return (char)r.ReadUInt16();
            }
            Type under = Nullable.GetUnderlyingType(t);
            if (under != null) return r.ReadBoolean() ? ReadValue(r, under) : null;
            object o = Activator.CreateInstance(t);
            foreach (FieldInfo f in FieldsOfStruct(t)) f.SetValue(o, ReadValue(r, f.FieldType));
            return o;
        }

        /// <summary>Plain values compared by their bytes (exact float bits, NaN included).</summary>
        private static byte[] Bytes(Type t, object v)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                WriteValue(w, t, v);
                w.Flush();
                return ms.ToArray();
            }
        }

        // ---------------- sections (an object and its plan) ----------------

        private static void WriteSection(BinaryWriter w, object owner, Slot[] plan)
        {
            w.Write(plan.Length);
            foreach (Slot s in plan)
            {
                object v = s.F.GetValue(owner);
                switch (s.K)
                {
                    case Kind.Plain: WriteValue(w, s.F.FieldType, v); break;
                    case Kind.EntityRef: w.Write((v as DXEntity)?.ID ?? 0UL); break;
                    case Kind.RefStruct: w.Write((ulong)s.Id.GetValue(v)); break;
                    case Kind.PlainList:
                        var list = v as System.Collections.IList;
                        w.Write(list == null ? -1 : list.Count);
                        if (list != null) foreach (object item in list) WriteValue(w, s.Item, item);
                        break;
                }
            }
        }

        /// <summary>Applies one section; counts changed values and notes problems (a referenced entity missing here).</summary>
        private static void ApplySection(BinaryReader r, object owner, Slot[] plan, Result res)
        {
            int n = r.ReadInt32();
            if (n != plan.Length) throw new InvalidDataException("field layout differs for " + owner.GetType().Name + " (" + n + " vs " + plan.Length + ")");
            DXGame g = DXGame.Current;
            foreach (Slot s in plan)
            {
                object cur = s.F.GetValue(owner);
                switch (s.K)
                {
                    case Kind.Plain:
                    {
                        object want = ReadValue(r, s.F.FieldType);
                        if (Bytes(s.F.FieldType, cur).SequenceEqual(Bytes(s.F.FieldType, want))) break;
                        s.F.SetValue(owner, want);
                        res.Changed(s.Name);
                        break;
                    }
                    case Kind.EntityRef:
                    {
                        ulong id = r.ReadUInt64();
                        ulong have = (cur as DXEntity)?.ID ?? 0UL;
                        if (id == have) break;
                        DXEntity target = id == 0 ? null : g.GetEntityByID(id);
                        if (id != 0 && (target == null || !s.F.FieldType.IsInstanceOfType(target))) { res.Problem("reference " + s.Name + " to entity " + id + " that is not here"); break; }
                        s.F.SetValue(owner, target);
                        res.Changed(s.Name);
                        break;
                    }
                    case Kind.RefStruct:
                    {
                        ulong id = r.ReadUInt64();
                        if ((ulong)s.Id.GetValue(cur) == id) break;
                        object fresh = Activator.CreateInstance(s.F.FieldType);
                        s.Id.SetValue(fresh, id); // looks the entity up by ID (null when it is not here: then it stays a bare ID, as after a load)
                        s.F.SetValue(owner, fresh);
                        res.Changed(s.Name);
                        break;
                    }
                    case Kind.PlainList:
                    {
                        int count = r.ReadInt32();
                        var items = new List<object>();
                        for (int i = 0; i < count; i++) items.Add(ReadValue(r, s.Item));
                        var list = cur as System.Collections.IList;
                        bool same = count < 0 ? list == null : list != null && list.Count == count;
                        if (same && list != null)
                            for (int i = 0; i < count && same; i++)
                                same = Bytes(s.Item, list[i]).SequenceEqual(Bytes(s.Item, items[i]));
                        if (same) break;
                        if (count < 0) s.F.SetValue(owner, null);
                        else
                        {
                            if (list == null) { list = (System.Collections.IList)Activator.CreateInstance(s.F.FieldType); s.F.SetValue(owner, list); }
                            list.Clear();
                            foreach (object item in items) list.Add(item);
                        }
                        res.Changed(s.Name);
                        break;
                    }
                }
            }
        }

        private static IEnumerable<(string Key, object Owner, Slot[] Plan)> Sections(DXEntity e)
        {
            yield return ("E", e, Plan(e.GetType(), typeof(DXEntity)));
            List<DXComponent> comps = e.Components;
            if (comps != null)
            {
                var seen = new Dictionary<string, int>();
                foreach (DXComponent c in comps)
                {
                    if (c == null || SkipComponents.Contains(c.GetType().Name)) continue;
                    string key = "C:" + c.GetType().FullName;
                    seen.TryGetValue(key, out int k);
                    seen[key] = k + 1;
                    if (k > 0) key += "#" + k;
                    yield return (key, c, Plan(c.GetType(), typeof(object)));
                }
            }
            DXBehaviourData data = BehaviourData(e);
            if (data != null) yield return ("B", data, Plan(data.GetType(), typeof(object)));
        }

        private static DXBehaviourData BehaviourData(DXEntity e)
        {
            try { return e.GetComponent<CBehaviour>()?._Behaviour?.Data; }
            catch { return null; }
        }

        // ---------------- behaviour tree (node IDs, the game's own save form) ----------------

        private static void WriteObject(BinaryWriter w, object v)
        {
            switch (v)
            {
                case null: w.Write((byte)0); return;
                case int i: w.Write((byte)1); w.Write(i); return;
                case float f: w.Write((byte)2); w.Write(f); return;
                case double d: w.Write((byte)3); w.Write(d); return;
                case bool b: w.Write((byte)4); w.Write(b); return;
                case long l: w.Write((byte)5); w.Write(l); return;
                case uint u: w.Write((byte)6); w.Write(u); return;
                case PointF p: w.Write((byte)7); w.Write(p.X); w.Write(p.Y); return;
                case Point pt: w.Write((byte)8); w.Write(pt.X); w.Write(pt.Y); return;
                case ulong ul: w.Write((byte)9); w.Write(ul); return;
                default: w.Write((byte)255); w.Write(v.GetType().Name); return;
            }
        }

        private static object ReadObject(BinaryReader r, Result res)
        {
            byte tag = r.ReadByte();
            switch (tag)
            {
                case 0: return null;
                case 1: return r.ReadInt32();
                case 2: return r.ReadSingle();
                case 3: return r.ReadDouble();
                case 4: return r.ReadBoolean();
                case 5: return r.ReadInt64();
                case 6: return r.ReadUInt32();
                case 7: return new PointF(r.ReadSingle(), r.ReadSingle());
                case 8: return new Point(r.ReadInt32(), r.ReadInt32());
                case 9: return r.ReadUInt64();
                default: res.Problem("behaviour node state of type " + r.ReadString()); return null;
            }
        }

        private static byte[] TreeBytes(DXBehaviourData d)
        {
            DXBehaviourData.SerializableData s = d.InternalData;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                void Ids(List<uint> l) { w.Write(l?.Count ?? -1); if (l != null) foreach (uint x in l) w.Write(x); }
                Ids(s.OpenNodes);
                Ids(s.RunningNodes);
                Ids(s.FixedNodes);
                w.Write(s.CurrentFixedNode);
                w.Write(s.CurrentNode);
                w.Write(s.NodeStates?.Count ?? -1);
                if (s.NodeStates != null) foreach (var kv in s.NodeStates) { w.Write(kv.Key); WriteObject(w, kv.Value); }
                w.Write(s.MemCompositorCurrentChild?.Count ?? -1);
                if (s.MemCompositorCurrentChild != null) foreach (var kv in s.MemCompositorCurrentChild) { w.Write(kv.Key); w.Write(kv.Value); }
                w.Write(s.StartingTimeNodes?.Count ?? -1);
                if (s.StartingTimeNodes != null) foreach (var kv in s.StartingTimeNodes) { w.Write(kv.Key); w.Write(kv.Value); }
                w.Write(s.BehaviourModelCheckSum);
                w.Flush();
                return ms.ToArray();
            }
        }

        private static void ApplyTree(DXBehaviourData d, byte[] want, Result res)
        {
            if (TreeBytes(d).SequenceEqual(want)) return;
            var r = new BinaryReader(new MemoryStream(want));
            List<uint> Ids() { int n = r.ReadInt32(); if (n < 0) return new List<uint>(); var l = new List<uint>(n); for (int i = 0; i < n; i++) l.Add(r.ReadUInt32()); return l; }
            var s = new DXBehaviourData.SerializableData
            {
                OpenNodes = Ids(),
                RunningNodes = Ids(),
                FixedNodes = Ids(),
                CurrentFixedNode = r.ReadUInt32(),
                CurrentNode = r.ReadUInt32(),
            };
            int ns = r.ReadInt32();
            s.NodeStates = new Dictionary<uint, object>();
            for (int i = 0; i < ns; i++) { uint k = r.ReadUInt32(); s.NodeStates[k] = ReadObject(r, res); }
            int nm = r.ReadInt32();
            s.MemCompositorCurrentChild = new Dictionary<uint, int>();
            for (int i = 0; i < nm; i++) { uint k = r.ReadUInt32(); s.MemCompositorCurrentChild[k] = r.ReadInt32(); }
            int nt = r.ReadInt32();
            s.StartingTimeNodes = new Dictionary<uint, int>();
            for (int i = 0; i < nt; i++) { uint k = r.ReadUInt32(); s.StartingTimeNodes[k] = r.ReadInt32(); }
            s.BehaviourModelCheckSum = r.ReadUInt32();
            d.InternalData = s;
            // The game's setter leaves the current nodes alone when the save form has none (0): clear them as the host has them.
            if (s.CurrentFixedNode == 0) CurrentFixedNodeProp?.SetValue(d, null);
            if (s.CurrentNode == 0) CurrentNodeProp?.SetValue(d, null);
            res.Changed("behaviour tree");
        }

        // ---------------- one entity ----------------

        /// <summary>What applying did: counts, the changed fields (for the log) and anything that could not be made equal.</summary>
        internal sealed class Result
        {
            public int Entities, Values;
            public readonly Dictionary<string, int> Fields = new Dictionary<string, int>();
            public readonly List<string> Problems = new List<string>();
            public readonly List<(Point Cell, ulong[] Ids)> Cells = new List<(Point, ulong[])>();
            public int CellsReordered, CellsDiffer;

            public void Changed(string name)
            {
                Values++;
                Fields.TryGetValue(name, out int n);
                Fields[name] = n + 1;
            }

            public void Problem(string what) { if (Problems.Count < 20) Problems.Add(what); }

            public string Summary() =>
                Values + " values on " + Entities + " entities"
                + (Fields.Count == 0 ? "" : " (" + string.Join(", ", Fields.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(12).Select(kv => kv.Key + " x" + kv.Value)) + ")")
                + (CellsReordered + CellsDiffer > 0 ? "; grid cells reordered " + CellsReordered + ", differing " + CellsDiffer : "");
        }

        private static void P(BinaryWriter w, PointF p) { w.Write(p.X); w.Write(p.Y); }
        private static PointF P(BinaryReader r) => new PointF(r.ReadSingle(), r.ReadSingle());

        /// <summary>Host: the entity's state (null when it is gone here).</summary>
        public static byte[] Capture(DXEntity e)
        {
            if (e == null || e.Disposed) return new byte[0];
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(e.GetType().FullName ?? "");
                DXPhysicBody b = e.Body;
                bool body = b != null && b.Handle != IntPtr.Zero;
                w.Write(body);
                if (body)
                {
                    P(w, b.PhysicPosition); P(w, b.PhysicVelocity); P(w, b.Velocity); P(w, b.PositionComputed); P(w, b.LastPositionComputed);
                    P(w, b.PhysicForce); w.Write(b.PhysicAngle);
                }
                P(w, e.Position); P(w, e.LastPosition); w.Write(e.Angle);
                w.Write(PhysicsSleep.IsAsleep(e));
                w.Write(PhysicsSleep.RestOf(e));
                var sections = Sections(e).ToList();
                w.Write(sections.Count);
                foreach (var (key, owner, plan) in sections)
                {
                    w.Write(key);
                    using (var sm = new MemoryStream())
                    using (var sw = new BinaryWriter(sm))
                    {
                        WriteSection(sw, owner, plan);
                        sw.Flush();
                        w.Write((int)sm.Length);
                        w.Write(sm.ToArray());
                    }
                }
                DXBehaviourData data = BehaviourData(e);
                byte[] tree = null;
                if (data != null) { try { tree = TreeBytes(data); } catch { tree = null; } }
                w.Write(tree != null);
                if (tree != null) { w.Write(tree.Length); w.Write(tree); }
                // The entity's grid cell list, in the host's order (searches walk it).
                List<DXEntity>[,] cells = DeterministicClock.EntitiesAtCell();
                Point cell = e.Cell;
                List<DXEntity> list = e.IsOneCellSize && cells != null && cell.X >= 0 && cell.Y >= 0
                                      && cell.X < cells.GetLength(0) && cell.Y < cells.GetLength(1) ? cells[cell.X, cell.Y] : null;
                w.Write(list != null);
                if (list != null)
                {
                    w.Write(cell.X); w.Write(cell.Y);
                    w.Write(list.Count);
                    foreach (DXEntity x in list) w.Write(x?.ID ?? 0UL);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>Client: applies <see cref="Capture"/> to entity <paramref name="id"/>.</summary>
        public static void Apply(ulong id, byte[] bytes, Result res)
        {
            DXEntity e = DXGame.Current.GetEntityByID(id);
            bool here = e != null && !e.Disposed;
            if (bytes.Length == 0)
            {
                if (here) res.Problem("entity " + id + " is gone on the host but still here");
                return;
            }
            if (!here) { res.Problem("entity " + id + " is not here"); return; }
            var r = new BinaryReader(new MemoryStream(bytes));
            string type = r.ReadString();
            if (type != (e.GetType().FullName ?? "")) { res.Problem("entity " + id + " is a " + e.GetType().Name + " here, a " + type + " on the host"); return; }
            res.Entities++;
            bool body = r.ReadBoolean();
            DXPhysicBody b = e.Body;
            bool bodyHere = b != null && b.Handle != IntPtr.Zero;
            if (body)
            {
                PointF pp = P(r), pv = P(r), v = P(r), pc = P(r), lpc = P(r), force = P(r);
                float angle = r.ReadSingle();
                if (!bodyHere) res.Problem("entity " + id + " has a physics body on the host only");
                else
                {
                    if (b.PhysicPosition != pp) { b.PhysicPosition = pp; res.Changed("body position"); }
                    if (b.PhysicVelocity != pv) { b.PhysicVelocity = pv; res.Changed("body velocity"); }
                    if (b.Velocity != v) { b.Velocity = v; res.Changed("body Velocity"); }
                    if (b.PositionComputed != pc) { b.PositionComputed = pc; res.Changed("body PositionComputed"); }
                    if (b.LastPositionComputed != lpc) { b.LastPositionComputed = lpc; res.Changed("body LastPositionComputed"); }
                    if (b.PhysicForce != force) { b.PhysicForce = force; res.Changed("body force"); }
                    if (BitConverter.ToInt32(BitConverter.GetBytes(b.PhysicAngle), 0) != BitConverter.ToInt32(BitConverter.GetBytes(angle), 0)) { b.PhysicAngle = angle; res.Changed("body angle"); }
                }
            }
            else if (bodyHere) res.Problem("entity " + id + " has a physics body here only");
            PointF pos = P(r), last = P(r);
            float ang = r.ReadSingle();
            if (e.Position != pos) { e.Position = pos; res.Changed("Position"); } // the setter moves it between grid cells
            if (e.LastPosition != last) { e.LastPosition = last; res.Changed("LastPosition"); }
            if (BitConverter.ToInt32(BitConverter.GetBytes(e.Angle), 0) != BitConverter.ToInt32(BitConverter.GetBytes(ang), 0)) { e.Angle = ang; res.Changed("Angle"); }
            bool asleep = r.ReadBoolean();
            int rest = r.ReadInt32();
            if (asleep != PhysicsSleep.IsAsleep(e)) res.Problem("entity " + id + " is " + (asleep ? "" : "not ") + "asleep (far zombie without a body) on the host only");
            if (PhysicsSleep.RestOf(e) != rest) { PhysicsSleep.SetRest(e, rest); res.Changed("far-zombie rest count"); }
            var mine = Sections(e).ToDictionary(s => s.Key, s => s);
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string key = r.ReadString();
                byte[] part = r.ReadBytes(r.ReadInt32());
                if (!mine.TryGetValue(key, out var sec)) { res.Problem("entity " + id + ": " + key + " is missing here"); continue; }
                mine.Remove(key);
                try { ApplySection(new BinaryReader(new MemoryStream(part)), sec.Owner, sec.Plan, res); }
                catch (Exception ex) { res.Problem("entity " + id + " " + key + ": " + ex.Message); }
            }
            foreach (string extra in mine.Keys) res.Problem("entity " + id + ": " + extra + " exists here only");
            if (r.ReadBoolean())
            {
                byte[] tree = r.ReadBytes(r.ReadInt32());
                DXBehaviourData data = BehaviourData(e);
                if (data == null) res.Problem("entity " + id + " has no behaviour here");
                else
                {
                    try { ApplyTree(data, tree, res); }
                    catch (Exception ex) { res.Problem("entity " + id + " behaviour tree: " + ex.Message); }
                }
            }
            if (r.ReadBoolean())
            {
                var cell = new Point(r.ReadInt32(), r.ReadInt32());
                int count = r.ReadInt32();
                var ids = new ulong[count];
                for (int i = 0; i < count; i++) ids[i] = r.ReadUInt64();
                res.Cells.Add((cell, ids));
            }
        }

        /// <summary>
        /// After every entity: give each corrected entity's grid cell the host's order (the setter appended a moved entity at
        /// the end of its new cell; on the host it arrived there at another moment). Only when the cell holds the same entities.
        /// </summary>
        public static void ReorderCells(Result res)
        {
            List<DXEntity>[,] cells = DeterministicClock.EntitiesAtCell();
            if (cells == null) return;
            var done = new HashSet<Point>();
            foreach (var (cell, ids) in res.Cells)
            {
                if (!done.Add(cell) || cell.X < 0 || cell.Y < 0 || cell.X >= cells.GetLength(0) || cell.Y >= cells.GetLength(1)) continue;
                List<DXEntity> list = cells[cell.X, cell.Y];
                if (list == null) continue;
                if (list.Count == ids.Length && list.Select(x => x?.ID ?? 0UL).SequenceEqual(ids)) continue;
                var byId = new Dictionary<ulong, DXEntity>();
                foreach (DXEntity x in list) if (x != null) byId[x.ID] = x;
                if (list.Count != ids.Length || byId.Count != ids.Length || ids.Any(id => !byId.ContainsKey(id))) { res.CellsDiffer++; continue; }
                list.Clear();
                foreach (ulong id in ids) list.Add(byId[id]);
                res.CellsReordered++;
            }
        }
    }
}
