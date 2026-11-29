// The program as pictures:
//   - the call chart of a PLC: every block called from an OB, each once, OBs on the left;
//   - the connections of a block: who calls it and what it calls, and through which data it
//     is connected to other blocks (who writes what it reads, who reads what it writes);
//   - the users of a DB or tag table: who writes and who reads its variables.
// Data connections come from DataUse: a block that writes a variable is connected to each
// block that reads it, or a part of it, or a structure that contains it. An FB's own
// variables (#...) count as the variables of each of its instance DBs.

using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaPortalExport.Docs
{
    class DataUseOf
    {
        public DocItem Block;
        public string Path;             // always global: "\"Tank_DB\".Level"
        public bool Read, Write;
        public bool Own;                // an FB's own variable (#...) in one of its instance DBs
        public string Root { get { return Path.Substring(1, Path.IndexOf('"', 1) - 1); } }
    }

    // Who reads and writes which variable, for one PLC.
    class DataFlow
    {
        public readonly Dictionary<string, List<DataUseOf>> ByRoot = new Dictionary<string, List<DataUseOf>>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<DocItem, List<DataUseOf>> ByBlock = new Dictionary<DocItem, List<DataUseOf>>();
        public readonly Dictionary<string, DocItem> Blocks = new Dictionary<string, DocItem>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, DocItem> TagTableOf = new Dictionary<string, DocItem>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<DocItem> Called = new HashSet<DocItem>();      // OBs and every block they call, directly or not

        // Where the program starts: the OBs, and the main block of an F-runtime group (an F-block
        // that no block calls: TIA Portal calls it from the F-OB, not through code).
        public static bool Root(DocItem b)
        {
            return b.Entry.Type == "OB" ||
                   ((b.Entry.Type == "FB" || b.Entry.Type == "FC") && b.Entry.Language.StartsWith("F_", StringComparison.Ordinal) && b.CalledBy.Count == 0);
        }

        // An FB or FC that no OB reaches: its code does not run.
        public bool NotCalled(DocItem b) { return (b.Entry.Type == "FB" || b.Entry.Type == "FC") && !Called.Contains(b); }

        static readonly HashSet<string> InInstance = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Input", "Output", "InOut", "Static" };

        public static DataFlow Build(DocPlc plc)
        {
            var f = new DataFlow();
            foreach (DocItem b in plc.Blocks) f.Blocks[b.Name] = b;
            Action<DocItem> walk = null;
            walk = b =>
            {
                if (!f.Called.Add(b)) return;
                foreach (string c in b.Calls) { DocItem t; if (f.Blocks.TryGetValue(c, out t)) walk(t); }
            };
            foreach (DocItem root in plc.Blocks.Where(Root)) walk(root);
            foreach (DocItem t in plc.TagTables)
                foreach (TagRow r in t.Tags ?? new List<TagRow>())
                    if (!f.TagTableOf.ContainsKey(r.Name)) f.TagTableOf[r.Name] = t;
            foreach (DocItem b in plc.Blocks)
            {
                var list = new List<DataUseOf>();
                foreach (DataAccess a in b.Data.Values)
                {
                    string section;
                    if (a.Global) list.Add(new DataUseOf { Block = b, Path = a.Path, Read = a.Read, Write = a.Write });
                    else if (b.Entry.Type == "FB" && b.Sections.TryGetValue(a.Root, out section) && InInstance.Contains(section))
                        foreach (string inst in b.Instances)
                            list.Add(new DataUseOf { Block = b, Path = "\"" + inst + "\"." + a.Path.Substring(1), Read = a.Read, Write = a.Write, Own = true });
                }
                f.ByBlock[b] = list;
                foreach (DataUseOf u in list)
                {
                    List<DataUseOf> r;
                    if (!f.ByRoot.TryGetValue(u.Root, out r)) f.ByRoot[u.Root] = r = new List<DataUseOf>();
                    r.Add(u);
                }
            }
            return f;
        }

        // The same variable, or one contains the other.
        public static bool Overlap(string a, string b)
        {
            if (a.Length == b.Length) return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            string s = a.Length < b.Length ? a : b, l = a.Length < b.Length ? b : a;
            return l.StartsWith(s, StringComparison.OrdinalIgnoreCase) && (l[s.Length] == '.' || l[s.Length] == '[');
        }

        // Uses by other blocks that touch the same data as u.
        public IEnumerable<DataUseOf> Others(DataUseOf u)
        {
            List<DataUseOf> r;
            if (!ByRoot.TryGetValue(u.Root, out r)) return Enumerable.Empty<DataUseOf>();
            return r.Where(o => o.Block != u.Block && Overlap(o.Path, u.Path));
        }
    }

    static class ProgramDocs
    {
        const int MaxPerColumn = 14;

        static readonly Dictionary<DocPlc, DataFlow> flows = new Dictionary<DocPlc, DataFlow>();

        public static DataFlow FlowOf(DocPlc plc)
        {
            DataFlow f;
            if (!flows.TryGetValue(plc, out f)) flows[plc] = f = DataFlow.Build(plc);
            return f;
        }

        static string Href(DocItem i) { return "#" + i.Anchor; }

        static string KindOf(DocItem b)
        {
            switch (b.Entry.Type)
            {
                case "OB": return "ob";
                case "FB": return "fb";
                case "FC": return "fc";
                case "InstanceDB": return "idb";
                default: return b.Entry.Type.EndsWith("DB", StringComparison.Ordinal) ? "db" : "fc";
            }
        }

        static string SubOf(DocItem b)
        {
            if (b.Entry.Type == "InstanceDB") return "Instance DB" + (b.InstanceOf != null ? " of " + b.InstanceOf : "");
            string number = b.Entry.Number.Length > 0 && b.Entry.Number != "?" ? " " + b.Entry.Number : "";
            return b.Kind + number;
        }

        static GraphNode BlockNode(DataFlow f, DocItem b, string extra = null)
        {
            bool off = f != null && f.NotCalled(b);
            return new GraphNode { Title = b.Name, Sub = SubOf(b) + extra + (off ? ", not called" : ""), Kind = KindOf(b) + (off ? " off" : ""), Href = Href(b) };
        }

        // ------------------------------------------------------------------ call chart

        // Every block reached from an OB, once; OBs on the left; a block called from three or
        // more blocks is drawn lighter (a shared block, usually from a library). Three or more
        // blocks of one folder with the same callers and the same callees are one box (e.g. a
        // folder of valve FCs that each call the valve FB): their own pages show them one by one.
        public static GraphPicture CallChart(DocPlc plc)
        {
            var byName = plc.Blocks.ToDictionary(b => b.Name, b => b, StringComparer.OrdinalIgnoreCase);
            var obs = plc.Blocks.Where(b => DataFlow.Root(b) && b.CallOrder.Count > 0).ToList();
            if (obs.Count == 0) return null;
            var reached = new List<DocItem>();
            var seen = new HashSet<DocItem>();
            Action<DocItem> walk = null;
            walk = b =>
            {
                if (!seen.Add(b)) return;
                reached.Add(b);
                foreach (string c in b.CallOrder) { DocItem t; if (byName.TryGetValue(c, out t)) walk(t); }
            };
            foreach (DocItem ob in obs) walk(ob);

            var callers = reached.ToDictionary(b => b, b => new SortedSet<string>(StringComparer.OrdinalIgnoreCase));
            foreach (DocItem a in reached)
                foreach (string c in a.Calls) { DocItem t; if (byName.TryGetValue(c, out t) && t != a) callers[t].Add(a.Name); }
            Func<DocItem, string> signature = b => b.Entry.Folder + "|" + b.Entry.Type + "|" + string.Join(",", callers[b]) + "|" +
                string.Join(",", b.Calls.Where(byName.ContainsKey).OrderBy(c => c, StringComparer.OrdinalIgnoreCase));
            var groupOf = new Dictionary<DocItem, GraphNode>();
            foreach (var g in reached.Where(b => b.Entry.Type != "OB" && callers[b].Count > 0).GroupBy(signature).Where(g => g.Count() >= 3))
            {
                DocItem first = g.First();
                string[] folders = System.Text.RegularExpressions.Regex.Split(first.Entry.Folder, "(?<! )/(?! )");
                var box = new GraphNode
                {
                    Title = first.Entry.Folder.Length > 0 ? folders.Last() : "(top level)",
                    Sub = (folders.Length > 1 ? folders[folders.Length - 2] + ", " : "") + g.Count() + " " + first.Entry.Type + "s",
                    Kind = KindOf(first) + " group",
                    Href = "#" + DocContent.Anchor(plc, "folder " + first.Entry.Folder),
                };
                foreach (DocItem b in g) groupOf[b] = box;
            }
            var nodes = new Dictionary<object, GraphNode>();
            Func<DocItem, GraphNode> node = b =>
            {
                GraphNode n;
                if (groupOf.TryGetValue(b, out n)) { nodes[n] = n; return n; }
                if (nodes.TryGetValue(b, out n)) return n;
                string instances = b.Instances.Count > 1 ? ", " + b.Instances.Count + " instances" : "";
                nodes[b] = n = BlockNode(null, b, instances);
                if (callers[b].Count >= 3) n.Kind += " shared";
                if (DataFlow.Root(b)) n.Layer = 0;
                return n;
            };
            var edges = new List<GraphEdge>();
            var pairs = new HashSet<Tuple<GraphNode, GraphNode>>();
            foreach (DocItem a in reached)
            {
                GraphNode from = node(a);
                foreach (var g in a.CallOrder.Where(byName.ContainsKey).GroupBy(c => c, StringComparer.OrdinalIgnoreCase))
                {
                    GraphNode to = node(byName[g.Key]);
                    if (to == from || !pairs.Add(Tuple.Create(from, to))) continue;
                    edges.Add(new GraphEdge { From = from, To = to, Label = !groupOf.ContainsKey(a) && g.Count() > 1 ? "x" + g.Count() : null });
                }
            }
            return GraphSvg.Draw(nodes.Values.Distinct().ToList(), edges);
        }

        // ------------------------------------------------------------------ connections of a block

        // Columns: blocks that write what it reads | its callers and the data it reads | the
        // block | what it calls and the data it writes | blocks that read what it writes.
        public static GraphPicture ConnectionsChart(DocPlc plc, DocItem b)
        {
            DataFlow f = FlowOf(plc);
            var byName = f.Blocks;
            var self = BlockNode(f, b);
            self.Kind += " self";
            self.Href = null;
            self.Layer = 2;
            var cols = Enumerable.Range(0, 5).Select(i => new List<GraphNode>()).ToList();
            var edges = new List<GraphEdge>();
            var keyed = new Dictionary<string, GraphNode>();
            Func<int, string, Func<GraphNode>, GraphNode> get = (layer, key, make) =>
            {
                GraphNode n;
                if (keyed.TryGetValue(layer + "|" + key, out n)) return n;
                n = make();
                n.Layer = layer;
                keyed[layer + "|" + key] = n;
                cols[layer].Add(n);
                return n;
            };
            var edgeKeys = new HashSet<Tuple<GraphNode, GraphNode>>();
            Action<GraphNode, GraphNode, bool, string> link = (from, to, dashed, label) =>
            {
                if (edgeKeys.Add(Tuple.Create(from, to)))
                    edges.Add(new GraphEdge { From = from, To = to, Dashed = dashed, Label = label });
            };

            foreach (string c in b.CalledBy)
            {
                DocItem caller;
                if (byName.TryGetValue(c, out caller) && caller != b) link(get(1, "b:" + c, () => BlockNode(f, caller)), self, false, null);
            }
            foreach (var g in b.CallOrder.GroupBy(c => c, StringComparer.OrdinalIgnoreCase))
            {
                DocItem callee;
                if (byName.TryGetValue(g.Key, out callee) && callee != b)
                    link(self, get(3, "b:" + g.Key, () => BlockNode(f, callee)), false, g.Count() > 1 ? "x" + g.Count() : null);
            }

            List<DataUseOf> mine;
            f.ByBlock.TryGetValue(b, out mine);
            foreach (DataUseOf u in mine ?? new List<DataUseOf>())
            {
                var others = f.Others(u).ToList();
                if (u.Own && others.Count == 0) continue;     // its own data that no other block touches
                if (u.Read && !u.Own || u.Read && others.Any(o => o.Write))
                {
                    GraphNode data = get(1, "d:" + DataKey(f, u.Root), () => DataNode(f, u.Root));
                    link(data, self, true, null);
                    foreach (DataUseOf o in others.Where(o => o.Write))
                        link(get(0, "b:" + o.Block.Name, () => BlockNode(f, o.Block)), data, true, null);
                }
                if (u.Write && !u.Own || u.Write && others.Any(o => o.Read))
                {
                    GraphNode data = get(3, "d:" + DataKey(f, u.Root), () => DataNode(f, u.Root));
                    link(self, data, true, null);
                    foreach (DataUseOf o in others.Where(o => o.Read))
                        link(data, get(4, "b:" + o.Block.Name, () => BlockNode(f, o.Block)), true, null);
                }
            }
            if (cols.All(c => c.Count == 0)) return null;
            Trim(cols, edges);
            var nodes = cols.SelectMany(c => c).Concat(new[] { self }).ToList();
            return GraphSvg.Draw(nodes, edges);
        }

        // A DB node, or one node per tag table for PLC tags.
        static string DataKey(DataFlow f, string root)
        {
            DocItem t;
            return f.TagTableOf.TryGetValue(root, out t) ? "tagtable:" + t.Name : root;
        }

        static GraphNode DataNode(DataFlow f, string root)
        {
            DocItem item;
            if (f.Blocks.TryGetValue(root, out item)) return BlockNode(f, item);
            if (f.TagTableOf.TryGetValue(root, out item))
                return new GraphNode { Title = item.Name, Sub = "Tag table", Kind = "tag", Href = Href(item) };
            return new GraphNode { Title = root, Sub = "Tag", Kind = "tag" };
        }

        // A column with too many boxes keeps the blocks linked by calls first, then the boxes
        // with the most edges; the rest become one "+n more" box.
        static void Trim(List<List<GraphNode>> cols, List<GraphEdge> edges)
        {
            for (int c = 0; c < cols.Count; c++)
            {
                if (cols[c].Count <= MaxPerColumn) continue;
                var keep = new HashSet<GraphNode>(cols[c].OrderByDescending(n => edges.Any(e => !e.Dashed && (e.From == n || e.To == n)))
                                                          .ThenByDescending(n => edges.Count(e => e.From == n || e.To == n))
                                                          .ThenBy(n => n.Title, StringComparer.OrdinalIgnoreCase).Take(MaxPerColumn - 1));
                var dropped = cols[c].Where(n => !keep.Contains(n)).ToList();
                var more = new GraphNode { Title = "+" + dropped.Count + " more", Kind = "more", Layer = c };
                var drop = new HashSet<GraphNode>(dropped);
                foreach (GraphEdge e in edges)
                {
                    if (drop.Contains(e.From)) e.From = more;
                    if (drop.Contains(e.To)) e.To = more;
                }
                // one edge per pair is enough
                var seen = new HashSet<Tuple<GraphNode, GraphNode, bool>>();
                edges.RemoveAll(e => !seen.Add(Tuple.Create(e.From, e.To, e.Dashed)));
                cols[c] = cols[c].Where(keep.Contains).Concat(new[] { more }).ToList();
            }
        }

        // ------------------------------------------------------------------ users of a DB or tag table

        // Variables of a DB (or tags of a tag table) with the blocks that write and read them.
        public static List<KeyValuePair<string, List<DataUseOf>>> UsersOf(DocPlc plc, DocItem dbOrTable)
        {
            DataFlow f = FlowOf(plc);
            IEnumerable<DataUseOf> uses;
            if (dbOrTable.Entry.Category == "Tag table")
                uses = (dbOrTable.Tags ?? new List<TagRow>()).SelectMany(t =>
                {
                    List<DataUseOf> r;
                    return f.ByRoot.TryGetValue(t.Name, out r) ? r : new List<DataUseOf>();
                });
            else
            {
                List<DataUseOf> r;
                uses = f.ByRoot.TryGetValue(dbOrTable.Name, out r) ? r : new List<DataUseOf>();
            }
            return uses.GroupBy(u => u.Path, StringComparer.OrdinalIgnoreCase)
                       .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                       .Select(g => new KeyValuePair<string, List<DataUseOf>>(g.Key, g.ToList())).ToList();
        }

        // Writers on the left, the DB (or tag table) in the middle, readers on the right.
        public static GraphPicture UsersChart(DocPlc plc, DocItem dbOrTable, List<KeyValuePair<string, List<DataUseOf>>> users)
        {
            var uses = users.SelectMany(kv => kv.Value).ToList();
            if (uses.Count == 0) return null;
            DataFlow f = FlowOf(plc);
            var mid = new GraphNode
            {
                Title = dbOrTable.Name,
                Sub = dbOrTable.Entry.Category == "Tag table" ? "Tag table" : SubOf(dbOrTable),
                Kind = (dbOrTable.Entry.Category == "Tag table" ? "tag" : KindOf(dbOrTable)) + " self",
                Layer = 1,
            };
            var cols = new List<List<GraphNode>> { new List<GraphNode>(), new List<GraphNode>(), new List<GraphNode>() };
            var edges = new List<GraphEdge>();
            foreach (var g in uses.Where(u => u.Write).GroupBy(u => u.Block))
            {
                var n = BlockNode(f, g.Key); n.Layer = 0; cols[0].Add(n);
                edges.Add(new GraphEdge { From = n, To = mid, Dashed = true });
            }
            foreach (var g in uses.Where(u => u.Read).GroupBy(u => u.Block))
            {
                var n = BlockNode(f, g.Key); n.Layer = 2; cols[2].Add(n);
                edges.Add(new GraphEdge { From = mid, To = n, Dashed = true });
            }
            Trim(cols, edges);
            return GraphSvg.Draw(cols[0].Concat(new[] { mid }).Concat(cols[2]).ToList(), edges);
        }

        // ------------------------------------------------------------------ page sections

        static Inline Link(DocItem b) { return Inline.Link(b.Name, b); }

        static IList<Inline> Blocks(DataFlow f, IEnumerable<DocItem> blocks)
        {
            var list = blocks.Distinct().OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var parts = new List<Inline>();
            foreach (DocItem b in list.Take(10))
            {
                if (parts.Count > 0) parts.Add(Inline.T(", "));
                parts.Add(Link(b));
                if (f.NotCalled(b)) parts.Add(Inline.T(" (not called)"));
            }
            if (list.Count > 10) parts.Add(Inline.T(" and " + (list.Count - 10) + " more"));
            return parts;
        }

        // The variable, linked to its DB or tag table.
        static Inline Variable(DataFlow f, string path, string root)
        {
            DocItem target;
            if (f.Blocks.TryGetValue(root, out target) || f.TagTableOf.TryGetValue(root, out target)) return Inline.Link(path, target);
            return Inline.T(path);
        }

        static string Access(bool read, bool write) { return read && write ? "read, write" : write ? "write" : "read"; }

        // A block page: the connections chart, open.
        public static void Connections(DocPlc plc, DocItem b, IDocOut o)
        {
            GraphPicture chart = ConnectionsChart(plc, b);
            if (FlowOf(plc).NotCalled(b))
                o.Note(Inline.Line(Inline.T("No OB calls this block, directly or through other blocks, so its code does not run. " +
                    "Its connections below are the ones it would have.")), true);
            if (chart == null) return;
            o.Heading(2, "Connections");
            o.Paragraph(Inline.Line(Inline.T("Calls (solid lines) and data (dashed lines): on the left who calls this block and the data it " +
                "reads, with the blocks that write that data; on the right what it calls and the data it writes, with the blocks that read it. " +
                "The variables are listed under \"Data used\" at the end of the page.")));
            o.Diagram(chart, "Connections chart", "connections", true);
        }

        // A block page: every global variable its code uses, and the other blocks that write or read it.
        public static void DataTable(DocPlc plc, DocItem b, IDocOut o)
        {
            DataFlow f = FlowOf(plc);
            List<DataUseOf> mine;
            if (!f.ByBlock.TryGetValue(b, out mine)) return;
            var rows = new List<IList<Inline>>();
            foreach (DataUseOf u in mine.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase))
            {
                var others = f.Others(u).ToList();
                if (u.Own && others.Count == 0) continue;
                rows.Add(Inline.Line(Variable(f, u.Path, u.Root), Inline.T(Access(u.Read, u.Write) + (u.Own ? " (own variable)" : "")),
                                     Inline.Group(Blocks(f, others.Where(x => x.Write).Select(x => x.Block))),
                                     Inline.Group(Blocks(f, others.Where(x => x.Read).Select(x => x.Block)))));
            }
            if (rows.Count == 0) return;
            o.Heading(2, "Data used");
            o.Paragraph(Inline.Line(Inline.T("Global variables (and variables of other blocks' instance DBs) that the code reads or writes, " +
                "and the other blocks that write or read the same data. Own variables of an FB are listed when another block uses them " +
                "in one of its instance DBs. Array elements count as the whole array.")));
            o.Table(new[] { "Variable", "Here", "Also written by", "Also read by" }, rows);
        }

        // A DB or tag table page: who writes and who reads its variables.
        public static void Users(DocPlc plc, DocItem item, IDocOut o)
        {
            List<KeyValuePair<string, List<DataUseOf>>> users = UsersOf(plc, item);
            if (users.Count == 0) return;
            DataFlow f = FlowOf(plc);
            o.Heading(2, "Used in the program");
            GraphPicture chart = UsersChart(plc, item, users);
            if (chart != null) o.Diagram(chart, "Who writes and who reads", "users", true);
            o.Table(new[] { "Variable", "Written by", "Read by" },
                users.Select(kv => (IList<Inline>)Inline.Line(Inline.T(kv.Key),
                    Inline.Group(Blocks(f, kv.Value.Where(u => u.Write).Select(u => u.Block))),
                    Inline.Group(Blocks(f, kv.Value.Where(u => u.Read).Select(u => u.Block))))).ToList());
        }
    }
}
