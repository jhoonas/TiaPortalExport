// Draws an FBD network (FlgNet) as an SVG picture in the style of TIA Portal's FBD editor:
// boxes with their inputs on the left and outputs on the right, operands at the pins, the
// operand of =, S, R, SR and RS boxes above the box, the edge memory of P and N boxes below
// it, and the instance of a timer or FB call above it. Negated pins get a small circle.
//
// Layout: a box stands one column right of the box that feeds it from furthest right, so a
// coil comes right after the logic it ends, as in TIA Portal. The boxes whose outputs go to
// no other box (coils, calls, MOVE ...) are taken in XML order, each with the boxes feeding
// it placed top to bottom in pin order, lined up with the pin they feed where there is room.
// A box output that feeds several boxes is drawn once, with branches from one vertical line;
// only where a wire would have to cross a box do both ends carry a number instead, e.g. (1).
// Parts of a network that are not wired together are drawn one below the other.
//
// Nothing is left out: every box, every operand and every connection of the XML is in the
// picture; FbdDrawing.Missing lists anything that could not be drawn (checked with --check).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaPortalExport.Docs
{
    class FbdDrawing : ISvgPicture
    {
        public string Body;                         // SVG elements, without the <svg> element
        public double Left, Width, Height;
        public int Boxes, Operands, Links;          // drawn
        public readonly List<string> Missing = new List<string>();

        // standalone: a .svg file with its own colours and a white background (Markdown);
        // otherwise the page's style sheet colours it (HTML).
        public string Svg(bool standalone)
        {
            var sb = new StringBuilder();
            sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" class=\"fbd\" width=\"").Append(N(Width)).Append("\" height=\"").Append(N(Height))
              .Append("\" viewBox=\"").Append(N(Left)).Append(" 0 ").Append(N(Width)).Append(' ').Append(N(Height)).Append("\">");
            if (standalone)
            {
                sb.Append("<style>").Append(FbdDiagram.StandaloneCss).Append("</style>");
                sb.Append("<rect x=\"").Append(N(Left)).Append("\" y=\"0\" width=\"").Append(N(Width)).Append("\" height=\"").Append(N(Height)).Append("\" fill=\"#fff\"/>");
            }
            sb.Append(Body).Append("</svg>");
            return sb.ToString();
        }

        internal static string N(double v) { return Math.Round(v).ToString(CultureInfo.InvariantCulture); }
    }

    static class FbdDiagram
    {
        public static FbdDrawing Draw(XElement flgNet) { return new Layout(flgNet).Run(); }

        // Colours for a standalone .svg file; the HTML document has the same rules for svg.fbd.
        public const string StandaloneCss =
            "text{font:12px Consolas,'Cascadia Mono','DejaVu Sans Mono',monospace;fill:#1f2328}" +
            ".w{stroke:#57606a;fill:none;stroke-width:1.2}.b{fill:#f6f8fa;stroke:#1f2328;stroke-width:1.2}" +
            ".n{fill:#fff;stroke:#1f2328;stroke-width:1.2}.j{fill:#57606a}.h{font-weight:700}.ty,.p{font-size:10.5px;fill:#59636e}" +
            ".ol{fill:#0f6e6e}.og{fill:#7a3e9d}.oc{fill:#9a4a00}.x{fill:#0b57d0;font-weight:700}";

        // ------------------------------------------------------------------ TIA notation

        static readonly Dictionary<string, string> Headers = new Dictionary<string, string>
        {
            { "A", "&" }, { "O", ">=1" }, { "X", "X" },
            { "Coil", "=" }, { "SCoil", "S" }, { "RCoil", "R" }, { "Sr", "SR" }, { "Rs", "RS" },
            { "PBox", "P" }, { "NBox", "N" },
            { "Eq", "CMP ==" }, { "Ne", "CMP <>" }, { "Gt", "CMP >" }, { "Ge", "CMP >=" }, { "Lt", "CMP <" }, { "Le", "CMP <=" },
            { "Move", "MOVE" }, { "Add", "ADD" }, { "Sub", "SUB" }, { "Mul", "MUL" }, { "Div", "DIV" }, { "Mod", "MOD" },
            { "Inc", "INC" }, { "Dec", "DEC" }, { "Abs", "ABS" }, { "Neg", "NEG" }, { "Min", "MIN" }, { "Max", "MAX" },
            { "And", "AND" }, { "Or", "OR" }, { "Xor", "XOR" }, { "Inv", "INV" }, { "Not", "NOT" },
            { "InRange", "IN_RANGE" }, { "OutRange", "OUT_RANGE" }, { "Convert", "CONV" },
        };

        // Boxes drawn without pin names (as in TIA Portal).
        static readonly HashSet<string> NoPinNames = new HashSet<string>
            { "A", "O", "X", "Coil", "SCoil", "RCoil", "PBox", "NBox", "Eq", "Ne", "Gt", "Ge", "Lt", "Le" };

        // Their "operand" pin is the operand written above the box.
        static readonly HashSet<string> OperandAbove = new HashSet<string> { "Coil", "SCoil", "RCoil", "Sr", "Rs" };
        static readonly HashSet<string> Edges = new HashSet<string> { "PBox", "NBox" };
        static readonly HashSet<string> Coils = new HashSet<string> { "Coil", "SCoil", "RCoil" };

        // Sizes in px. Text is monospace: 12 px is at most 7.2 px per character, 10.5 px at most 6.3.
        const double CharW = 7.2, SmallW = 6.3, Row = 22, Head = 22, TypeRow = 13, LabelRow = 17, MinBoxW = 44,
                     Stub = 12, VGap = 12, GroupGap = 22, Lane = 7, Gap = 10, Pad = 8;

        static double TextW(string s) { return (s ?? "").Length * CharW; }
        static double SmallTextW(string s) { return (s ?? "").Length * SmallW; }

        // ------------------------------------------------------------------ model

        class Box
        {
            public string UId, Name, Header, TypeText, Above, Below, AboveClass, BelowClass;
            public bool IsCall, PinNames = true;
            public int Order, Group, Col = -1;          // Col: 0 = leftmost column of its group
            public bool Placed;
            public readonly List<string> In = new List<string>(), Out = new List<string>();
            public readonly HashSet<string> Negated = new HashSet<string>(StringComparer.Ordinal);
            public readonly List<string> Params = new List<string>();
            public double X, Y, W, H;                   // the rectangle

            public double AboveH { get { return Above != null ? LabelRow : 0; } }
            public double PinTop { get { return Y + Head + (TypeText != null ? TypeRow : 0); } }
            public double InY(string pin) { return PinTop + Math.Max(0, In.IndexOf(pin)) * Row + Row / 2; }
            public double OutY(string pin) { return PinTop + Math.Max(0, Out.IndexOf(pin)) * Row + Row / 2; }
            public double Bottom { get { return Y + H + (Below != null ? LabelRow : 0); } }
        }

        // A wire end: 'p' box pin, 'o' operand, 'r' power rail, 'x' open
        class End
        {
            public char Kind;
            public Box Box;
            public string Pin, Label;
            public string Key { get { return Box.UId + "|" + Pin; } }
        }

        class Link
        {
            public End From;        // box output
            public Box To;
            public string Pin;
            public bool Wire;       // else: numbered connector
            public int Number;
            public double LaneX = double.NaN;   // x of the vertical part of a bent wire
            public bool Bent { get { return !double.IsNaN(LaneX); } }
        }

        class Layout
        {
            readonly FbdDrawing result = new FbdDrawing();
            readonly Dictionary<string, string> operands = new Dictionary<string, string>();
            readonly Dictionary<string, Box> boxes = new Dictionary<string, Box>();
            readonly List<Box> order = new List<Box>();
            readonly Dictionary<string, End> source = new Dictionary<string, End>();              // input "uid|pin" -> what feeds it
            readonly Dictionary<string, List<End>> targets = new Dictionary<string, List<End>>(); // output "uid|pin" -> where it goes
            readonly HashSet<string> tree = new HashSet<string>();                                // inputs fed by a box placed for them
            readonly List<Link> links = new List<Link>();
            int operandEnds, pinLinks;                                                           // in the XML, to check the picture

            public Layout(XElement flg)
            {
                XElement parts = Scl.Child(flg, "Parts"), wires = Scl.Child(flg, "Wires");
                if (parts != null) ReadParts(parts);
                if (wires != null) ReadWires(wires);
                foreach (Box b in order) Prepare(b);
            }

            // -------------------------------------------------------------- reading

            void ReadParts(XElement parts)
            {
                foreach (XElement p in parts.Elements())
                {
                    string uid = (string)p.Attribute("UId") ?? "";
                    switch (p.Name.LocalName)
                    {
                        case "Access":
                            operands[uid] = OperandText(p);
                            break;
                        case "Part":
                        case "Call":
                            var b = new Box { UId = uid, Order = order.Count, IsCall = p.Name.LocalName == "Call" };
                            XElement info = b.IsCall ? Scl.Child(p, "CallInfo") : p;
                            b.Name = (string)(info ?? p).Attribute("Name") ?? "?";
                            foreach (XElement c in p.Elements().Concat(info != null && info != p ? info.Elements() : Enumerable.Empty<XElement>()))
                            {
                                switch (c.Name.LocalName)
                                {
                                    case "Negated": b.Negated.Add((string)c.Attribute("Name") ?? ""); break;
                                    case "Instance": b.Above = InstanceText(c); b.AboveClass = OperandClass(b.Above); break;
                                    case "Parameter": b.Params.Add((string)c.Attribute("Name") ?? ""); break;
                                    case "TemplateValue":
                                        if ((string)c.Attribute("Type") == "Type") b.TypeText = c.Value.Trim();
                                        break;
                                }
                            }
                            boxes[uid] = b;
                            order.Add(b);
                            break;
                        default:
                            result.Missing.Add("network element <" + p.Name.LocalName + ">");
                            break;
                    }
                }
            }

            void ReadWires(XElement wires)
            {
                foreach (XElement w in wires.Elements())
                {
                    List<End> ends = w.Elements().Select(ReadEnd).Where(e => e != null).ToList();
                    if (ends.Count < 2) continue;
                    End src = ends[0];
                    if (src.Kind == 'p')
                    {
                        AddPin(src.Box.Out, src.Pin);
                        List<End> list;
                        if (!targets.TryGetValue(src.Key, out list)) targets[src.Key] = list = new List<End>();
                        list.AddRange(ends.Skip(1));
                    }
                    foreach (End d in ends.Skip(1))
                    {
                        if (d.Kind == 'o') { if (src.Kind == 'p') operandEnds++; continue; }
                        if (d.Kind != 'p') continue;
                        AddPin(d.Box.In, d.Pin);
                        source[d.Key] = src;
                        if (src.Kind == 'p') pinLinks++;
                        if (src.Kind == 'o') operandEnds++;
                    }
                }
            }

            End ReadEnd(XElement e)
            {
                string uid = (string)e.Attribute("UId") ?? "";
                switch (e.Name.LocalName)
                {
                    case "NameCon":
                        Box b;
                        if (boxes.TryGetValue(uid, out b)) return new End { Kind = 'p', Box = b, Pin = (string)e.Attribute("Name") ?? "?" };
                        result.Missing.Add("wire to an unknown box (UId " + uid + ")");
                        return null;
                    case "IdentCon":
                        string text;
                        return new End { Kind = 'o', Label = operands.TryGetValue(uid, out text) ? text : "?" };
                    case "Powerrail": return new End { Kind = 'r' };
                    case "OpenCon": return new End { Kind = 'x' };
                    default:
                        result.Missing.Add("wire end <" + e.Name.LocalName + ">");
                        return null;
                }
            }

            static void AddPin(List<string> pins, string pin) { if (!pins.Contains(pin)) pins.Add(pin); }

            static string OperandText(XElement access)
            {
                try { return Scl.Access(access); }
                catch (NotConvertible)
                {
                    var names = access.Descendants().Where(d => d.Name.LocalName == "Component").Select(c => (string)c.Attribute("Name"));
                    string value = access.Descendants().Where(d => d.Name.LocalName == "ConstantValue").Select(c => c.Value).FirstOrDefault();
                    string s = names.Any() ? string.Join(".", names) : value;
                    return string.IsNullOrEmpty(s) ? "?" : s;
                }
            }

            static string InstanceText(XElement instance)
            {
                try { return Scl.Instance(instance); }
                catch (NotConvertible)
                {
                    return string.Join(".", instance.Elements().Where(c => c.Name.LocalName == "Component").Select(c => (string)c.Attribute("Name")));
                }
            }

            static string OperandClass(string text)
            {
                if (text.StartsWith("#", StringComparison.Ordinal)) return "ol";
                if (text.StartsWith("\"", StringComparison.Ordinal) || text.StartsWith("%", StringComparison.Ordinal)) return "og";
                return "oc";
            }

            // Pins, header, size: what TIA Portal shows of a box.
            void Prepare(Box b)
            {
                string h;
                b.Header = Headers.TryGetValue(b.Name, out h) ? h : b.Name;
                b.PinNames = b.IsCall || !NoPinNames.Contains(b.Name);
                End s;
                if (OperandAbove.Contains(b.Name) && source.TryGetValue(b.UId + "|operand", out s) && s.Kind == 'o')
                {
                    b.Above = s.Label; b.AboveClass = OperandClass(s.Label); b.In.Remove("operand"); result.Operands++;
                }
                if (Edges.Contains(b.Name))
                {
                    if (source.TryGetValue(b.UId + "|bit", out s) && s.Kind == 'o')
                    {
                        b.Below = s.Label; b.BelowClass = OperandClass(s.Label); b.In.Remove("bit"); result.Operands++;
                    }
                    if (source.TryGetValue(b.UId + "|in", out s) && s.Kind == 'o' && b.Above == null)
                    {
                        b.Above = s.Label; b.AboveClass = OperandClass(s.Label); b.In.Remove("in"); result.Operands++;
                    }
                }
                // EN without a condition and unused outputs are not shown (as in TIA Portal).
                if (b.In.Contains("en") && !b.Negated.Contains("en") &&
                    (!source.TryGetValue(b.UId + "|en", out s) || s.Kind == 'r' || s.Kind == 'x'))
                    b.In.Remove("en");
                foreach (string pin in new[] { "eno", Coils.Contains(b.Name) ? "out" : null })
                {
                    List<End> t;
                    if (pin != null && b.Out.Contains(pin) && !b.Negated.Contains(pin) &&
                        (!targets.TryGetValue(b.UId + "|" + pin, out t) || t.All(e => e.Kind == 'x')))
                        b.Out.Remove(pin);
                }
                Sort(b.In, b, "en");
                Sort(b.Out, b, "eno");

                double inW = b.In.Select(p => PinName(b, p)).Select(SmallTextW).DefaultIfEmpty(0).Max();
                double outW = b.Out.Select(p => PinName(b, p)).Select(SmallTextW).DefaultIfEmpty(0).Max();
                b.W = Math.Max(MinBoxW, Math.Max(TextW(b.Header) + 16, Math.Max(SmallTextW(b.TypeText) + 12, inW + outW + (inW > 0 && outW > 0 ? 20 : 10))));
                // The operand or instance above or below stays over its own box: the box is made
                // wide enough (the text may stand out over the pin stubs, not further).
                b.W = Math.Max(b.W, Math.Max(TextW(b.Above), TextW(b.Below)) - 2 * Stub + 4);
                b.H = Head + (b.TypeText != null ? TypeRow : 0) + Math.Max(1, Math.Max(b.In.Count, b.Out.Count)) * Row + 2;
            }

            // EN/ENO first; then a call's parameters in interface order, in1, in2 ... in number
            // order, and everything else as it comes in the XML.
            static void Sort(List<string> pins, Box b, string first)
            {
                var keyed = pins.Select((p, i) => new { Pin = p, Key = SortKey(b, p, first, i) }).OrderBy(x => x.Key).Select(x => x.Pin).ToList();
                pins.Clear();
                pins.AddRange(keyed);
            }

            static readonly Regex Numbered = new Regex(@"^(in|out)(\d+)$", RegexOptions.IgnoreCase);

            static long SortKey(Box b, string pin, string first, int appearance)
            {
                if (pin == first) return -1;
                int param = b.Params.IndexOf(pin);
                if (param >= 0) return param;
                Match m = Numbered.Match(pin);
                if (m.Success) return 1000 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                return 100000 + appearance;
            }

            static string PinName(Box b, string pin)
            {
                if (pin == "en") return "EN";
                if (pin == "eno") return "ENO";
                if (!b.PinNames) return "";
                if (b.IsCall) return pin;
                if (pin == "operand") return "IN/OUT";
                return pin.ToUpperInvariant();
            }

            // -------------------------------------------------------------- layout

            public FbdDrawing Run()
            {
                if (order.Count == 0) return null;
                List<List<Box>> groups = Groups();
                double y = Pad;
                var placedGroups = new List<List<Box>>();
                foreach (List<Box> g in groups)
                {
                    foreach (Box b in g) Rank(b, new HashSet<Box>());
                    foreach (Box sink in g.Where(b => !FeedsABox(b)))
                        if (!sink.Placed) y = Place(sink, y) + VGap;
                    foreach (Box rest in g)                         // only in a loop of boxes
                        if (!rest.Placed) y = Place(rest, y) + VGap;
                    y += GroupGap - VGap;
                    placedGroups.Add(g);
                }
                MakeLinks();
                double left = double.MaxValue, right = 0;
                foreach (List<Box> g in placedGroups) Columns(g, ref left, ref right);
                var svg = new StringBuilder();
                Paint(svg, ref left, ref right);
                result.Body = svg.ToString();
                result.Left = Math.Min(0, left - Pad);
                result.Width = right + Pad - result.Left;
                result.Height = y - GroupGap + Pad + 4;
                Check();
                return result;
            }

            bool FeedsABox(Box b)
            {
                return b.Out.Any(p => { List<End> t; return targets.TryGetValue(b.UId + "|" + p, out t) && t.Any(e => e.Kind == 'p'); });
            }

            // Boxes wired together, in the order of their first box in the XML.
            List<List<Box>> Groups()
            {
                var parent = order.ToDictionary(b => b, b => b);
                Func<Box, Box> find = null;
                find = b => parent[b] == b ? b : (parent[b] = find(parent[b]));
                foreach (var kv in source.Where(kv => kv.Value.Kind == 'p'))
                {
                    Box a = find(boxes[kv.Key.Substring(0, kv.Key.IndexOf('|'))]), c = find(kv.Value.Box);
                    if (a != c) parent[a] = c;
                }
                var groups = order.GroupBy(find).Select(g => g.OrderBy(b => b.Order).ToList()).OrderBy(g => g[0].Order).ToList();
                for (int i = 0; i < groups.Count; i++) foreach (Box b in groups[i]) b.Group = i;
                return groups;
            }

            // The column of a box: one right of the box feeding it from furthest right, so a
            // coil stands right after the logic it ends (as in TIA Portal).
            int Rank(Box b, HashSet<Box> busy)
            {
                if (b.Col >= 0) return b.Col;
                if (!busy.Add(b)) return 0;                     // a loop of boxes
                int col = 0;
                foreach (string pin in b.In)
                {
                    End s;
                    if (source.TryGetValue(b.UId + "|" + pin, out s) && s.Kind == 'p') col = Math.Max(col, Rank(s.Box, busy) + 1);
                }
                busy.Remove(b);
                return b.Col = col;
            }

            // Places a box with its band starting at top, and the boxes feeding it to its left,
            // top to bottom in pin order. Returns the bottom of the band.
            double Place(Box b, double top)
            {
                b.Placed = true;
                b.Y = top + b.AboveH;
                double cy = b.Y;
                foreach (string pin in b.In)
                {
                    End s;
                    if (!source.TryGetValue(b.UId + "|" + pin, out s) || s.Kind != 'p' || s.Box.Placed) continue;
                    double want = b.InY(pin) - (s.Box.AboveH + (s.Box.OutY(s.Pin) - s.Box.Y));
                    cy = Place(s.Box, Math.Max(cy, want)) + VGap;
                    tree.Add(b.UId + "|" + pin);
                }
                return Math.Max(b.Bottom, cy - VGap);
            }

            // A wire from a box output to a box further right can go straight along its row if no
            // box in the columns between stands in that row (the bend is in the channel before
            // the target). Otherwise both ends get a number.
            bool PathFree(End s, Box to)
            {
                if (s.Box.Group != to.Group || s.Box.Col >= to.Col) return false;
                double y = s.Box.OutY(s.Pin);
                return order.All(o => o.Group != to.Group || o.Col <= s.Box.Col || o.Col >= to.Col ||
                                      y < o.Y - o.AboveH - 4 || y > o.Bottom + 4);
            }

            void MakeLinks()
            {
                var numbers = new Dictionary<string, int>();
                foreach (Box b in order)
                    foreach (string pin in b.In)
                    {
                        End s;
                        if (!source.TryGetValue(b.UId + "|" + pin, out s) || s.Kind != 'p') continue;
                        var l = new Link { From = s, To = b, Pin = pin };
                        l.Wire = tree.Contains(b.UId + "|" + pin) || PathFree(s, b);
                        if (!l.Wire)
                        {
                            int n;
                            if (!numbers.TryGetValue(s.Key, out n)) numbers[s.Key] = n = numbers.Count + 1;
                            l.Number = n;
                        }
                        links.Add(l);
                    }
            }

            // Columns of one group: x of every box, from the widths of boxes, operand texts and wire lanes.
            void Columns(List<Box> g, ref double left, ref double right)
            {
                int max = g.Max(b => b.Col);
                var cols = Enumerable.Range(0, max + 1).Select(c => g.Where(b => b.Col == c).ToList()).ToList();
                var inText = new double[max + 1];
                var outText = new double[max + 1];
                var lanes = new int[max + 1];
                var laneOf = new Dictionary<Link, int>();
                for (int c = 0; c <= max; c++)
                {
                    foreach (Box b in cols[c])
                    {
                        foreach (string pin in b.In) inText[c] = Math.Max(inText[c], TextW(InText(b, pin)));
                        foreach (string pin in b.Out) outText[c] = Math.Max(outText[c], TextW(OutText(b, pin)));
                    }
                    // Wires into this column that bend: one lane (vertical line) per box output, so
                    // the branches of one output share it. Lanes from the left: wires going up, the
                    // one to the highest pin first, then wires going down, the one to the lowest pin
                    // first; that way wires going the same way do not cross.
                    var bends = links.Where(l => l.Wire && l.To.Group == g[0].Group && l.To.Col == c)
                                     .GroupBy(l => l.From.Key)
                                     .Where(k => k.Any(l => Math.Abs(l.From.Box.OutY(l.From.Pin) - l.To.InY(l.Pin)) > 0.5))
                                     .Select(k => new { Links = k.ToList(), From = k.First().From.Box.OutY(k.First().From.Pin), To = k.Min(l => l.To.InY(l.Pin)) })
                                     .ToList();
                    var ordered = bends.Where(k => k.To < k.From).OrderBy(k => k.To)
                                       .Concat(bends.Where(k => k.To >= k.From).OrderByDescending(k => k.To)).ToList();
                    for (int i = 0; i < ordered.Count; i++) foreach (Link l in ordered[i].Links) laneOf[l] = ordered.Count - 1 - i;
                    lanes[c] = ordered.Count;
                }
                double x = Pad + Stub + inText[0] + 4;
                for (int c = 0; c <= max; c++)
                {
                    if (c > 0)
                        x += cols[c - 1].Max(b => b.W) + Stub + (outText[c - 1] > 0 ? outText[c - 1] + 4 : 0) + Gap +
                             lanes[c] * Lane + (inText[c] > 0 ? inText[c] + 4 : 0) + Stub + Gap;
                    foreach (Box b in cols[c]) b.X = x;
                }
                foreach (Box b in g)
                {
                    right = Math.Max(right, b.X + b.W + Stub + b.Out.Select(p => TextW(OutText(b, p))).DefaultIfEmpty(0).Max() + 4);
                    left = Math.Min(left, b.X - Stub - b.In.Select(p => TextW(InText(b, p))).DefaultIfEmpty(0).Max() - 4);
                }
                foreach (var kv in laneOf)
                {
                    double labels = inText[kv.Key.To.Col];
                    kv.Key.LaneX = kv.Key.To.X - Stub - Gap / 2 - (labels > 0 ? labels + 4 : 0) - kv.Value * Lane;
                }
            }

            // What stands at the left of an input pin: an operand, TRUE, "...", or a connector number.
            string InText(Box b, string pin)
            {
                End s;
                if (!source.TryGetValue(b.UId + "|" + pin, out s)) return "";
                switch (s.Kind)
                {
                    case 'o': return s.Label;
                    case 'r': return "TRUE";
                    case 'x': return "...";
                    default:
                        Link l = links.FirstOrDefault(k => k.To == b && k.Pin == pin);
                        return l != null && !l.Wire ? "(" + l.Number + ")" : "";
                }
            }

            // What stands at the right of an output pin: operands, and connector numbers.
            string OutText(Box b, string pin)
            {
                List<End> t;
                var parts = new List<string>();
                if (targets.TryGetValue(b.UId + "|" + pin, out t)) parts.AddRange(t.Where(e => e.Kind == 'o').Select(e => e.Label));
                parts.AddRange(links.Where(l => !l.Wire && l.From.Box == b && l.From.Pin == pin).Select(l => "(" + l.Number + ")").Distinct());
                return string.Join(", ", parts);
            }

            // -------------------------------------------------------------- painting

            void Paint(StringBuilder svg, ref double left, ref double right)
            {
                var wires = new StringBuilder();
                var rects = new StringBuilder();
                var texts = new StringBuilder();
                var circles = new StringBuilder();
                Action<double, double, string, string, string> text = (x, y, s, cls, anchor) =>
                {
                    texts.Append("<text x=\"").Append(FbdDrawing.N(x)).Append("\" y=\"").Append(FbdDrawing.N(y)).Append('"');
                    if (cls != null) texts.Append(" class=\"").Append(cls).Append('"');
                    if (anchor != null) texts.Append(" text-anchor=\"").Append(anchor).Append('"');
                    texts.Append('>').Append(Esc(s)).Append("</text>");
                };
                Action<double, double> neg = (x, y) =>
                    circles.Append("<circle class=\"n\" cx=\"").Append(FbdDrawing.N(x)).Append("\" cy=\"").Append(FbdDrawing.N(y)).Append("\" r=\"3.5\"/>");

                foreach (Box b in order)
                {
                    result.Boxes++;
                    rects.Append('M').Append(FbdDrawing.N(b.X)).Append(' ').Append(FbdDrawing.N(b.Y)).Append('h').Append(FbdDrawing.N(b.W))
                         .Append('v').Append(FbdDrawing.N(b.H)).Append('h').Append(FbdDrawing.N(-b.W)).Append('z');
                    text(b.X + b.W / 2, b.Y + 15, b.Header, "h", "middle");
                    if (b.TypeText != null) text(b.X + b.W / 2, b.Y + Head + 8, b.TypeText, "ty", "middle");
                    if (b.Above != null) Label(text, b, b.Above, b.AboveClass, b.Y - 5, ref left);
                    if (b.Below != null) Label(text, b, b.Below, b.BelowClass, b.Y + b.H + 13, ref left);

                    foreach (string pin in b.In)
                    {
                        double py = b.InY(pin);
                        string name = PinName(b, pin);
                        if (name.Length > 0) text(b.X + 4, py + 4, name, "p", null);
                        bool negated = b.Negated.Contains(pin);
                        if (negated) neg(b.X - 3.5, py);
                        wires.Append('M').Append(FbdDrawing.N(b.X - Stub)).Append(' ').Append(FbdDrawing.N(py)).Append('H').Append(FbdDrawing.N(b.X - (negated ? 7 : 0)));
                        End s;
                        if (!source.TryGetValue(b.UId + "|" + pin, out s)) continue;
                        string t = InText(b, pin);
                        if (t.Length > 0)
                            text(b.X - Stub - 3, py + 4, t, s.Kind == 'o' ? OperandClass(t) : s.Kind == 'p' ? "x" : "p", "end");
                        if (s.Kind == 'o') result.Operands++;
                    }
                    foreach (string pin in b.Out)
                    {
                        double py = b.OutY(pin);
                        string name = PinName(b, pin);
                        if (name.Length > 0) text(b.X + b.W - 4, py + 4, name, "p", "end");
                        bool negated = b.Negated.Contains(pin);
                        if (negated) neg(b.X + b.W + 3.5, py);
                        wires.Append('M').Append(FbdDrawing.N(b.X + b.W + (negated ? 7 : 0))).Append(' ').Append(FbdDrawing.N(py)).Append('H').Append(FbdDrawing.N(b.X + b.W + Stub));
                        List<End> t;
                        double x = b.X + b.W + Stub + 3;
                        if (targets.TryGetValue(b.UId + "|" + pin, out t))
                            foreach (End e in t.Where(e => e.Kind == 'o'))
                            {
                                text(x, py + 4, e.Label, OperandClass(e.Label), null);
                                x += TextW(e.Label + ", ");
                                result.Operands++;
                            }
                        // connector numbers; above the line if a wire also leaves this output
                        bool wired = links.Any(l => l.Wire && l.From.Box == b && l.From.Pin == pin);
                        foreach (int n in links.Where(l => !l.Wire && l.From.Box == b && l.From.Pin == pin).Select(l => l.Number).Distinct())
                        {
                            text(x, wired ? py - 4 : py + 4, "(" + n + ")", "x", null);
                            x += TextW("(" + n + "), ");
                        }
                    }
                }

                var trunks = new Dictionary<string, List<double>>();     // "x|output": the y values that meet a lane
                foreach (Link l in links)
                {
                    result.Links++;
                    if (!l.Wire) continue;                              // drawn as numbers at both ends
                    double x1 = l.From.Box.X + l.From.Box.W + Stub, y1 = l.From.Box.OutY(l.From.Pin);
                    double x2 = l.To.X - Stub, y2 = l.To.InY(l.Pin);
                    wires.Append('M').Append(FbdDrawing.N(x1)).Append(' ').Append(FbdDrawing.N(y1));
                    if (l.Bent)
                    {
                        wires.Append('H').Append(FbdDrawing.N(l.LaneX)).Append('V').Append(FbdDrawing.N(y2));
                        string k = FbdDrawing.N(l.LaneX) + "|" + l.From.Key;
                        List<double> ys;
                        if (!trunks.TryGetValue(k, out ys)) trunks[k] = ys = new List<double> { y1 };
                        ys.Add(y2);
                    }
                    wires.Append('H').Append(FbdDrawing.N(x2));
                }
                // A dot where a branch leaves a shared vertical line between its ends.
                foreach (var kv in trunks)
                {
                    double x = double.Parse(kv.Key.Substring(0, kv.Key.IndexOf('|')), CultureInfo.InvariantCulture);
                    double lo = kv.Value.Min(), hi = kv.Value.Max();
                    foreach (double y in kv.Value.Distinct().Where(y => y > lo + 0.5 && y < hi - 0.5))
                        circles.Append("<circle class=\"j\" cx=\"").Append(FbdDrawing.N(x)).Append("\" cy=\"").Append(FbdDrawing.N(y)).Append("\" r=\"2.5\"/>");
                }

                svg.Append("<path class=\"w\" d=\"").Append(wires).Append("\"/>");
                svg.Append("<path class=\"b\" d=\"").Append(rects).Append("\"/>");
                svg.Append(circles).Append(texts);
            }

            // An operand above or below a box, centred (the box is wide enough, see Prepare).
            static void Label(Action<double, double, string, string, string> text, Box b, string s, string cls, double y, ref double left)
            {
                text(b.X + b.W / 2, y, s, cls, "middle");
                left = Math.Min(left, b.X + b.W / 2 - TextW(s) / 2);
            }

            static string Esc(string s)
            {
                return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
            }

            // Everything in the XML must be in the picture.
            void Check()
            {
                if (result.Operands != operandEnds)
                    result.Missing.Add(operandEnds + " operand connections in the XML, " + result.Operands + " drawn");
                if (result.Links != pinLinks)
                    result.Missing.Add(pinLinks + " box-to-box connections in the XML, " + result.Links + " drawn");
                if (result.Boxes != order.Count)
                    result.Missing.Add(order.Count + " boxes in the XML, " + result.Boxes + " drawn");
                foreach (var kv in source.Where(kv => kv.Value.Kind == 'o'))
                {
                    Box b = boxes[kv.Key.Substring(0, kv.Key.IndexOf('|'))];
                    string pin = kv.Key.Substring(kv.Key.IndexOf('|') + 1);
                    if (!b.In.Contains(pin) && !(pin == "operand" && OperandAbove.Contains(b.Name)) && !(Edges.Contains(b.Name) && (pin == "bit" || pin == "in")))
                        result.Missing.Add("operand " + kv.Value.Label + " at hidden pin " + b.Name + "." + pin);
                }
            }
        }
    }
}
