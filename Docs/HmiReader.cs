// Reads the HMI part of an export (<export>\HMI\<HMI>\, written with --hmi) into the
// document model: screens with their items, tag connections, scripts and faceplates, the
// HMI tags, and which screens use which HMI tag and PLC tag. Plain .NET, no Siemens API.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace TiaPortalExport.Docs
{
    class DocHmi
    {
        public string Name;
        public string Device, DeviceType, OrderNumber;   // Device.json; null in older exports
        public readonly List<DocItem> Screens = new List<DocItem>();
        public readonly List<HmiTag> Tags = new List<HmiTag>();
        public DocItem TagPage;             // HMI tags and where they are used
        public int Skipped;                 // parts TIA Portal could not provide

        // "HMI_RT_1 (Panel_1)": the HMI software with the device it runs on
        public string Label { get { return string.IsNullOrEmpty(Device) || Device == Name ? Name : Name + " (" + Device + ")"; } }
    }

    class HmiScreen
    {
        public string Number, Size;
        public readonly List<HmiItem> Items = new List<HmiItem>();
        public readonly List<HmiEvent> Events = new List<HmiEvent>();
        public readonly SortedSet<string> HmiTags = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly SortedSet<string> PlcTags = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<DocItem> ShownIn = new List<DocItem>();     // screens with a screen window showing this one
    }

    class HmiItem
    {
        public string Type, Name, Text, ContainedType, Screen, IoType, Format, ResourceList, Graphic, AlarmFilter;
        public readonly List<KeyValuePair<string, string>> Interface = new List<KeyValuePair<string, string>>();
        public readonly List<HmiDyn> Dyns = new List<HmiDyn>();
        public readonly List<HmiEvent> Events = new List<HmiEvent>();
    }

    // A dynamic property: from a tag (with an optional value mapping) or a script.
    class HmiDyn
    {
        public string Property, Kind, Tag, PlcTag, Mapping, Code, Globals, Trigger;
        public bool ReadOnly;
    }

    class HmiEvent
    {
        public string Event, Code, Globals;
    }

    class HmiTag
    {
        public string Name, DataType, PlcTag, Address, Connection, Table, Comment;

        // The PLC data it shows: a PLC tag, or an absolute address such as %DB800.DBX0.0
        public string PlcData { get { return !string.IsNullOrEmpty(PlcTag) ? PlcTag : Address != null && Address.StartsWith("%DB", StringComparison.Ordinal) ? Address : null; } }
        public readonly List<DocItem> Screens = new List<DocItem>();
    }

    static class HmiReader
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 1000 };
        static readonly Regex ScriptTag = new Regex(@"Tags\(\s*[""']([^""']+)[""']\s*\)");

        public static List<DocHmi> Read(string exportDir)
        {
            var list = new List<DocHmi>();
            string root = Path.Combine(exportDir, "HMI");
            if (!Directory.Exists(root)) return list;
            foreach (string dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var hmi = new DocHmi { Name = Path.GetFileName(dir) };
                string device = Path.Combine(dir, "Device.json");
                if (File.Exists(device))
                {
                    var d = Json.DeserializeObject(File.ReadAllText(device)) as Dictionary<string, object>;
                    hmi.Device = Str(d, "Device");
                    hmi.DeviceType = Str(d, "Type");
                    hmi.OrderNumber = Str(d, "OrderNumber");
                    // "OrderNumber:6AV2 ...-0AX1/18.0.0.0" when no device item had an order number
                    Match m = Regex.Match(Str(d, "TypeIdentifier") ?? "", "^OrderNumber:([^/]+)");
                    if (hmi.OrderNumber == null && m.Success) hmi.OrderNumber = m.Groups[1].Value;
                }
                ReadTags(hmi, Path.Combine(dir, "Tags.json"));
                string screens = Path.Combine(dir, "Screens");
                if (Directory.Exists(screens))
                    foreach (string file in Directory.EnumerateFiles(screens, "*.json", SearchOption.AllDirectories)
                                                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                        hmi.Screens.Add(ReadScreen(exportDir, hmi, screens, file));
                hmi.TagPage = new DocItem
                {
                    Entry = new ExportEntry { Category = "HMI tags", Plc = hmi.Name, Name = "HMI tags", Type = "HMI tags",
                                              XmlFile = Rel(exportDir, Path.Combine(dir, "Tags.json")) }
                };
                Link(hmi);
                list.Add(hmi);
            }
            return list;
        }

        static string Rel(string root, string path)
        {
            return Path.GetFullPath(path).Substring(Path.GetFullPath(root).TrimEnd('\\').Length + 1);
        }

        static void ReadTags(DocHmi hmi, string file)
        {
            if (!File.Exists(file)) return;
            foreach (object o in AsList(Json.DeserializeObject(File.ReadAllText(file))))
            {
                var t = o as Dictionary<string, object>;
                if (t == null) continue;
                hmi.Tags.Add(new HmiTag
                {
                    Name = Str(t, "Name"),
                    DataType = ShortType(Str(t, "DataType") ?? Str(t, "HmiDataType")),
                    Address = Str(t, "Address"),
                    PlcTag = Str(t, "PlcTag"),
                    Connection = RefName(t, "Connection"),
                    Table = Str(t, "TagTableName"),
                    Comment = Text(t, "Comment")
                });
            }
        }

        // "\Project library\Types\MyLibrary\HMI datatypes\Meas_Data\V 1.0.3" -> "Meas_Data V 1.0.3"
        static string ShortType(string type)
        {
            if (type == null || !type.Contains("\\")) return type;
            string[] parts = type.Trim('\\').Split('\\');
            return parts.Length >= 2 && parts[parts.Length - 1].StartsWith("V", StringComparison.Ordinal)
                ? parts[parts.Length - 2] + " " + parts[parts.Length - 1] : parts[parts.Length - 1];
        }

        static DocItem ReadScreen(string exportDir, DocHmi hmi, string screensDir, string file)
        {
            var d = Json.DeserializeObject(File.ReadAllText(file)) as Dictionary<string, object> ?? new Dictionary<string, object>();
            string folder = Path.GetDirectoryName(Path.GetFullPath(file)).Substring(Path.GetFullPath(screensDir).TrimEnd('\\').Length).Trim('\\').Replace('\\', '/');
            var screen = new HmiScreen
            {
                Number = Str(d, "ScreenNumber"),
                Size = Str(d, "Width") != null ? Str(d, "Width") + " x " + Str(d, "Height") : null
            };
            screen.Events.AddRange(Events(d, hmi));
            foreach (object o in AsList(Get(d, "ScreenItems")))
            {
                var it = o as Dictionary<string, object>;
                if (it != null) screen.Items.Add(ReadItem(it, hmi));
            }
            CountSkipped(d, hmi);

            // HMI tags and PLC tags this screen uses.
            var tagNames = new HashSet<string>(hmi.Tags.Select(t => t.Name), StringComparer.OrdinalIgnoreCase);
            Action<string> useTag = name =>
            {
                if (string.IsNullOrEmpty(name)) return;
                string root = name;
                while (!tagNames.Contains(root) && root.Contains('.')) root = root.Substring(0, root.LastIndexOf('.'));
                if (tagNames.Contains(root)) screen.HmiTags.Add(root);
            };
            foreach (HmiItem item in screen.Items)
            {
                foreach (HmiDyn dyn in item.Dyns)
                {
                    useTag(dyn.Tag);
                    if (!string.IsNullOrEmpty(dyn.PlcTag)) screen.PlcTags.Add(dyn.PlcTag);
                    if (dyn.Code != null) foreach (Match m in ScriptTag.Matches(dyn.Code)) useTag(m.Groups[1].Value);
                }
                foreach (var p in item.Interface) useTag(p.Value);
                foreach (HmiEvent e in item.Events) foreach (Match m in ScriptTag.Matches(e.Code ?? "")) useTag(m.Groups[1].Value);
            }
            foreach (HmiEvent e in screen.Events) foreach (Match m in ScriptTag.Matches(e.Code ?? "")) useTag(m.Groups[1].Value);
            foreach (HmiTag t in hmi.Tags.Where(t => screen.HmiTags.Contains(t.Name) && t.PlcData != null))
                screen.PlcTags.Add(t.PlcData);

            return new DocItem
            {
                Entry = new ExportEntry
                {
                    Category = "HMI screen", Plc = hmi.Name, Folder = folder, Name = Str(d, "Name") ?? Path.GetFileNameWithoutExtension(file),
                    Type = "Screen", XmlFile = Rel(exportDir, file)
                },
                Screen = screen
            };
        }

        static HmiItem ReadItem(Dictionary<string, object> it, DocHmi hmi)
        {
            var item = new HmiItem
            {
                Type = Str(it, "$type"),
                Name = Str(it, "Name"),
                // check box, radio button and list items keep their labels in SelectionItems
                Text = Text(it, "Text") ?? Join(AsList(Get(it, "SelectionItems")).Cast<object>().Select(s => Text(s as Dictionary<string, object>, "Text"))),
                ContainedType = Str(it, "ContainedType"),
                Screen = Str(it, "Screen") ?? Str(it, "ScreenName"),
                IoType = Str(it, "IOFieldType"),
                Format = Str(it, "OutputFormat"),
                ResourceList = Str(it, "ResourceList"),
                Graphic = Str(it, "Graphic"),
                AlarmFilter = Str(it, "Filter")
            };
            foreach (object o in AsList(Get(it, "Interface")))
            {
                var p = o as Dictionary<string, object>;
                if (p == null) continue;
                string name = Str(p, "PropertyName") ?? "?";
                string value = Str(p, "Value");
                if (value != null && value.StartsWith("<", StringComparison.Ordinal)) value = Plain(value);   // formatted text
                if (!string.IsNullOrEmpty(value)) item.Interface.Add(new KeyValuePair<string, string>(name, value));
                foreach (HmiDyn dyn in Dyns(p)) { dyn.Property = name; item.Dyns.Add(dyn); }
            }
            item.Dyns.AddRange(Dyns(it));
            item.Events.AddRange(Events(it, hmi));
            return item;
        }

        static IEnumerable<HmiDyn> Dyns(Dictionary<string, object> owner)
        {
            foreach (object o in AsList(Get(owner, "Dynamizations")))
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                string type = Str(d, "$type") ?? "";
                var dyn = new HmiDyn
                {
                    Property = Str(d, "PropertyName"),
                    Kind = type.Replace("Dynamization", ""),
                    Tag = Str(d, "Tag"),
                    PlcTag = Str(d, "PlcTag"),
                    ReadOnly = Str(d, "ReadOnly") == "True",
                    Code = Str(d, "ScriptCode"),
                    Globals = Globals(Str(d, "GlobalDefinitionAreaScriptCode")),
                };
                var trigger = Get(d, "Trigger") as Dictionary<string, object>;
                if (trigger != null)
                {
                    dyn.Trigger = Str(trigger, "Type");
                    var tags = AsList(Get(trigger, "Tags")).OfType<object>().Select(x => x as string ?? RefNameOf(x)).Where(x => x != null).ToList();
                    if (tags.Count > 0) dyn.Trigger += " (" + string.Join(", ", tags) + ")";
                }
                var converter = Get(d, "ValueConverter") as Dictionary<string, object>;
                if (converter != null) dyn.Mapping = Mapping(Get(converter, "MappingTable") as Dictionary<string, object>);
                yield return dyn;
            }
        }

        // "bit 3 = 0 -> Normally closed, bit 3 = 1 -> Normally open" or "500 -> #FFC0C0C0". The
        // table's ConditionType says which kind of entries apply (TIA also keeps entries of
        // another kind); those are only counted.
        static string Mapping(Dictionary<string, object> table)
        {
            if (table == null) return null;
            string type = Str(table, "ConditionType") ?? "";
            bool bitwise = type == "Singlebit" || type == "Bitmask";
            var parts = new List<string>();
            int other = 0;
            foreach (object o in AsList(Get(table, "Entries")))
            {
                var e = o as Dictionary<string, object>;
                if (e == null) continue;
                bool isBit = (Str(e, "$type") ?? "").Contains("Bitmask");
                if (isBit != bitwise || type == "None") { other++; continue; }
                string condition;
                if (isBit)
                {
                    long mask;
                    long.TryParse(Str(e, "Relevant"), out mask);
                    int bit = 0;
                    while (mask > 1 && (mask & 1) == 0) { mask >>= 1; bit++; }
                    condition = type == "Singlebit" && mask == 1
                        ? "bit " + bit + " = " + Str(e, "Condition")
                        : "mask 16#" + long.Parse(Str(e, "Relevant") ?? "0").ToString("X") + " = " + Str(e, "Condition");
                }
                else
                {
                    string from = Str(e, "From"), to = Str(e, "To");
                    condition = from == to ? from : from + ".." + to;
                    if (Str(e, "RangeType") != null && Str(e, "RangeType") != "Range") condition = Str(e, "RangeType") + " " + condition;
                }
                string value = Str(e, "Value") ?? (Get(e, "Value") is Dictionary<string, object> ? "(not readable in TIA Portal V18)" : "");
                if (Str(e, "Flashing") == "True") value += " (flashing" + (Str(e, "AlternateValue") != null ? " with " + Str(e, "AlternateValue") : "") + ")";
                parts.Add(condition + " -> " + value);
            }
            if (parts.Count == 0) return null;
            return string.Join(", ", parts) + (other > 0 ? " (" + other + " stored entries of another kind are not used)" : "");
        }

        static IEnumerable<HmiEvent> Events(Dictionary<string, object> owner, DocHmi hmi)
        {
            foreach (object o in AsList(Get(owner, "EventHandlers")))
            {
                var h = o as Dictionary<string, object>;
                if (h == null) continue;
                var script = Get(h, "Script") as Dictionary<string, object>;
                string code = script == null ? null : Str(script, "ScriptCode");
                if (string.IsNullOrEmpty(code)) continue;
                yield return new HmiEvent { Event = Str(h, "EventType") ?? "Event", Code = code, Globals = Globals(Str(script, "GlobalDefinitionAreaScriptCode")) };
            }
        }

        // The global definition area minus TIA's default comment: usually imports.
        static string Globals(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            var lines = s.Replace("\r\n", "\n").Split('\n').Where(l => !Regex.IsMatch(l.Trim(), @"^//\s*Insert definitions for .*here$") && l.Trim().Length > 0).ToList();
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }

        static void CountSkipped(object o, DocHmi hmi)
        {
            var d = o as Dictionary<string, object>;
            if (d != null)
            {
                if (d.ContainsKey("$skipped")) hmi.Skipped++;
                foreach (object v in d.Values) CountSkipped(v, hmi);
                return;
            }
            foreach (object v in AsList(o)) CountSkipped(v, hmi);
        }

        // Which screens use each HMI tag; which screens show which in a screen window.
        static void Link(DocHmi hmi)
        {
            var tags = new Dictionary<string, HmiTag>(StringComparer.OrdinalIgnoreCase);
            foreach (HmiTag t in hmi.Tags) if (t.Name != null) tags[t.Name] = t;
            var screens = new Dictionary<string, DocItem>(StringComparer.OrdinalIgnoreCase);
            foreach (DocItem s in hmi.Screens) screens[s.Name] = s;
            foreach (DocItem s in hmi.Screens)
            {
                foreach (string name in s.Screen.HmiTags) { HmiTag t; if (tags.TryGetValue(name, out t)) t.Screens.Add(s); }
                foreach (string shown in s.Screen.Items.Where(i => i.Screen != null).Select(i => i.Screen).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    DocItem target;
                    if (screens.TryGetValue(shown, out target) && !target.Screen.ShownIn.Contains(s)) target.Screen.ShownIn.Add(s);
                }
            }
        }

        // ------------------------------------------------------------------ JSON helpers

        static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        static IEnumerable AsList(object o)
        {
            return o as object[] ?? (o as ArrayList)?.ToArray() ?? (IEnumerable)new object[0];
        }

        // A plain value as text; null for objects, lists, errors and nulls.
        static string Str(Dictionary<string, object> d, string key)
        {
            object v = Get(d, key);
            if (v == null || v is Dictionary<string, object> || v is object[] || v is ArrayList) return null;
            if (v is bool) return (bool)v ? "True" : "False";
            if (v is IFormattable) return ((IFormattable)v).ToString(null, System.Globalization.CultureInfo.InvariantCulture);
            return v.ToString();
        }

        static string RefName(Dictionary<string, object> d, string key)
        {
            object v = Get(d, key);
            return v as string ?? RefNameOf(v);
        }

        static string RefNameOf(object v)
        {
            var r = v as Dictionary<string, object>;
            return r == null ? null : Str(r, "Name");
        }

        // First non-empty language of a MultilingualText, without the HTML markup.
        static string Text(Dictionary<string, object> d, string key)
        {
            var mt = Get(d, key) as Dictionary<string, object>;
            if (mt == null) return Str(d, key);
            foreach (object o in AsList(Get(mt, "Items")))
            {
                string t = Plain(Str(o as Dictionary<string, object>, "Text"));
                if (!string.IsNullOrEmpty(t)) return t;
            }
            return null;
        }

        static string Join(IEnumerable<string> texts)
        {
            var list = texts.Where(t => !string.IsNullOrEmpty(t)).ToList();
            return list.Count == 0 ? null : string.Join(" / ", list);
        }

        static string Plain(string html)
        {
            if (html == null) return null;
            string s = Regex.Replace(html, @"<br\s*/?>", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, "<[^>]+>", "");
            s = System.Net.WebUtility.HtmlDecode(s);
            return Regex.Replace(s, @"\s+", " ").Trim();
        }
    }
}
