// What the documents show: an overview (program structure, block lists, hardware,
// notation) and one page per block, PLC data type and tag table.

using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaPortalExport.Docs
{
    static class DocContent
    {
        public const string NotationAnchor = "how-fbd-and-lad-networks-are-shown";
        public const string HardwareAnchor = "hardware";
        public const string NotConvertedAnchor = "networks-that-are-not-converted";

        static Dictionary<string, DocItem> allBlocks;

        public static void Write(DocProject p, IDocOut o)
        {
            allBlocks = new Dictionary<string, DocItem>(System.StringComparer.OrdinalIgnoreCase);
            foreach (DocItem b in p.Plcs.SelectMany(x => x.Blocks)) allBlocks[b.Name] = b;

            Overview(p, o);
            foreach (DocPlc plc in p.Plcs)
            {
                if (plc.Blocks.Count > 0) o.Section(plc.Name + ": program blocks", Anchor(plc, "blocks"));
                foreach (DocItem b in plc.Blocks) ItemPage(plc, b, o);
                if (plc.Types.Count > 0) o.Section(plc.Name + ": PLC data types", Anchor(plc, "types"));
                foreach (DocItem t in plc.Types) ItemPage(plc, t, o);
                if (plc.TagTables.Count > 0) o.Section(plc.Name + ": tag tables", Anchor(plc, "tags"));
                foreach (DocItem t in plc.TagTables) ItemPage(plc, t, o);
                if (plc.TextListPage != null || plc.AlarmPage != null) o.Section(plc.Name + ": alarms and text lists", Anchor(plc, "alarms"));
                if (plc.AlarmPage != null) TextsDocs.AlarmPage(plc, plc.AlarmPage, o);
                if (plc.TextListPage != null) TextsDocs.TextListPage(plc.TextListPage, o);
            }
            if (p.HmiTextListPage != null)
            {
                o.Section("HMI text lists", DocText.Slug("hmi text lists"));
                TextsDocs.HmiTextListPage(p.HmiTextListPage, o);
            }
            foreach (DocHmi hmi in p.Hmis)
            {
                o.Section(hmi.Label + ": HMI screens", DocText.Slug("hmi " + hmi.Name + " screens"));
                Func<string, DocItem> resolve = data => DocReader.PlcBlockOf(p, data);
                foreach (DocItem s in hmi.Screens) HmiDocs.ScreenPage(hmi, s, o, resolve);
                o.Section(hmi.Label + ": HMI tags", DocText.Slug("hmi " + hmi.Name + " tags"));
                HmiDocs.TagPage(hmi, o, resolve);
            }
        }

        public static string Anchor(DocPlc plc, string part) { return DocText.Slug("plc " + plc.Name + " " + part); }

        static Dictionary<string, DocItem> BlocksByName(DocPlc plc)
        {
            var byName = new Dictionary<string, DocItem>(System.StringComparer.OrdinalIgnoreCase);
            foreach (DocItem b in plc.Blocks) byName[b.Name] = b;
            return byName;
        }

        // ------------------------------------------------------------------ overview

        static void Overview(DocProject p, IDocOut o)
        {
            o.BeginPage(null);
            o.Heading(1, p.Name);
            var about = new List<Inline>();
            about.Add(Inline.T("TIA Portal " + (p.TiaVersion ?? "V18") + " project" +
                               (p.ExportedAt != null ? ", exported " + p.ExportedAt : "") + ". " +
                               "This documentation is made from the export by TiaPortalExport. FBD and LAD networks are shown as SCL-like text, see "));
            about.Add(Inline.ToOverview("how FBD and LAD networks are shown", NotationAnchor));
            about.Add(Inline.T(". The engineer checks changes in TIA Portal; this text is for reading only."));
            o.Paragraph(about);

            foreach (DocPlc plc in p.Plcs)
            {
                o.Heading(2, "PLC " + plc.Name, DocText.Slug("PLC " + plc.Name));
                o.Paragraph(Inline.Line(Inline.T(Counts(plc))));
                CallTree(plc, o);
                BlockList(plc, o);
                if (plc.Types.Count > 0)
                {
                    o.Heading(3, "PLC data types", Anchor(plc, "data types"));
                    o.Table(new[] { "Folder", "PLC data type", "Title / comment" },
                        plc.Types.Select(t => (IList<Inline>)Inline.Line(Inline.T(t.Entry.Folder), Inline.Link(t.Name, t), Inline.T(Summary(t)))).ToList());
                }
                if (plc.TagTables.Count > 0)
                {
                    o.Heading(3, "Tag tables", Anchor(plc, "tag tables"));
                    o.Table(new[] { "Tag table", "Tags", "User constants" },
                        plc.TagTables.Select(t => (IList<Inline>)Inline.Line(Inline.Link(t.Name, t),
                            Inline.T(t.Tags == null ? "" : t.Tags.Count.ToString()),
                            Inline.T(t.Constants == null ? "" : t.Constants.Count.ToString()))).ToList());
                }
                var texts = new List<Inline>();
                if (plc.AlarmPage != null) texts.Add(Inline.Link("PLC alarms", plc.AlarmPage));
                if (plc.TextListPage != null) texts.AddRange(new[] { Inline.T(texts.Count > 0 ? ", " : ""), Inline.Link("PLC text lists (" + plc.TextListPage.TextLists.Count + ")", plc.TextListPage) });
                if (p.HmiTextListPage != null && p.Plcs.IndexOf(plc) == 0)
                    texts.AddRange(new[] { Inline.T(texts.Count > 0 ? ", " : ""), Inline.Link("HMI text lists (" + p.HmiTextListPage.HmiTextLists.Count + ")", p.HmiTextListPage) });
                if (texts.Count > 0)
                {
                    o.Heading(3, "Alarms and text lists", Anchor(plc, "alarm texts"));
                    o.Paragraph(texts.Concat(new[] { Inline.T(".") }).ToList());
                }
            }

            foreach (DocHmi hmi in p.Hmis) HmiDocs.Overview(hmi, o);
            if (p.Hardware != null) Hardware(p.Hardware, o);
            Notation(o);
            NotConverted(p, o);
            o.EndPage();
        }

        static string Counts(DocPlc plc)
        {
            var kinds = plc.Blocks.GroupBy(b => b.Kind).OrderBy(g => KindOrder(g.Key))
                               .Select(g => g.Count() + " " + g.Key).ToList();
            string s = plc.Blocks.Count + " blocks" + (kinds.Count > 0 ? " (" + string.Join(", ", kinds) + ")" : "") +
                       ", " + plc.Types.Count + " PLC data types, " + plc.TagTables.Count + " tag tables.";
            var withNetworks = plc.Blocks.Where(b => b.Networks != null && b.Code == null).ToList();
            int networks = withNetworks.Sum(b => b.Networks.Count(n => !n.Empty));
            int open = withNetworks.Sum(b => b.Networks.Count(n => n.Problem != null));
            int protectedBlocks = plc.Blocks.Count(b => b.Entry.Status == "protected");
            if (networks > 0) s += " " + networks + " networks in LAD/FBD blocks" + (open > 0 ? ", " + open + " of them not converted" : ", all shown as text") + ".";
            if (protectedBlocks > 0) s += " " + protectedBlocks + " know-how protected blocks (not exported).";
            return s;
        }

        static int KindOrder(string kind)
        {
            switch (kind) { case "OB": return 0; case "FB": return 1; case "FC": return 2; case "Global DB": return 3; case "Instance DB": return 4; default: return 5; }
        }

        static string Summary(DocItem i)
        {
            string s = DocText.OneLine(i.Title) ?? DocText.OneLine(i.Comment) ?? "";
            return s.Length > 120 ? s.Substring(0, 117) + "..." : s;
        }

        static Inline BlockLink(DocItem b)
        {
            return Inline.Link(b.Heading, b);
        }

        // Which blocks each OB calls, and what those call. A block is expanded once;
        // later calls of it say "(see above)".
        static void CallTree(DocPlc plc, IDocOut o)
        {
            var byName = BlocksByName(plc);
            var obs = plc.Blocks.Where(DataFlow.Root).ToList();      // OBs, and F-runtime group main blocks
            if (obs.Count == 0) return;
            o.Heading(3, "Program structure", Anchor(plc, "program structure"));
            GraphPicture chart = ProgramDocs.CallChart(plc);
            if (chart != null)
            {
                o.Paragraph(Inline.Line(Inline.T("The call chart shows every block called from an OB once, the OBs on the left and what they call to the right " +
                    "(an OB's calls from top to bottom in the order of its code; x2 = called twice). Lighter boxes are called from three or more blocks, " +
                    "usually library blocks. Each block page has a chart of its own connections, including data. Click a box to go to its block.")));
                o.Diagram(chart, "Call chart", "calls", true);
            }
            o.Paragraph(Inline.Line(Inline.T("Calls starting from each organization block (OB) and F-runtime group main block. " +
                "A block that appears again is not expanded a second time.")));
            var items = new List<KeyValuePair<int, IList<Inline>>>();
            var expanded = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            foreach (DocItem ob in obs) AddCalls(ob, 0, byName, expanded, items, new HashSet<string>());
            o.Tree(items);

            var unused = plc.Blocks.Where(ProgramDocs.FlowOf(plc).NotCalled).ToList();
            if (unused.Count > 0)
            {
                var line = new List<Inline> { Inline.T("FBs and FCs not called from any OB: ") };
                for (int i = 0; i < unused.Count; i++)
                {
                    if (i > 0) line.Add(Inline.T(", "));
                    line.Add(BlockLink(unused[i]));
                }
                line.Add(Inline.T("."));
                o.Paragraph(line);
            }
        }

        static void AddCalls(DocItem b, int depth, Dictionary<string, DocItem> byName, HashSet<string> expanded,
                             List<KeyValuePair<int, IList<Inline>>> items, HashSet<string> path)
        {
            bool again = !expanded.Add(b.Name);
            var line = new List<Inline> { BlockLink(b) };
            string summary = Summary(b);
            if (again) line.Add(Inline.T(" (see above)"));
            else if (summary.Length > 0) line.Add(Inline.T(" " + summary));
            items.Add(new KeyValuePair<int, IList<Inline>>(depth, line));
            if (again || path.Contains(b.Name)) return;
            path.Add(b.Name);
            foreach (string callee in b.Calls)
            {
                DocItem target;
                if (byName.TryGetValue(callee, out target)) AddCalls(target, depth + 1, byName, expanded, items, path);
                else items.Add(new KeyValuePair<int, IList<Inline>>(depth + 1, Inline.Line(Inline.T(callee + " (not in this export)"))));
            }
            path.Remove(b.Name);
        }

        static void BlockList(DocPlc plc, IDocOut o)
        {
            if (plc.Blocks.Count == 0) return;
            o.Heading(3, "Program blocks", Anchor(plc, "program blocks"));
            foreach (var folder in plc.Blocks.GroupBy(b => b.Entry.Folder))
            {
                o.Heading(4, folder.Key.Length == 0 ? "Program blocks (top level)" : folder.Key.Replace("/", " / "), Anchor(plc, "folder " + folder.Key));
                o.Table(new[] { "Block", "Language", "Title / comment" },
                    folder.Select(b => (IList<Inline>)Inline.Line(BlockLink(b), Inline.T(b.Entry.Language), Inline.T(Summary(b)))).ToList());
            }
        }

        static void Hardware(HwProject hw, IDocOut o)
        {
            o.Heading(2, "Hardware", HardwareAnchor);
            o.Paragraph(Inline.Line(Inline.T("From Hardware.aml: devices, modules by slot, I/O addresses (bytes) and network addresses." +
                (hw.Subnets.Count > 0 ? " Subnets: " + string.Join(", ", hw.Subnets) + "." : ""))));
            foreach (HwDevice d in hw.Devices)
            {
                o.Heading(3, d.Name + (d.Type != null && d.Type != d.Name ? " (" + d.Type + ")" : ""));
                if (d.Network.Count > 0) o.Paragraph(Inline.Line(Inline.T("Network: " + string.Join("; ", d.Network))));
                if (d.Modules.Count > 0)
                    o.Table(new[] { "Slot", "Module", "Type", "Order number", "Firmware", "I/O addresses" },
                        d.Modules.Select(m => (IList<Inline>)Inline.Line(Inline.T(m.Slot), Inline.T(m.Name), Inline.T(m.Type),
                            Inline.T(m.OrderNumber), Inline.T(m.Firmware), Inline.T(m.Addresses))).ToList());
            }
        }

        static void Notation(IDocOut o)
        {
            o.Heading(2, "How FBD and LAD networks are shown", NotationAnchor);
            o.Paragraph(Inline.Line(Inline.T(
                "Each FBD or LAD network is written as SCL-like statements that do the same as the network. " +
                "Boxes run in the order of the network: what a box needs comes first, otherwise top to bottom. " +
                "SCL networks and SCL blocks are shown as they are.")));
            o.Code(new[]
            {
                "#x := <in>;                          // = box (assignment)",
                "IF <in> THEN #x := TRUE; END_IF;     // S box (set); R box: := FALSE",
                "#x := (#x OR <S>) AND NOT <R1>;      // SR flip-flop, reset wins",
                "#x := (#x AND NOT <R>) OR <S1>;      // RS flip-flop, set wins",
                "P_TRIG(CLK := <in>, M_BIT := #mem)   // P box: rising edge of <in>, #mem is the edge memory",
                "N_TRIG(CLK := <in>, M_BIT := #mem)   // N box: falling edge",
                "IF <EN> THEN ... END_IF;             // box with an EN input",
                "#T1(IN := <in>, PT := T#5S, Q => #q);   // TON   (timer or other instruction with instance)",
                "\"Inst_DB\"(Start := <in>, Done => #d);   // FB \"Motor\"   (FB call with its instance)",
                "ENO(#T1)                             // the ENO output of that box",
                "RLO1 := <expression>;                // a result used by several boxes, computed once",
            });
            o.Paragraph(Inline.Line(Inline.T(
                "A result that feeds several boxes is computed once, as in TIA: either one IF around all boxes that " +
                "use it as their condition, or it is stored in the operand of the first = box, or in RLO1, RLO2, ... " +
                "(TMP1, ... for other data types). RLO and TMP names only exist in this text, not in the PLC. " +
                "Every part of a condition is evaluated, as in the network: a P_TRIG or N_TRIG inside an AND " +
                "updates its memory bit even when another input is FALSE. " +
                "A network that the converter does not fully understand is not guessed: it is marked as not converted.")));
            o.Paragraph(Inline.Line(Inline.T(
                "Each FBD network also has a diagram (under \"Diagram\", open for networks that are not converted), drawn " +
                "from the export like in TIA Portal's FBD editor: inputs on the left, outputs on the right, the operand of " +
                "=, S, R, SR and RS boxes above the box, the edge memory of P and N boxes below it, the instance of a timer " +
                "or FB above it, and a small circle for a negated pin. Where a box output would need a long wire, the output " +
                "and the inputs it feeds carry the same number, e.g. (1). The layout is not the one in TIA Portal, " +
                "but every box, operand and connection of the network is in it.")));
        }

        static void NotConverted(DocProject p, IDocOut o)
        {
            var rows = new List<IList<Inline>>();
            foreach (DocPlc plc in p.Plcs)
                foreach (DocItem b in plc.Blocks.Where(b => b.Networks != null))
                    foreach (DocNetwork n in b.Networks.Where(n => n.Problem != null))
                        rows.Add(Inline.Line(Inline.Link(b.Heading, b), Inline.Link("Network " + n.Number, b, n), Inline.T(n.Problem)));
            if (rows.Count == 0) return;
            o.Heading(2, "Networks that are not converted", NotConvertedAnchor);
            o.Paragraph(Inline.Line(Inline.T("These networks are only in the XML export. Check them in TIA Portal.")));
            o.Table(new[] { "Block", "Network", "Reason" }, rows);
        }

        // ------------------------------------------------------------------ item pages

        static void ItemPage(DocPlc plc, DocItem i, IDocOut o)
        {
            o.BeginPage(i);
            o.Heading(1, i.Heading, i.Anchor);
            if (!string.IsNullOrEmpty(i.Title)) o.Paragraph(Inline.Line(Inline.T(DocText.OneLine(i.Title))));
            o.Facts(Facts(plc, i));
            if (!string.IsNullOrEmpty(i.Comment)) o.Text(i.Comment);

            if (i.Problem != null)
                o.Note(Inline.Line(Inline.T("Could not be read: " + i.Problem)), true);
            else if (i.Entry.Status == "protected")
                o.Note(Inline.Line(Inline.T("Know-how protected: the block was not exported.")), false);
            else if (i.Entry.XmlFile.Length == 0)
                o.Note(Inline.Line(Inline.T("Not exported (" + i.Entry.Status + ").")), true);

            if (i.Entry.Category == "Tag table") { TagTable(i, o); ProgramDocs.Users(plc, i, o); o.EndPage(); return; }

            bool code = i.Entry.Type == "OB" || i.Entry.Type == "FB" || i.Entry.Type == "FC";
            if (code) ProgramDocs.Connections(plc, i, o);

            bool voidOnly = i.Interface != null && string.Join("\n", i.Interface) == "VAR_RETURN\n   Ret_Val : Void;\nEND_VAR";
            if (i.Interface != null && i.Interface.Count > 0 && !voidOnly)
            {
                if (i.Entry.Category == "PLC data type")
                {
                    o.Heading(2, "Declaration");
                    var lines = new List<string> { "TYPE \"" + i.Name + "\"", "STRUCT" };
                    lines.AddRange(i.Interface.Select(l => "   " + l));
                    lines.Add("END_STRUCT;");
                    lines.Add("END_TYPE");
                    o.Code(lines);
                }
                else
                {
                    o.Heading(2, "Interface");
                    o.Code(i.Interface, i.Entry.Type == "InstanceDB" ? "Declarations and start values (" + i.Interface.Count + " lines)" : null);
                }
            }

            TextsDocs.BlockAlarms(i, o);

            if (i.Code != null)
            {
                o.Heading(2, "Code");
                o.Code(i.Code);
            }
            else if (i.Networks != null)
            {
                foreach (DocNetwork n in i.Networks) Network(i, n, o);
            }
            if (code) ProgramDocs.DataTable(plc, i, o);
            else if (i.IsBlock) ProgramDocs.Users(plc, i, o);
            o.EndPage();
        }

        static IList<KeyValuePair<string, IList<Inline>>> Facts(DocPlc plc, DocItem i)
        {
            var byName = BlocksByName(plc);
            var facts = new List<KeyValuePair<string, IList<Inline>>>();
            System.Action<string, IList<Inline>> add = (k, v) => facts.Add(new KeyValuePair<string, IList<Inline>>(k, v));
            System.Func<IEnumerable<string>, IList<Inline>> links = names =>
            {
                var list = new List<Inline>();
                foreach (string n in names)
                {
                    if (list.Count > 0) list.Add(Inline.T(", "));
                    DocItem target;
                    list.Add(byName.TryGetValue(n, out target) ? BlockLink(target) : Inline.T(n));
                }
                return list;
            };

            add("PLC", Inline.Line(Inline.T(plc.Name)));
            add("Folder", Inline.Line(Inline.T(i.Entry.Folder.Length == 0 ? "(top level)" : i.Entry.Folder.Replace("/", " / "))));
            if (i.IsBlock && i.Entry.Language.Length > 0) add("Language", Inline.Line(Inline.T(i.Entry.Language)));
            var header = new[] { i.Author, i.Family, i.Version }.Where(s => !string.IsNullOrEmpty(s)).ToList();
            if (!string.IsNullOrEmpty(i.Author) || !string.IsNullOrEmpty(i.Family))
                add("Author / family / version", Inline.Line(Inline.T(string.Join(" / ", header))));
            else if (!string.IsNullOrEmpty(i.Version) && i.Version != "0.1") add("Version", Inline.Line(Inline.T(i.Version)));   // 0.1 is TIA's default
            if (i.InstanceOf != null) add("Instance of", links(new[] { i.InstanceOf }));
            if (i.Instances.Count > 0) add("Instance DBs", links(i.Instances));
            if (i.Calls.Count > 0) add("Calls", links(i.Calls));
            if (i.CalledBy.Count > 0) add("Called by", links(i.CalledBy));
            if (i.HmiScreens.Count > 0) add("Shown on HMI screens", HmiDocs.Links(i.HmiScreens, 40));
            if (i.Entry.XmlFile.Length > 0) add("Export", Inline.Line(Inline.Code(i.Entry.XmlFile.Replace('\\', '/'))));
            return facts;
        }

        static void Network(DocItem block, DocNetwork n, IDocOut o)
        {
            o.Heading(2, DocText.NetworkHeading(n, block.Entry.Language), block.Anchor + "-n" + n.Number);
            if (!string.IsNullOrEmpty(n.Comment)) o.Text(n.Comment);
            if (n.Problem != null)
            {
                o.Note(Inline.Line(Inline.T("Not converted: " + n.Problem + ". " + (n.Diagram != null
                    ? "The diagram below shows the network; check it in TIA Portal."
                    : "The network is in the XML export; check it in TIA Portal."))), true);
                if (n.Diagram != null) o.Diagram(n.Diagram, "Diagram", "NW" + n.Number, true);
                return;
            }
            if (n.Empty) { o.Paragraph(Inline.Line(Inline.T("(empty)"))); return; }
            o.Code(n.Code);
            if (n.Diagram != null) o.Diagram(n.Diagram, "Diagram", "NW" + n.Number, false);
        }

        static void TagTable(DocItem t, IDocOut o)
        {
            if (t.Tags != null && t.Tags.Count > 0)
            {
                o.Heading(2, "Tags");
                o.Table(new[] { "Name", "Data type", "Address", "HMI", "Comment" },
                    t.Tags.Select(r => (IList<Inline>)Inline.Line(Inline.T(r.Name), Inline.T(r.DataType), Inline.T(r.Address),
                                                                   Inline.T(r.Flags), Inline.T(DocText.OneLine(r.Comment)))).ToList());
            }
            if (t.Constants != null && t.Constants.Count > 0)
            {
                o.Heading(2, "User constants");
                o.Table(new[] { "Name", "Data type", "Value", "Comment" },
                    t.Constants.Select(r => (IList<Inline>)Inline.Line(Inline.T(r.Name), Inline.T(r.DataType), Inline.T(r.Value),
                                                                        Inline.T(DocText.OneLine(r.Comment)))).ToList());
            }
        }
    }
}
