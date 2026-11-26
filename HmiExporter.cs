// HMI devices (WinCC Unified) with --hmi. TIA Portal V18 can export only the HMI tags of a
// Unified device as files; everything else (screens, screen items, dynamizations, event
// scripts, alarms, logs, connections, ...) is read through the Openness object model and
// written as JSON: every readable attribute and every child collection of every object.
// Only reading: nothing is set, created or invoked. The project is closed without saving.
//
//   <out>\HMI\<HMI software>\Tags\<groups>\<table>\   TIA's own export of each HMI tag table (.hmi.yml)
//   <out>\HMI\<HMI software>\Tags.json                  all HMI tags
//   <out>\HMI\<HMI software>\Screens\<screen groups>\<name>.json
//   <out>\HMI\<HMI software>\<collection>.json   DiscreteAlarms, AnalogAlarms, Connections, ...
//   <out>\HMI\<HMI software>\HmiSoftware.json    the device's own attributes
//   <out>\HMI\ProjectLibrary.json                types in the project library (e.g. faceplates)
//
// The HMI is not listed in index.csv, so the export layout TiaPortalDiff reads is unchanged.
//
// Some parts of the object model make TIA Portal V18 stop when they are read. Those are
// skipped (see JsonDump.Skip) and marked "$skipped" in the JSON. More can be listed in
// HmiSkip.txt next to TiaPortalExport.exe, one "TypeName.Member" per line ("*." for any type).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.HmiUnified;

namespace TiaPortalExport
{
    static class HmiExporter
    {
        public static void Export(ExportRun run, Project project, IEnumerable<Device> devices)
        {
            string root = Path.Combine(run.Root, "HMI");
            int found = 0;
            foreach (Device device in devices)
            {
                foreach (object software in FindHmiSoftware(device.DeviceItems))
                {
                    found++;
                    var unified = software as HmiSoftware;
                    if (unified == null)
                    {
                        Console.WriteLine("HMI '" + Name(software) + "' (" + software.GetType().Name + "): only WinCC Unified is supported, skipped.");
                        continue;
                    }
                    try { ExportUnified(run, unified, Path.Combine(root, Util.Safe(unified.Name))); }
                    catch (TiaStoppedException ex)
                    {
                        run.Failures++;
                        Console.WriteLine("FAIL HMI: TIA Portal stopped responding while reading " + ex.Path + ". The HMI export is incomplete.");
                        foreach (string e in ex.RecentErrors) Console.WriteLine("  before that: " + e);
                        return;     // nothing more can be read from this project
                    }
                }
            }
            if (found == 0) { Console.WriteLine("No HMI devices in this project."); return; }
            run.Try("project library (json)", () =>
            {
                Directory.CreateDirectory(root);
                var w = new JsonDump();
                w.Object(project.ProjectLibrary.TypeFolder, 0, 8);
                w.Save(Path.Combine(root, "ProjectLibrary.json"));
            });
        }

        static IEnumerable<object> FindHmiSoftware(DeviceItemComposition items)
        {
            foreach (DeviceItem item in items)
            {
                SoftwareContainer container = item.GetService<SoftwareContainer>();
                object software = container != null ? container.Software : null;
                if (software != null && software.GetType().Namespace != null &&
                    software.GetType().Namespace.StartsWith("Siemens.Engineering.Hmi", StringComparison.Ordinal))
                    yield return software;
                foreach (object nested in FindHmiSoftware(item.DeviceItems)) yield return nested;
            }
        }

        static void ExportUnified(ExportRun run, HmiSoftware hmi, string dir)
        {
            Console.WriteLine("HMI '" + hmi.Name + "' (WinCC Unified)");
            Directory.CreateDirectory(dir);
            var clock = Stopwatch.StartNew();

            // TIA V18 exports Unified HMI tags per tag table, not for the whole device.
            int tables = ExportTagTables(run, hmi, Path.Combine(dir, "Tags"));
            Console.WriteLine("  Tag tables: " + tables + " (TIA export)");

            // The device's own attributes, and the names and sizes of its collections.
            run.Try(hmi.Name + " (json)", () =>
            {
                var w = new JsonDump();
                w.Object(hmi, 0, 3, compositions: false);
                w.Save(Path.Combine(dir, "HmiSoftware.json"));
            });

            // Screens first (they matter most); Connections last (reading them once stopped TIA Portal).
            ExportScreens(run, hmi, Path.Combine(dir, "Screens"));
            IEngineeringObject engineering = hmi;
            var names = engineering.GetCompositionInfos().Select(i => i.Name).Where(n => n != "Screens" && n != "ScreenGroups" && n != "TagTableGroups")
                                   .OrderBy(n => n == "Connections" ? 1 : 0).ToList();
            foreach (string name in names)
            {
                var clock2 = Stopwatch.StartNew();
                var w = new JsonDump(name);
                Guard(run, hmi.Name + " " + name + " (json)", () =>
                {
                    w.Composition(engineering.GetComposition(name), 0, 8);
                    w.Save(Path.Combine(dir, Util.Safe(name) + ".json"));
                    Console.WriteLine("  " + name + ": " + w.Objects + " objects, " + Seconds(clock2));
                });
            }
            Console.WriteLine("  HMI done in " + clock.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s");
        }

        // Tag tables at the top level and in tag table groups: Tags\<group>\<table>\<table>.hmi.yml
        static int ExportTagTables(ExportRun run, IEngineeringObject folder, string dir)
        {
            int count = 0;
            foreach (IEngineeringObject table in Children(folder, "TagTables"))
            {
                string tableName = Name(table) ?? "TagTable";
                string target = Path.Combine(dir, Util.Safe(tableName));
                if (run.Try("HMI tag table " + tableName + " (TIA export)", () =>
                    {
                        Directory.CreateDirectory(target);
                        ((Siemens.Engineering.HmiUnified.HmiTags.HmiTagTable)table).Tags.Export(new DirectoryInfo(target));
                        // TIA leaves a ".ile" folder with a process id and port in the export folder: not part of the data.
                        foreach (string junk in Directory.GetDirectories(target, ".ile"))
                            try { Directory.Delete(junk, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }))
                    count++;
            }
            string groups = folder is HmiSoftware ? "TagTableGroups" : "Groups";
            foreach (IEngineeringObject group in Children(folder, groups))
                count += ExportTagTables(run, group, Path.Combine(dir, Util.Safe(Name(group) ?? "Group")));
            return count;
        }

        // Screens at the top level and in screen groups: Screens\<group>\<subgroup>\<screen>.json
        static void ExportScreens(ExportRun run, HmiSoftware hmi, string dir)
        {
            IEngineeringObject e = hmi;
            ExportScreenFolder(run, e, dir, "");
        }

        static void ExportScreenFolder(ExportRun run, IEngineeringObject folder, string dir, string groupPath)
        {
            Directory.CreateDirectory(dir);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (IEngineeringObject screen in Children(folder, "Screens"))
            {
                string name = Name(screen) ?? "Screen";
                string file = Util.Safe(name);
                for (int n = 2; !names.Add(file); n++) file = Util.Safe(name) + "_" + n;
                var clock = Stopwatch.StartNew();
                var w = new JsonDump("Screens/" + groupPath + name);
                Guard(run, "screen " + name + " (json)", () =>
                {
                    w.Object(screen, 0, 12);
                    w.Save(Path.Combine(dir, file + ".json"));
                    Console.WriteLine("  Screen " + groupPath + name + ": " + w.Objects + " objects, " + Seconds(clock));
                });
            }
            string groups = folder is HmiSoftware ? "ScreenGroups" : "Groups";
            foreach (IEngineeringObject group in Children(folder, groups))
            {
                string g = Name(group) ?? "Group";
                ExportScreenFolder(run, group, Path.Combine(dir, Util.Safe(g)), groupPath + g + "/");
            }
        }

        static IEnumerable<IEngineeringObject> Children(IEngineeringObject parent, string composition)
        {
            if (!parent.GetCompositionInfos().Any(i => i.Name == composition)) return new IEngineeringObject[0];
            return ((IEnumerable)parent.GetComposition(composition)).OfType<IEngineeringObject>().ToList();
        }

        // Like run.Try, but a stopped TIA Portal ends the HMI export instead of counting as one failure.
        static void Guard(ExportRun run, string what, Action action)
        {
            try { action(); }
            catch (TiaStoppedException) { throw; }
            catch (Exception ex) when (JsonDump.IsTiaStopped(ex)) { throw new TiaStoppedException(what, new string[0]); }
            catch (Exception ex)
            {
                run.Failures++;
                Console.WriteLine("FAIL " + what + ": " + ex.Message.Trim());
            }
        }

        static string Seconds(Stopwatch clock)
        {
            return clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
        }

        static string Name(object o)
        {
            var e = o as IEngineeringObject;
            if (e == null) return null;
            try { return e.GetAttribute("Name") as string; } catch { return null; }
        }
    }

    // Writes Openness objects as JSON, generically: "$type", every readable attribute, and
    // every child collection. An attribute that refers to another named object is written
    // as {"$ref": type, "Name": name}; unnamed attribute objects (fonts, texts, ...) are
    // written out in full. Attributes that can't be read are recorded as {"$error": ...}.
    class JsonDump
    {
        readonly StringBuilder sb = new StringBuilder();
        readonly List<string> path = new List<string>();      // where we are, for error reports
        readonly Queue<string> recentErrors = new Queue<string>();
        int indent;
        public int Objects;

        public JsonDump(string root = "") { if (root.Length > 0) path.Add(root); }

        static readonly Dictionary<Type, List<string>> ReadableByType = new Dictionary<Type, List<string>>();
        static readonly Dictionary<Type, List<string>> CompositionsByType = new Dictionary<Type, List<string>>();
        static readonly Dictionary<Type, bool> HasNameByType = new Dictionary<Type, bool>();

        // Members that make TIA Portal V18 stop when read: "TypeName.Member", "*.Member".
        static HashSet<string> skip;

        bool Skip(object obj, string member)
        {
            if (skip == null)
            {
                skip = new HashSet<string>(StringComparer.Ordinal)
                {
                    "HmiFaceplateInterface.PropertyEventHandlers",   // stopped TIA Portal V18 Update 5
                    "DriverProperties/Info",                         // of an HMI connection: stopped TIA Portal V18 Update 5
                };
                string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HmiSkip.txt");
                if (File.Exists(file))
                    foreach (string line in File.ReadAllLines(file))
                    {
                        string t = line.Trim();
                        if (t.Length > 0 && !t.StartsWith("#", StringComparison.Ordinal)) skip.Add(t);
                    }
            }
            string composition = path.LastOrDefault(x => !x.StartsWith("[", StringComparison.Ordinal)) ?? "";
            return skip.Contains(obj.GetType().Name + "." + member) || skip.Contains("*." + member) ||
                   skip.Contains(composition + "/" + member);
        }

        // TIA's answer for an attribute that doesn't apply to this object, e.g. "not supported for event script action".
        static bool NotApplicable(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
                if (e.GetType().Name.Contains("NotSupported") || e.Message.IndexOf("not supported", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }

        // The Openness connection is gone: every further call would fail too.
        public static bool IsTiaStopped(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                string t = e.GetType().Name;
                if (e is ObjectDisposedException || t.Contains("Disposed") || t.Contains("NonRecoverable") ||
                    e.Message.IndexOf("disposed object", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        void Check(Exception ex, string where)
        {
            if (IsTiaStopped(ex)) throw new TiaStoppedException(string.Join("/", path) + "/" + where, recentErrors.ToArray());
            recentErrors.Enqueue(string.Join("/", path) + "/" + where + ": " + ex.GetType().Name + ": " + ex.Message.Trim());
            if (recentErrors.Count > 5) recentErrors.Dequeue();
        }

        public void Save(string path)
        {
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        // Unnamed objects inside attributes are expanded at most this deep, and one file holds
        // at most MaxObjects objects, so references between unnamed objects can't run away.
        const int MaxAttributeDepth = 3;
        const int MaxObjects = 500000;

        public void Object(object obj, int depth, int maxDepth, bool compositions = true, int attrDepth = 0)
        {
            var e = obj as IEngineeringObject;
            if (e == null) { Value(obj, depth, maxDepth, attrDepth); return; }
            if (++Objects > MaxObjects)
            {
                Open('{'); Key("$type"); String(obj.GetType().Name); Key("$note"); String("too many objects, not expanded"); Close('}');
                return;
            }
            Open('{');
            Key("$type"); String(obj.GetType().Name);

            // The attribute and composition names are the same for every object of a type: asked once per type.
            List<string> readable;
            if (!ReadableByType.TryGetValue(obj.GetType(), out readable))
            {
                try
                {
                    readable = e.GetAttributeInfos()
                                .Where(a => (a.AccessMode == EngineeringAttributeAccessMode.Read ||
                                             a.AccessMode == EngineeringAttributeAccessMode.ReadWrite) && a.Name != "Parent")
                                .Select(a => a.Name).ToList();
                    ReadableByType[obj.GetType()] = readable;
                }
                catch (Exception ex) { Check(ex, "(attribute list)"); readable = new List<string>(); Key("$attributesError"); String(ex.Message); }
            }

            // All attributes in one call to TIA Portal; one by one only if TIA refuses one of them.
            List<string> toRead = readable.Where(n => !Skip(obj, n)).ToList();
            IList<object> batch = null;
            if (toRead.Count > 1)
            {
                try { batch = e.GetAttributes(toRead); }
                catch (Exception ex) { Check(ex, "(attributes)"); batch = null; }
                if (batch != null && batch.Count != toRead.Count) batch = null;
            }

            foreach (string name in readable)
            {
                if (Skip(obj, name)) { Key(name); Open('{'); Key("$skipped"); String("reading this stops TIA Portal"); Close('}'); continue; }
                object value;
                if (batch != null) { value = batch[toRead.IndexOf(name)]; if (value == null) continue; Key(name); Value(value, depth, maxDepth, attrDepth); continue; }
                try { value = e.GetAttribute(name); }
                catch (Exception ex)
                {
                    Check(ex, name);
                    if (NotApplicable(ex)) continue;
                    Key(name); Open('{'); Key("$error"); String(ex.GetType().Name + ": " + ex.Message.Trim()); Close('}');
                    continue;
                }
                if (value == null) continue;
                Key(name);
                Value(value, depth, maxDepth, attrDepth);
            }

            if (compositions && depth < maxDepth)
            {
                List<string> compositionNames;
                if (!CompositionsByType.TryGetValue(obj.GetType(), out compositionNames))
                {
                    try { compositionNames = e.GetCompositionInfos().Select(i => i.Name).ToList(); CompositionsByType[obj.GetType()] = compositionNames; }
                    catch (Exception ex) { Check(ex, "(composition list)"); compositionNames = new List<string>(); Key("$compositionsError"); String(ex.Message); }
                }
                foreach (var info in compositionNames.Select(n => new { Name = n }))
                {
                    if (Skip(obj, info.Name)) { Key(info.Name); Open('{'); Key("$skipped"); String("reading this stops TIA Portal"); Close('}'); continue; }
                    path.Add(info.Name);
                    try
                    {
                        List<object> children = ((IEnumerable)e.GetComposition(info.Name) ?? new object[0]).Cast<object>().ToList();
                        if (children.Count == 0) continue;      // empty lists are left out
                        Key(info.Name);
                        Composition(children, depth + 1, maxDepth, attrDepth);
                    }
                    catch (TiaStoppedException) { throw; }
                    catch (Exception ex)
                    {
                        Check(ex, "");
                        if (NotApplicable(ex)) continue;
                        Key(info.Name); Open('{'); Key("$error"); String(ex.GetType().Name + ": " + ex.Message.Trim()); Close('}');
                    }
                    finally { path.RemoveAt(path.Count - 1); }
                }
            }
            Close('}');
        }

        public void Composition(object composition, int depth, int maxDepth, int attrDepth = 0)
        {
            Open('[');
            var list = composition as IEnumerable;
            int index = 0;
            if (list != null)
                foreach (object child in list)
                {
                    Item();
                    var eo = child as IEngineeringObject;
                    path.Add("[" + index++ + (eo != null ? " " + SafeName(eo) : "") + "]");
                    try { Object(child, depth, maxDepth, true, attrDepth); }
                    finally { path.RemoveAt(path.Count - 1); }
                }
            Close(']');
        }

        static string SafeName(IEngineeringObject e)
        {
            try { return e.GetAttribute("Name") as string ?? e.GetType().Name; } catch { return e.GetType().Name; }
        }

        void Value(object v, int depth, int maxDepth, int attrDepth)
        {
            if (v == null) { Raw("null"); return; }
            if (v is string) { String((string)v); return; }
            if (v is bool) { Raw((bool)v ? "true" : "false"); return; }
            if (v is Enum) { String(v.ToString()); return; }
            if (v is int || v is uint || v is short || v is ushort || v is long || v is ulong || v is byte || v is sbyte)
            { Raw(Convert.ToString(v, CultureInfo.InvariantCulture)); return; }
            if (v is double || v is float || v is decimal)
            {
                double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                Raw(double.IsNaN(d) || double.IsInfinity(d) ? "\"" + d.ToString(CultureInfo.InvariantCulture) + "\""
                                                             : d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (v is System.Drawing.Color) { var c = (System.Drawing.Color)v; String("#" + c.A.ToString("X2") + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2")); return; }
            if (v is DateTime) { String(((DateTime)v).ToString("o", CultureInfo.InvariantCulture)); return; }
            if (v is TimeSpan) { String(((TimeSpan)v).ToString("c", CultureInfo.InvariantCulture)); return; }

            var e = v as IEngineeringObject;
            if (e != null)
            {
                string name = null;
                try
                {
                    bool hasName;
                    if (!HasNameByType.TryGetValue(v.GetType(), out hasName))
                        HasNameByType[v.GetType()] = hasName = e.GetAttributeInfos().Any(a => a.Name == "Name");
                    if (hasName) name = e.GetAttribute("Name") as string;
                }
                catch { }
                if (name != null) { Open('{'); Key("$ref"); String(v.GetType().Name); Key("Name"); String(name); Close('}'); return; }
                if (depth < maxDepth && attrDepth < MaxAttributeDepth) { Object(v, depth + 1, maxDepth, true, attrDepth + 1); return; }
                Open('{'); Key("$type"); String(v.GetType().Name); Key("$note"); String("not expanded"); Close('}');
                return;
            }
            var list = v as IEnumerable;
            if (list != null)
            {
                Open('[');
                foreach (object x in list) { Item(); Value(x, depth, maxDepth, attrDepth); }
                Close(']');
                return;
            }
            String(v.ToString());
        }

        // ------------------------------------------------------------------ JSON text

        readonly Stack<bool> first = new Stack<bool>();

        void Open(char c)
        {
            sb.Append(c);
            indent++;
            first.Push(true);
        }

        void Close(char c)
        {
            indent--;
            bool empty = first.Pop();
            if (!empty) { sb.Append('\n'); sb.Append(' ', 2 * indent); }
            sb.Append(c);
        }

        void Separator()
        {
            if (!first.Peek()) sb.Append(',');
            first.Pop();
            first.Push(false);
            sb.Append('\n');
            sb.Append(' ', 2 * indent);
        }

        void Key(string name)
        {
            Separator();
            String(name);
            sb.Append(": ");
        }

        void Item() { Separator(); }

        void Raw(string s) { sb.Append(s); }

        void String(string s)
        {
            sb.Append('"');
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < ' ') sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    // TIA Portal stopped while the HMI was being read.
    class TiaStoppedException : Exception
    {
        public readonly string Path;
        public readonly string[] RecentErrors;
        public TiaStoppedException(string path, string[] recentErrors) : base("TIA Portal stopped while reading " + path)
        {
            Path = path;
            RecentErrors = recentErrors;
        }
    }
}
