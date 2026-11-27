// What the documents show for an HMI (WinCC Unified): an overview with the screen tree
// and the faceplate types, one page per screen, and the HMI tags with the screens and
// PLC data they connect.

using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaPortalExport.Docs
{
    static class HmiDocs
    {
        // Items whose main value comes from a tag are listed under "Values".
        const string ProcessValue = "ProcessValue";

        public static string ScreensAnchor(DocHmi hmi) { return DocText.Slug("hmi " + hmi.Name + " screen list"); }

        // ------------------------------------------------------------------ overview

        public static void Overview(DocHmi hmi, IDocOut o)
        {
            o.Heading(2, "HMI " + hmi.Label, DocText.Slug("HMI " + hmi.Name));
            int items = hmi.Screens.Sum(s => s.Screen.Items.Count);
            int linked = hmi.Tags.Count(t => t.PlcData != null);
            var hardware = new[] { hmi.DeviceType, hmi.OrderNumber }.Where(s => !string.IsNullOrEmpty(s)).ToList();
            string runsOn = string.IsNullOrEmpty(hmi.Device) ? "" :
                " on " + hmi.Device + (hardware.Count > 0 ? " (" + string.Join(", ", hardware) + ")" : "");
            o.Paragraph(Inline.Line(
                Inline.T("WinCC Unified" + runsOn + ". " + hmi.Screens.Count + " screens with " + items + " items, " + hmi.Tags.Count +
                         " HMI tags (" + linked + " connected to PLC tags). Each screen page lists what its items show or do: " +
                         "tag connections, scripts and faceplates. "),
                Inline.Link("HMI tags and where they are used", hmi.TagPage), Inline.T(".")));
            o.Note(Inline.Line(Inline.T(
                "TIA Portal V18 does not provide everything: global script modules (which scripts import functions from) " +
                "and the content of faceplate types can't be read, so a faceplate is shown with its type and connections only." +
                (hmi.Skipped > 0 ? " Some details make TIA Portal V18 stop when they are read (for example events on faceplate " +
                                   "connections); they were skipped and are marked \"$skipped\" in the JSON files." : ""))), false);

            o.Heading(3, "Screens", ScreensAnchor(hmi));
            var tree = new List<KeyValuePair<int, IList<Inline>>>();
            string[] last = new string[0];
            foreach (DocItem s in hmi.Screens.OrderBy(s => s.Entry.Folder, StringComparer.OrdinalIgnoreCase))
            {
                string[] parts = s.Entry.Folder.Length == 0 ? new string[0] : s.Entry.Folder.Split('/');
                int same = 0;
                while (same < parts.Length && same < last.Length && parts[same] == last[same]) same++;
                for (int d = same; d < parts.Length; d++)
                    tree.Add(new KeyValuePair<int, IList<Inline>>(d, Inline.Line(Inline.T(parts[d] + "/"))));
                last = parts;
                tree.Add(new KeyValuePair<int, IList<Inline>>(parts.Length, Inline.Line(Inline.Link(s.Name, s), Inline.T(" " + Summary(s.Screen)))));
            }
            o.Tree(tree);

            var faceplates = hmi.Screens.SelectMany(s => s.Screen.Items.Where(i => i.ContainedType != null).Select(i => new { Screen = s, Item = i }))
                                        .GroupBy(x => TypeName(x.Item.ContainedType)).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
            if (faceplates.Count > 0)
            {
                o.Heading(3, "Faceplate types", DocText.Slug("hmi " + hmi.Name + " faceplates"));
                o.Table(new[] { "Faceplate type", "Version", "Instances", "Used on" },
                    faceplates.Select(g => (IList<Inline>)new List<Inline>
                    {
                        Inline.T(g.Key),
                        Inline.T(string.Join(", ", g.Select(x => TypeVersion(x.Item.ContainedType)).Distinct().OrderBy(v => v))),
                        Inline.T(g.Count().ToString())
                    }.Concat(new[] { LinkCell(g.Select(x => x.Screen).Distinct(), 8) }).ToList()).ToList());
            }
        }

        static string Summary(HmiScreen s)
        {
            var parts = new List<string> { Count(s.Items.Count, "item") };
            int fp = s.Items.Count(i => i.ContainedType != null);
            if (fp > 0) parts.Add(Count(fp, "faceplate"));
            int values = s.Items.Count(i => i.Dyns.Any(d => d.Property == ProcessValue && d.Tag != null) && i.ContainedType == null);
            if (values > 0) parts.Add(Count(values, "value"));
            int scripts = s.Events.Count + s.Items.Sum(i => i.Events.Count + i.Dyns.Count(d => d.Code != null));
            if (scripts > 0) parts.Add(Count(scripts, "script"));
            return "(" + string.Join(", ", parts) + ")";
        }

        static string Count(int n, string word) { return n + " " + word + (n == 1 ? "" : "s"); }

        // "V0.0.12\Measurement" -> "Measurement", "V0.0.12"
        static string TypeName(string contained)
        {
            int i = contained.IndexOf('\\');
            return i >= 0 ? contained.Substring(i + 1) : contained;
        }

        static string TypeVersion(string contained)
        {
            int i = contained.IndexOf('\\');
            return i >= 0 ? contained.Substring(0, i) : "";
        }

        // ------------------------------------------------------------------ screen page

        public static void ScreenPage(DocHmi hmi, DocItem page, IDocOut o, Func<string, DocItem> resolve)
        {
            HmiScreen s = page.Screen;
            var screens = new Dictionary<string, DocItem>(StringComparer.OrdinalIgnoreCase);
            foreach (DocItem x in hmi.Screens) screens[x.Name] = x;

            o.BeginPage(page);
            o.Heading(1, page.Heading, page.Anchor);

            var facts = new List<KeyValuePair<string, IList<Inline>>>();
            Action<string, IList<Inline>> add = (k, v) => facts.Add(new KeyValuePair<string, IList<Inline>>(k, v));
            add("HMI", Inline.Line(Inline.T(hmi.Label)));
            add("Folder", Inline.Line(Inline.T(page.Entry.Folder.Length == 0 ? "(top level)" : page.Entry.Folder.Replace("/", " / "))));
            if (s.Number != null && s.Number != "0") add("Screen number", Inline.Line(Inline.T(s.Number)));
            if (s.Size != null) add("Size", Inline.Line(Inline.T(s.Size)));
            add("Items", Inline.Line(Inline.T(ItemCounts(s))));
            var shows = s.Items.Where(i => i.Screen != null).Select(i => i.Screen).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (shows.Count > 0) add("Shows screens", ScreenLinks(shows, screens));
            if (s.ShownIn.Count > 0) add("Shown in", LinkCell(s.ShownIn, 20).AsList());
            var data = s.PlcTags.Select(resolve).Where(b => b != null).Distinct().OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (data.Count > 0) add("PLC data", Links(data, 40));
            add("Export", Inline.Line(Inline.Code(page.Entry.XmlFile.Replace('\\', '/'))));
            o.Facts(facts);

            if (s.Events.Count > 0)
            {
                o.Heading(2, "Screen events");
                foreach (HmiEvent e in s.Events) { o.Heading(3, e.Event); o.Code(Script(e.Globals, e.Code), null, "js"); }
            }

            Faceplates(s, o);
            Values(s, o);
            Events(s, o);
            Dynamics(s, o);

            var windows = s.Items.Where(i => i.Screen != null).ToList();
            if (windows.Count > 0)
            {
                o.Heading(2, "Screen windows");
                o.Table(new[] { "Item", "Shows screen" },
                    windows.Select(w => (IList<Inline>)Inline.Line(Inline.T(w.Name), ScreenLink(w.Screen, screens))).ToList());
            }

            var alarms = s.Items.Where(i => i.Type == "HmiAlarmControl").ToList();
            if (alarms.Count > 0)
            {
                o.Heading(2, "Alarm views");
                o.Table(new[] { "Item", "Filter" }, alarms.Select(a => (IList<Inline>)Inline.Line(Inline.T(a.Name), Inline.Code(a.AlarmFilter ?? ""))).ToList());
            }

            var texts = s.Items.Where(i => i.Type == "HmiTextBox" && !string.IsNullOrEmpty(i.Text) && i.Dyns.Count == 0).ToList();
            if (texts.Count > 0)
            {
                o.Heading(2, "Texts");
                o.Paragraph(Inline.Line(Inline.T(string.Join(" | ", texts.Select(t => t.Text).Distinct()))));
            }
            o.EndPage();
        }

        static string ItemCounts(HmiScreen s)
        {
            var counts = s.Items.GroupBy(i => KindName(i.Type)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
                                .Select(g => g.Count() + " " + g.Key).ToList();
            return s.Items.Count + (counts.Count > 0 ? ": " + string.Join(", ", counts) : "");
        }

        static void Faceplates(HmiScreen s, IDocOut o)
        {
            var fps = s.Items.Where(i => i.ContainedType != null).ToList();
            if (fps.Count == 0) return;
            o.Heading(2, "Faceplates");
            o.Table(new[] { "Item", "Faceplate", "Connections" },
                fps.Select(f => (IList<Inline>)Inline.Line(
                    Inline.T(f.Name),
                    Inline.T(TypeName(f.ContainedType) + " " + TypeVersion(f.ContainedType)),
                    Inline.T(string.Join("; ", f.Interface.Select(p => p.Key + " = " + p.Value)
                        .Concat(f.Dyns.Select(d => (d.Property ?? "?") + " <- " + Source(d))))))).ToList());
            foreach (HmiItem f in fps.Where(f => f.Events.Count > 0))
                foreach (HmiEvent e in f.Events)
                {
                    o.Heading(3, "Faceplate " + f.Name + ": " + e.Event);
                    o.Code(Script(e.Globals, e.Code), null, "js");
                }
        }

        static void Values(HmiScreen s, IDocOut o)
        {
            var rows = new List<IList<Inline>>();
            foreach (HmiItem i in s.Items.Where(i => i.ContainedType == null))
                foreach (HmiDyn d in i.Dyns.Where(d => d.Property == ProcessValue))
                    rows.Add(Inline.Line(Inline.T(i.Name), Inline.T(KindName(i.Type)), Inline.T(d.Kind == "Tag" ? d.Tag : "script"),
                        Inline.T(d.PlcTag ?? ""), Inline.T(Access(i, d)),
                        Inline.T(string.Join("; ", new[] { i.Format, i.ResourceList != null ? "texts from " + i.ResourceList : null, d.Mapping,
                                                           Selection(i) && i.Text != null ? "\"" + i.Text + "\"" : null }
                                                       .Where(x => !string.IsNullOrEmpty(x))))));
            if (rows.Count == 0) return;
            o.Heading(2, "Values");
            o.Table(new[] { "Item", "Kind", "HMI tag", "PLC tag", "Access", "Format / values" }, rows);
        }

        // Check boxes and radio buttons: their label belongs with the value they set.
        static bool Selection(HmiItem i)
        {
            return i.Type != null && (i.Type.Contains("CheckBox") || i.Type.Contains("RadioButton"));
        }

        static string Access(HmiItem i, HmiDyn d)
        {
            if (i.IoType == "Output" || d.ReadOnly) return "read";
            if (i.IoType == "Input") return "write";
            return "read/write";
        }

        static void Events(HmiScreen s, IDocOut o)
        {
            var items = s.Items.Where(i => i.ContainedType == null && i.Events.Count > 0).ToList();
            if (items.Count == 0) return;
            o.Heading(2, "Buttons and other events");
            foreach (HmiItem i in items)
                foreach (HmiEvent e in i.Events)
                {
                    o.Heading(3, KindName(i.Type) + " " + i.Name + (string.IsNullOrEmpty(i.Text) ? "" : " \"" + i.Text + "\"") + ": " + e.Event);
                    o.Code(Script(e.Globals, e.Code), null, "js");
                }
        }

        static void Dynamics(HmiScreen s, IDocOut o)
        {
            var list = s.Items.Where(i => i.ContainedType == null)
                              .SelectMany(i => i.Dyns.Where(d => d.Property != ProcessValue).Select(d => new { Item = i, Dyn = d })).ToList();
            if (list.Count == 0) return;
            o.Heading(2, "Dynamic properties");
            o.Table(new[] { "Item", "Property", "Source", "Values" },
                list.Select(x => (IList<Inline>)Inline.Line(Inline.T(x.Item.Name), Inline.T(x.Dyn.Property ?? ""), Inline.T(Source(x.Dyn)),
                                                            Inline.T(x.Dyn.Mapping ?? ""))).ToList());
            foreach (var x in list.Where(x => x.Dyn.Code != null))
            {
                o.Heading(3, x.Item.Name + "." + x.Dyn.Property + " (script" + (x.Dyn.Trigger != null ? ", trigger " + x.Dyn.Trigger : "") + ")");
                o.Code(Script(x.Dyn.Globals, x.Dyn.Code), null, "js");
            }
        }

        static string Source(HmiDyn d)
        {
            if (d.Kind == "Tag") return "tag " + d.Tag + (string.IsNullOrEmpty(d.PlcTag) ? "" : " (PLC " + d.PlcTag + ")");
            if (d.Code != null) return "script" + (d.Trigger != null ? ", trigger " + d.Trigger : "");
            return (d.Kind ?? "?").ToLowerInvariant();
        }

        static List<string> Script(string globals, string code)
        {
            var lines = new List<string>();
            if (!string.IsNullOrEmpty(globals))
            {
                lines.AddRange(globals.Split('\n').Select(l => l.TrimEnd('\r')));
                lines.Add("");
            }
            lines.AddRange((code ?? "").Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).SkipWhile(l => l.Length == 0));
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
            return lines;
        }

        static string KindName(string type)
        {
            switch (type)
            {
                case "HmiIOField": return "I/O field";
                case "HmiSymbolicIOField": return "Symbolic I/O field";
                case "HmiFaceplateContainer": return "Faceplate";
                case "HmiTextBox": return "Text box";
                case "HmiScreenWindow": return "Screen window";
                case "HmiGraphicView": return "Graphic view";
                case "HmiToggleSwitch": return "Toggle switch";
                case "HmiCheckBoxGroup": return "Check box group";
                case "HmiAlarmControl": return "Alarm view";
                case "HmiCircularArc": return "Circular arc";
                case "HmiWebControl": return "Web control";
                case "HmiSystemDiagnosisControl": return "System diagnosis view";
                default: return type != null && type.StartsWith("Hmi", StringComparison.Ordinal) ? type.Substring(3) : type ?? "?";
            }
        }

        // ------------------------------------------------------------------ tag page

        public static void TagPage(DocHmi hmi, IDocOut o, Func<string, DocItem> resolve)
        {
            DocItem page = hmi.TagPage;
            o.BeginPage(page);
            o.Heading(1, page.Heading, page.Anchor);
            int used = hmi.Tags.Count(t => t.Screens.Count > 0);
            o.Paragraph(Inline.Line(Inline.T(hmi.Tags.Count + " HMI tags, " + hmi.Tags.Count(t => t.PlcData != null) +
                " connected to PLC tags, " + used + " used on screens (directly, in scripts or as faceplate connections). " +
                "Screens can also connect PLC tags without an HMI tag; those are listed on the screen pages.")));
            o.Table(new[] { "HMI tag", "Data type", "PLC tag or address", "Tag table", "Used on screens" },
                hmi.Tags.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Select(t => (IList<Inline>)Inline.Line(
                    Inline.T(t.Name), Inline.T(t.DataType ?? ""), PlcTagInline(t.PlcData, resolve), Inline.T(t.Table ?? ""),
                    LinkCell(t.Screens, 10))).ToList());
            o.EndPage();
        }

        // "Tank_DB.Level.Max" or "%DB800.DBX0.0 (Pump_1)", linked to the data block.
        static Inline PlcTagInline(string plcData, Func<string, DocItem> resolve)
        {
            if (string.IsNullOrEmpty(plcData)) return Inline.T("");
            DocItem block = resolve(plcData);
            if (block == null) return Inline.T(plcData);
            return plcData.StartsWith("%", StringComparison.Ordinal)
                ? Inline.Group(new[] { Inline.T(plcData + " ("), Inline.Link(block.Name, block), Inline.T(")") })
                : Inline.Link(plcData, block);
        }

        // ------------------------------------------------------------------ links

        public static IList<Inline> Links(IEnumerable<DocItem> items, int max)
        {
            var list = new List<Inline>();
            var all = items.ToList();
            foreach (DocItem i in all.Take(max))
            {
                if (list.Count > 0) list.Add(Inline.T(", "));
                list.Add(Inline.Link(i.IsBlock ? i.Heading : i.Name, i));
            }
            if (all.Count > max) list.Add(Inline.T(" and " + (all.Count - max) + " more"));
            return list;
        }

        // Links to items, as one table cell.
        static Inline LinkCell(IEnumerable<DocItem> items, int max)
        {
            return Inline.Group(Links(items, max));
        }

        static IList<Inline> ScreenLinks(IEnumerable<string> names, Dictionary<string, DocItem> screens)
        {
            var list = new List<Inline>();
            foreach (string n in names)
            {
                if (list.Count > 0) list.Add(Inline.T(", "));
                list.Add(ScreenLink(n, screens));
            }
            return list;
        }

        static Inline ScreenLink(string name, Dictionary<string, DocItem> screens)
        {
            DocItem target;
            return screens.TryGetValue(name, out target) ? Inline.Link(name, target) : Inline.T(name);
        }

        static IList<Inline> AsList(this Inline i) { return new List<Inline> { i }; }
    }
}
