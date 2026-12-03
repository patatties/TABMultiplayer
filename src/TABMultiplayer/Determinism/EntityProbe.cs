using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Text;
using DXVision;
using ZX.Components;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Diagnostic: dump every field of one entity (TraceEntity in the ini), its components and its behaviour data
    /// at the end of each tick in the probe window, to find the hidden state that makes a decision differ
    /// between two runs. Values are written one per line: "tick|path|value".
    /// </summary>
    internal static class EntityProbe
    {
        private static readonly StringBuilder Lines = new StringBuilder(1 << 16);
        private const int WindowTicks = 100000; // whole run from ProbeFromTick
        public static ulong EntityId;

        public static void Reset(ulong id)
        {
            EntityId = id;
            if (id != 0) LeafProbe.Apply();
            Lines.Clear();
            AllEntities.Clear();
        }

        public static string Take() => Lines.ToString();

        private static readonly StringBuilder AllEntities = new StringBuilder(1 << 20);

        public static string TakeAllEntities() => AllEntities.ToString();

        /// <summary>List every entity at the given tick (template, id, type, has life, list index), once.</summary>
        public static void ListAllEntitiesOnce(int tick)
        {
            if (AllEntities.Length > 0 || tick != SimRandom.ProbeFrom + 1) return;
            AllEntities.AppendLine("index,template,id,type,life");
            int i = 0;
            foreach (DXEntity e in DXGame.Current.Entities)
            {
                if (e == null) { i++; continue; }
                AllEntities.Append(i++).Append(',').Append(e.Template?.Name ?? "(none)").Append(',').Append(e.ID).Append(',')
                           .Append(e.GetType().Name).Append(',').Append(e.GetComponent<CLife>() != null ? 1 : 0).AppendLine();
            }
        }

        /// <summary>Called at the end of every tick (recorder).</summary>
        public static void OnTickEnd(int tick)
        {
            if (EntityId == 0 || !SimRandom.InProbeWindow(tick, WindowTicks)) return;
            ListAllEntitiesOnce(tick);
            DXEntity e = DXGame.Current?.GetEntityByID(EntityId);
            if (e == null)
            {
                Lines.Append(tick).AppendLine("|entity|(gone)");
                return;
            }
            Dump(tick, "entity", e, 0);
            if (e.Components != null)
            {
                foreach (DXComponent c in e.Components)
                {
                    if (c != null) Dump(tick, c.GetType().Name, c, 0);
                }
            }
            object data = (e as ZX.Entities.ZXEntity)?.get_CBehaviour()?.Behaviour?.Data;
            if (data != null) Dump(tick, "bdata", data, 0);
        }

        private static void Dump(int tick, string path, object o, int depth)
        {
            for (Type t = o.GetType(); t != null && t != typeof(object); t = t.BaseType)
            {
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    object v;
                    try { v = f.GetValue(o); }
                    catch { continue; }
                    string s = Format(v);
                    if (s != null)
                    {
                        Lines.Append(tick).Append('|').Append(path).Append('.').Append(f.Name).Append('|').Append(s).AppendLine();
                    }
                    else if (depth < 1 && v != null && !(v is DXEntity) && !(v is DXObject) && !(v is DXComponent)
                             && !f.FieldType.IsArray && !(v is IEnumerable) && !(v is Delegate) && f.FieldType.IsClass
                             && f.FieldType.Namespace != null && (f.FieldType.Namespace.StartsWith("ZX") || f.FieldType.Namespace.StartsWith("DXVision")))
                    {
                        Dump(tick, path + "." + f.Name, v, depth + 1); // one level into small helper objects
                    }
                }
            }
        }

        private static string Format(object v)
        {
            var inv = CultureInfo.InvariantCulture;
            switch (v)
            {
                case null: return "null";
                case string s: return s;
                case float f: return f.ToString("R", inv);
                case double d: return d.ToString("R", inv);
                case bool b: return b ? "1" : "0";
                case Enum en: return en.ToString();
                case PointF p: return p.X.ToString("R", inv) + ";" + p.Y.ToString("R", inv);
                case Point p: return p.X + ";" + p.Y;
                case SizeF sz: return sz.Width.ToString("R", inv) + ";" + sz.Height.ToString("R", inv);
                case RectangleF r: return r.ToString();
                case Rectangle r: return r.ToString();
                case DXEntity ent: return "#" + ent.ID;
                case ICollection col: return "count=" + col.Count;
            }
            Type t = v.GetType();
            if (t.IsPrimitive) return Convert.ToString(v, inv);
            if (t.IsGenericType && t.Name.StartsWith("Nullable")) return Convert.ToString(v, inv);
            if (t.Name.StartsWith("DXEntityRef"))
            {
                object id = t.GetProperty("IDEntity")?.GetValue(v);
                return "ref#" + id;
            }
            if (t.IsValueType) return v.ToString();
            return null; // reference type: maybe recurse
        }
    }
}
