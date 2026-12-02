// Alarm texts and text lists in the documents, from the CSV files the exporter writes:
//   <out>\<PLC>\Alarms\TextLists - TextList.csv, TextLists - TextListEntry.csv   PLC text lists
//   <out>\<PLC>\Alarms\AlarmTexts.csv     alarm instances (class only where an instance sets its own)
//   <out>\ProjectTexts.csv                every text of the project: alarm texts of FBs and of each
//                                         instance, HMI text lists, ...
// Pages: "PLC text lists of <PLC>", "PLC alarms of <PLC>", "HMI text lists"; block pages get an
// "Alarms" table. An alarm text's associated values are shown as {#POSITION}.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaPortalExport.Docs
{
    class PlcTextList
    {
        public string Name, Range, Comment;
        public string[] Languages = new string[0];      // "en-US", "fi-FI"
        public readonly List<string[]> Entries = new List<string[]>();   // From, To, text per language
    }

    class PlcAlarmText
    {
        public string Alarm;                // "Alarm_1", or "Motor1\Alarm_1" in a multi-instance
        public string Text, Info, Class;
        public readonly SortedDictionary<int, string> Additional = new SortedDictionary<int, string>();
    }

    class HmiTextList
    {
        public string Device, Name;
        public readonly List<KeyValuePair<int, string>> Entries = new List<KeyValuePair<int, string>>();
    }

    static class TextsDocs
    {
        const string Inherited = "### Inherited from Type ###";
        static readonly Regex Field = new Regex("<field ref=\"(\\d+)\"\\s*/>");
        static readonly Regex EntryNumber = new Regex(@"_(\d+)$");

        // ------------------------------------------------------------------ reading

        public static void Read(DocProject p)
        {
            foreach (DocPlc plc in p.Plcs)
            {
                string dir = Path.Combine(p.ExportDir, Util.Safe(plc.Name), "Alarms");
                List<PlcTextList> lists = ReadTextLists(dir);
                if (lists.Count > 0)
                    plc.TextListPage = new DocItem
                    {
                        Entry = new ExportEntry { Category = "Text lists", Plc = plc.Name, Name = "Text lists", Type = "Text lists" },
                        TextLists = lists,
                        PresetPath = Util.Safe(plc.Name) + "/Alarms/Text lists.md",
                    };
            }
            string texts = Path.Combine(p.ExportDir, "ProjectTexts.csv");
            if (!File.Exists(texts)) return;
            List<string[]> rows = XlsxText.ReadCsv(texts);
            if (rows.Count < 2) return;
            string[] header = rows[0];
            int path = Array.IndexOf(header, "ViewPath");
            int text = Array.FindIndex(header, h => h.EndsWith("*", StringComparison.Ordinal));
            if (path < 0 || text < 0) return;
            var refs = new Dictionary<int, int>();          // field number -> column
            for (int i = 0; i < header.Length; i++)
            {
                Match m = Regex.Match(header[i], "^ref=\"(\\d+)\"$");
                if (m.Success) refs[int.Parse(m.Groups[1].Value)] = i;
            }
            Func<string[], string> textOf = r =>
            {
                string s = text < r.Length ? r[text] : "";
                return Field.Replace(s, m =>
                {
                    int col;
                    string sub = refs.TryGetValue(int.Parse(m.Groups[1].Value), out col) && col < r.Length ? r[col] : "";
                    sub = sub.Trim().TrimStart('<').TrimEnd('>').Replace("Tag: ", "");
                    return "{" + (sub.Length > 0 ? sub : "?") + "}";
                }).Trim();
            };
            ReadAlarms(p, rows.Skip(1).Where(r => r[0] == "<FormattedUserAlarmTextCategory>" && path < r.Length), path, textOf);
            ReadHmiTextLists(p, rows.Skip(1).Where(r => r[0] == "<HMI runtime>" && path < r.Length), path, textOf);
        }

        static List<PlcTextList> ReadTextLists(string dir)
        {
            var lists = new List<PlcTextList>();
            string listFile = Path.Combine(dir, "TextLists - TextList.csv"), entryFile = Path.Combine(dir, "TextLists - TextListEntry.csv");
            if (!File.Exists(listFile)) return lists;
            List<string[]> rows = XlsxText.ReadCsv(listFile);
            var byName = new Dictionary<string, PlcTextList>(StringComparer.OrdinalIgnoreCase);
            if (rows.Count > 0)
            {
                string[] h = rows[0];
                int comment = Array.FindIndex(h, x => x.StartsWith("Comment", StringComparison.Ordinal));
                foreach (string[] r in rows.Skip(1).Where(r => r.Length > 0 && r[0].Length > 0))
                {
                    var l = new PlcTextList { Name = r[0], Range = r.Length > 1 ? r[1] : "", Comment = comment >= 0 && comment < r.Length ? Value(r[comment]) : null };
                    lists.Add(l);
                    byName[l.Name] = l;
                }
            }
            if (File.Exists(entryFile))
            {
                List<string[]> entries = XlsxText.ReadCsv(entryFile);
                if (entries.Count > 0)
                {
                    string[] h = entries[0];
                    var langs = Enumerable.Range(0, h.Length).Where(i => h[i].StartsWith("Text [", StringComparison.Ordinal)).ToList();
                    string[] names = langs.Select(i => h[i].Substring(6).TrimEnd(']')).ToArray();
                    foreach (string[] r in entries.Skip(1).Where(r => r.Length > 2))
                    {
                        PlcTextList l;
                        if (!byName.TryGetValue(r[0], out l)) continue;
                        l.Languages = names;
                        l.Entries.Add(new[] { r[1], r[2] }.Concat(langs.Select(i => i < r.Length ? Value(r[i]) ?? "" : "")).ToArray());
                    }
                }
            }
            return lists;
        }

        static string Value(string s) { return s == "<No value>" ? null : s; }

        // <project>\<PLC>\Program blocks\<folders>\<block>\<alarm (path)>\<Alarm text | Info text | Additional text n>
        static void ReadAlarms(DocProject p, IEnumerable<string[]> rows, int pathCol, Func<string[], string> textOf)
        {
            foreach (string[] r in rows)
            {
                string[] parts = r[pathCol].Split('\\');
                if (parts.Length < 5) continue;
                DocPlc plc = p.Plcs.FirstOrDefault(x => string.Equals(x.Name, parts[1], StringComparison.OrdinalIgnoreCase));
                if (plc == null) continue;
                var byName = plc.Blocks.ToDictionary(b => b.Name, b => b, StringComparer.OrdinalIgnoreCase);
                int at = Enumerable.Range(3, Math.Max(0, parts.Length - 5)).Where(i => byName.ContainsKey(parts[i])).DefaultIfEmpty(-1).First();
                if (at < 0) continue;
                DocItem block = byName[parts[at]];
                string alarm = string.Join("\\", parts.Skip(at + 1).Take(parts.Length - at - 2));
                string kind = parts[parts.Length - 1];
                if (block.Alarms == null) block.Alarms = new List<PlcAlarmText>();
                PlcAlarmText a = block.Alarms.FirstOrDefault(x => x.Alarm == alarm);
                if (a == null) block.Alarms.Add(a = new PlcAlarmText { Alarm = alarm });
                string t = textOf(r);
                if (kind == "Alarm text") a.Text = t;
                else if (kind == "Info text") a.Info = t;
                else
                {
                    Match m = Regex.Match(kind, @"^Additional text (\d+)$");
                    if (m.Success && t.Length > 0) a.Additional[int.Parse(m.Groups[1].Value)] = t;
                }
            }
            // An instance's own alarm class (otherwise the class is set in the FB, which TIA Portal V18 does not export).
            foreach (DocPlc plc in p.Plcs)
            {
                string file = Path.Combine(p.ExportDir, Util.Safe(plc.Name), "Alarms", "AlarmTexts.csv");
                if (!File.Exists(file)) continue;
                var byName = plc.Blocks.ToDictionary(b => b.Name, b => b, StringComparer.OrdinalIgnoreCase);
                foreach (string[] r in XlsxText.ReadCsv(file).Skip(1).Where(r => r.Length > 2 && r[2].Length > 0 && r[2] != Inherited))
                {
                    DocItem block;
                    if (!byName.TryGetValue(r[0], out block)) continue;
                    if (block.Alarms == null) block.Alarms = new List<PlcAlarmText>();
                    PlcAlarmText a = block.Alarms.FirstOrDefault(x => x.Alarm == r[1]);
                    if (a == null) block.Alarms.Add(a = new PlcAlarmText { Alarm = r[1] });
                    a.Class = r[2];
                }
            }
            foreach (DocPlc plc in p.Plcs.Where(x => x.Blocks.Any(b => b.Alarms != null)))
            {
                foreach (DocItem b in plc.Blocks.Where(b => b.Alarms != null))
                    b.Alarms.Sort((x, y) => string.Compare(x.Alarm, y.Alarm, StringComparison.OrdinalIgnoreCase));
                plc.AlarmPage = new DocItem
                {
                    Entry = new ExportEntry { Category = "Alarms", Plc = plc.Name, Name = "Alarms", Type = "Alarms" },
                    PresetPath = Util.Safe(plc.Name) + "/Alarms/Alarms.md",
                };
            }
        }

        // <project>\<HMI>\Text and graphic lists\<list>\Text_list_entry_<n>\Text; TIA's own lists (SystemTextList_...) are left out.
        static void ReadHmiTextLists(DocProject p, IEnumerable<string[]> rows, int pathCol, Func<string[], string> textOf)
        {
            var lists = new Dictionary<string, HmiTextList>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] r in rows)
            {
                string[] parts = r[pathCol].Split('\\');
                if (parts.Length != 6 || parts[2] != "Text and graphic lists" || parts[5] != "Text") continue;
                if (parts[3].StartsWith("SystemTextList_", StringComparison.Ordinal)) continue;
                HmiTextList l;
                string key = parts[1] + "\\" + parts[3];
                if (!lists.TryGetValue(key, out l)) lists[key] = l = new HmiTextList { Device = parts[1], Name = parts[3] };
                Match m = EntryNumber.Match(parts[4]);
                l.Entries.Add(new KeyValuePair<int, string>(m.Success ? int.Parse(m.Groups[1].Value) : 0, textOf(r)));
            }
            if (lists.Count == 0 || p.Plcs.Count == 0) return;
            foreach (HmiTextList l in lists.Values) l.Entries.Sort((a, b) => a.Key.CompareTo(b.Key));
            p.HmiTextListPage = new DocItem
            {
                Entry = new ExportEntry { Category = "HMI text lists", Plc = "", Name = "HMI text lists", Type = "HMI text lists" },
                HmiTextLists = lists.Values.OrderBy(l => l.Device, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                PresetPath = "HMI/Text lists.md",
            };
        }

        // ------------------------------------------------------------------ pages

        public static void TextListPage(DocItem page, IDocOut o)
        {
            o.BeginPage(page);
            o.Heading(1, page.Heading, page.Anchor);
            o.Paragraph(Inline.Line(Inline.T(page.TextLists.Count + " text lists. PLC alarm texts show an entry by the value of a tag " +
                "(\"Decimal\": a value or range of values, \"Bit\": a bit number).")));
            foreach (PlcTextList l in page.TextLists)
            {
                o.Heading(2, l.Name);
                o.Paragraph(Inline.Line(Inline.T(l.Range + ", " + l.Entries.Count + " entries" + (string.IsNullOrEmpty(l.Comment) ? "." : ". " + l.Comment))));
                if (l.Entries.Count == 0) continue;
                bool range = l.Entries.Any(e => e[0] != e[1]);
                o.Table(new[] { range ? "Values" : "Value" }.Concat(l.Languages).ToList(),
                    l.Entries.Select(e => (IList<Inline>)new[] { Inline.T(e[0] == e[1] ? e[0] : e[0] + " .. " + e[1]) }
                        .Concat(e.Skip(2).Select(Inline.T)).ToList()).ToList());
            }
            o.EndPage();
        }

        public static void AlarmPage(DocPlc plc, DocItem page, IDocOut o)
        {
            o.BeginPage(page);
            o.Heading(1, page.Heading, page.Anchor);
            var blocks = plc.Blocks.Where(b => b.Alarms != null).ToList();
            var fbs = blocks.Where(b => b.Entry.Type == "FB").ToList();
            var instances = blocks.Where(b => b.Entry.Type != "FB").ToList();
            o.Paragraph(Inline.Line(Inline.T("Alarm texts of the PLC alarms (Program_Alarm and similar), from TIA Portal's project texts: " +
                "first as each FB defines them, then as each instance DB shows them. {#name} is an associated value, filled in when " +
                "the alarm comes. The alarm class is shown only where an instance sets its own; the class an FB sets, and the alarm " +
                "numbers, are not in what TIA Portal V18 exports.")));
            if (fbs.Count > 0)
            {
                o.Heading(2, "Alarms defined in FBs");
                o.Table(new[] { "FB", "Alarm", "Alarm text", "Info text", "Additional texts" },
                    fbs.SelectMany(b => b.Alarms.Select(a => Row(Inline.Link(b.Name, b), a, false))).ToList());
            }
            if (instances.Count > 0)
            {
                o.Heading(2, "Alarms of each instance");
                o.Table(new[] { "Instance DB", "Alarm", "Alarm text", "Info text", "Additional texts", "Class" },
                    instances.SelectMany(b => b.Alarms.Select(a => Row(Inline.Link(b.Name, b), a, true))).ToList());
            }
            o.EndPage();
        }

        static IList<Inline> Row(Inline block, PlcAlarmText a, bool withClass)
        {
            var row = new List<Inline> { block, Inline.Code(a.Alarm), Inline.T(a.Text ?? ""), Inline.T(a.Info ?? ""),
                                         Inline.T(string.Join(" / ", a.Additional.Select(kv => kv.Key + ": " + kv.Value))) };
            if (withClass) row.Add(Inline.T(a.Class ?? ""));
            return row;
        }

        // A block page: the alarms of an FB, or of an instance DB.
        public static void BlockAlarms(DocItem b, IDocOut o)
        {
            if (b.Alarms == null || b.Alarms.Count == 0) return;
            o.Heading(2, "Alarms");
            bool instance = b.Entry.Type != "FB";
            o.Table(new[] { "Alarm", "Alarm text", "Info text", "Additional texts" }.Concat(instance ? new[] { "Class" } : new string[0]).ToList(),
                b.Alarms.Select(a => (IList<Inline>)Row(null, a, instance).Skip(1).ToList()).ToList());
        }

        public static void HmiTextListPage(DocItem page, IDocOut o)
        {
            o.BeginPage(page);
            o.Heading(1, page.Heading, page.Anchor);
            o.Paragraph(Inline.Line(Inline.T("Text lists of the HMI devices, from TIA Portal's project texts. The entries are in their order " +
                "in TIA Portal; the value each entry stands for is not in the project texts.")));
            foreach (var device in page.HmiTextLists.GroupBy(l => l.Device))
            {
                o.Heading(2, device.Key);
                foreach (HmiTextList l in device)
                {
                    o.Heading(3, l.Name);
                    o.Table(new[] { "Entry", "Text" }, l.Entries.Select(e => (IList<Inline>)Inline.Line(Inline.T(e.Key.ToString()), Inline.T(e.Value))).ToList());
                }
            }
            o.EndPage();
        }
    }
}
