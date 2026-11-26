// One FBD or LAD network (<FlgNet> in the block XML) as SCL-like statements, for reading.
//
// Boxes with an effect become statements, in the order of the network: data flow first,
// otherwise the order of the export (top to bottom). Logic boxes (AND, OR, XOR,
// comparisons, edge detection) become expressions inside them.
//
//   =  box                  #x := <in>;
//   S / R box               IF <in> THEN #x := TRUE; END_IF;
//   SR / RS box             #x := (#x OR <S>) AND NOT <R1>;   // SR flip-flop, reset wins
//   P / N box               P_TRIG(CLK := <in>, M_BIT := #mem)
//   box with EN             IF <EN> THEN ... END_IF;
//   timer, FB call          #T1(IN := <in>, PT := T#5S, Q => #q);   // TON
//   ENO of a call           ENO(#T1)
//
// A result used by more than one box is computed once, as in TIA: shared by an
// IF ... END_IF around all boxes that use it as their condition, or stored in the operand
// of the first "=" box that uses it, or else in RLO1, RLO2, ... (TMP1, ... for non-Bool
// values). Those names only exist in this text.
//
// Anything this converter doesn't know is not guessed: the network is reported as not
// converted, with the reason.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace TiaPortalExport.Docs
{
    class NetworkCode
    {
        public List<string> Lines = new List<string>();
        public string Problem;      // why the network could not be converted; null when it was
        public bool OrderNote;      // boxes that don't depend on each other use the same variables
        public string OrderDetail;
    }

    static class FbdConverter
    {
        public static NetworkCode Convert(XElement flgNet)
        {
            try { return new FbdNetwork(flgNet).Convert(); }
            catch (NotConvertible ex) { return new NetworkCode { Problem = ex.Message }; }
        }
    }

    class FbdNetwork
    {
        enum EndKind { Ident, Pin, Open, Rail }

        class End
        {
            public EndKind Kind;
            public string UId, Pin;
            public string Key { get { return UId + "|" + Pin; } }
        }

        class Node
        {
            public string UId, Kind, Name;       // Kind: Access, Part, Call, Assign
            public int Order;
            public readonly HashSet<string> Negated = new HashSet<string>();
            public bool DisabledEno;
            public string Instance, BlockType, Comment;
            public readonly List<string> Params = new List<string>();
            public readonly Dictionary<string, string> Sections = new Dictionary<string, string>();
            public readonly List<string> Pins = new List<string>();
            public string Operand;               // Access: SCL text
            public bool IsVariable;              // Access: a variable, not a constant
            public bool IsExpression;            // box shown as an expression
            public string Key(string pin) { return UId + "|" + pin; }
        }

        // A value on a wire: a box output, an operand ("id:<uid>") or "true", possibly negated.
        // After: boxes it passes through first (output of an = box, ENO = EN).
        class Val
        {
            public string Key;
            public bool Neg;
            public readonly List<Node> After = new List<Node>();
        }

        class Use
        {
            public Val V;
            public Node Consumer;
            public string Pin;
            public int PinIndex;
        }

        class Stmt
        {
            public Node Box;
            public string Target;        // assignment of an expression box output to an operand
            public Use AssignUse;
            public int Index;
            public Use Cond;             // EN of a box, input of an S/R box
            public readonly HashSet<Stmt> Deps = new HashSet<Stmt>();
            public HashSet<Stmt> AllDeps;
            public readonly List<string> Writes = new List<string>();
            public readonly List<string> Reads = new List<string>();
            public readonly List<string> Comments = new List<string>();
        }

        enum ShareMode { Group, Coil, Temp }

        // A value used more than once: Group = one IF around all its users (every use is a
        // condition); Coil = stored in the operand of the first = box; Temp = RLOn/TMPn.
        class Shared
        {
            public string Key;
            public ShareMode Mode;
            public string Name;          // Coil: the operand; Temp: set when it is first written
            public List<Use> Uses;
            public int DefinedAt;        // statement index of the first use
            public bool IsBool;
        }

        class Group
        {
            public Shared S;
            public bool Neg;
            public int Start, Count;
        }

        static readonly HashSet<string> LogicParts = new HashSet<string> { "A", "O", "X" };
        static readonly Dictionary<string, string> LogicOps = new Dictionary<string, string> { { "A", "AND" }, { "O", "OR" }, { "X", "XOR" } };
        static readonly Dictionary<string, string> CompareOps = new Dictionary<string, string>
            { { "Eq", "=" }, { "Ne", "<>" }, { "Gt", ">" }, { "Ge", ">=" }, { "Lt", "<" }, { "Le", "<=" } };
        static readonly Dictionary<string, string> MathOps = new Dictionary<string, string>
            { { "Add", "+" }, { "Sub", "-" }, { "Mul", "*" }, { "Div", "/" }, { "Mod", "MOD" },
              { "And", "AND" }, { "Or", "OR" }, { "Xor", "XOR" } };
        static readonly HashSet<string> UnaryParts = new HashSet<string> { "Abs", "Inv" };
        static readonly HashSet<string> CoilParts = new HashSet<string> { "Coil", "SCoil", "RCoil" };
        static readonly HashSet<string> OperandParts = new HashSet<string> { "Coil", "SCoil", "RCoil", "Sr", "Rs", "Inc", "Dec" };
        static readonly HashSet<string> EdgeParts = new HashSet<string> { "PBox", "NBox" };
        static readonly HashSet<string> RangeParts = new HashSet<string> { "InRange", "OutRange" };
        static readonly HashSet<string> OutIsReturn = new HashSet<string> { "SEL", "MUX", "LIMIT", "MIN", "MAX" };

        readonly Dictionary<string, Node> nodes = new Dictionary<string, Node>();
        readonly List<Node> boxes = new List<Node>();
        readonly Dictionary<string, End> inputs = new Dictionary<string, End>();
        readonly Dictionary<string, List<End>> outputs = new Dictionary<string, List<End>>();
        readonly Dictionary<string, List<Use>> uses = new Dictionary<string, List<Use>>();      // by value key
        readonly Dictionary<Node, List<Use>> usesBy = new Dictionary<Node, List<Use>>();       // by consumer
        readonly Dictionary<string, List<Use>> usesOfNode = new Dictionary<string, List<Use>>(); // by producing box uid
        readonly Dictionary<Node, Stmt> stmtOf = new Dictionary<Node, Stmt>();
        readonly Dictionary<string, Shared> shared = new Dictionary<string, Shared>();
        readonly Dictionary<int, Group> groupAt = new Dictionary<int, Group>();
        readonly HashSet<int> inGroup = new HashSet<int>();
        List<Stmt> stmts = new List<Stmt>();
        readonly List<string> lines = new List<string>();
        string indent = "";
        Stmt current;
        int tempCount;

        public FbdNetwork(XElement flgNet)
        {
            foreach (XElement section in flgNet.Elements())
                if (section.Name.LocalName != "Parts" && section.Name.LocalName != "Wires")
                    throw new NotConvertible("network element <" + section.Name.LocalName + ">");
            XElement parts = Scl.Child(flgNet, "Parts"), wires = Scl.Child(flgNet, "Wires");
            if (parts != null) ReadParts(parts);
            if (wires != null) ReadWires(wires);
        }

        // ------------------------------------------------------------------ reading

        void ReadParts(XElement parts)
        {
            int order = 0;
            foreach (XElement p in parts.Elements())
            {
                var n = new Node { UId = (string)p.Attribute("UId"), Order = order++ };
                switch (p.Name.LocalName)
                {
                    case "Access":
                        n.Kind = "Access";
                        n.Operand = Scl.Access(p);
                        string scope = (string)p.Attribute("Scope");
                        n.IsVariable = scope == "LocalVariable" || scope == "GlobalVariable";
                        break;
                    case "Part": ReadPart(n, p); boxes.Add(n); break;
                    case "Call": ReadCall(n, p); boxes.Add(n); break;
                    default: throw new NotConvertible("network element <" + p.Name.LocalName + ">");
                }
                if (n.UId == null || nodes.ContainsKey(n.UId)) throw new NotConvertible("element without a unique UId");
                nodes.Add(n.UId, n);
            }
        }

        static void ReadPart(Node n, XElement p)
        {
            n.Kind = "Part";
            n.Name = (string)p.Attribute("Name") ?? "?";
            foreach (XAttribute a in p.Attributes())
            {
                switch (a.Name.LocalName)
                {
                    case "Name": case "UId": case "Version": break;
                    case "DisabledENO": n.DisabledEno = a.Value == "true"; break;
                    default: throw new NotConvertible(n.Name + " box with attribute " + a.Name.LocalName);
                }
            }
            foreach (XElement c in p.Elements())
            {
                switch (c.Name.LocalName)
                {
                    case "Negated": n.Negated.Add((string)c.Attribute("Name")); break;
                    case "TemplateValue": case "AutomaticTyped": break;    // data types, chosen by TIA
                    case "Instance": n.Instance = Scl.Instance(c); break;
                    case "Comment": n.Comment = Scl.CommentText(c); break;
                    default: throw new NotConvertible(n.Name + " box with <" + c.Name.LocalName + ">");
                }
            }
        }

        static void ReadCall(Node n, XElement p)
        {
            n.Kind = "Call";
            XElement info = Scl.Child(p, "CallInfo");
            if (info == null) throw new NotConvertible("call without CallInfo");
            n.Name = (string)info.Attribute("Name") ?? "?";
            n.BlockType = (string)info.Attribute("BlockType");
            foreach (XAttribute a in p.Attributes().Concat(info.Attributes()))
                if (a.Name.LocalName != "UId" && a.Name.LocalName != "Name" && a.Name.LocalName != "BlockType")
                    throw new NotConvertible("call with attribute " + a.Name.LocalName);
            foreach (XElement c in p.Elements())
            {
                if (c == info) continue;
                if (c.Name.LocalName == "Negated") n.Negated.Add((string)c.Attribute("Name"));
                else if (c.Name.LocalName == "Comment") n.Comment = Scl.CommentText(c);
                else throw new NotConvertible("call with <" + c.Name.LocalName + ">");
            }
            foreach (XElement c in info.Elements())
            {
                switch (c.Name.LocalName)
                {
                    case "Instance": n.Instance = Scl.Instance(c); break;
                    case "Parameter":
                        string name = (string)c.Attribute("Name") ?? "?";
                        n.Params.Add(name);
                        n.Sections[name] = (string)c.Attribute("Section") ?? "";
                        break;
                    default: throw new NotConvertible("call with <" + c.Name.LocalName + ">");
                }
            }
            if (n.BlockType == "FB" && n.Instance == null) throw new NotConvertible("FB call without instance");
            if (n.BlockType != "FB" && n.BlockType != "FC") throw new NotConvertible("call of a " + n.BlockType);
        }

        void ReadWires(XElement wires)
        {
            foreach (XElement w in wires.Elements())
            {
                if (w.Name.LocalName != "Wire") throw new NotConvertible("network element <" + w.Name.LocalName + ">");
                foreach (XAttribute a in w.Attributes())
                    if (a.Name.LocalName != "UId") throw new NotConvertible("wire with attribute " + a.Name.LocalName);
                List<End> ends = w.Elements().Select(ReadEnd).ToList();
                if (ends.Count < 2) continue;
                End src = ends[0];
                foreach (End d in ends.Skip(1))
                {
                    switch (d.Kind)
                    {
                        case EndKind.Pin:
                            if (inputs.ContainsKey(d.Key)) throw new NotConvertible("box input with two sources");
                            inputs[d.Key] = src;
                            break;
                        case EndKind.Ident:
                            if (src.Kind != EndKind.Pin) throw new NotConvertible("operand wired to an operand");
                            break;
                        case EndKind.Open: break;
                        default: throw new NotConvertible("wire into the power rail");
                    }
                }
                if (src.Kind == EndKind.Pin)
                {
                    List<End> list;
                    if (!outputs.TryGetValue(src.Key, out list)) outputs[src.Key] = list = new List<End>();
                    list.AddRange(ends.Skip(1));
                }
            }
            foreach (string key in outputs.Keys)
                if (inputs.ContainsKey(key)) throw new NotConvertible("box pin used as input and output");
        }

        End ReadEnd(XElement e)
        {
            string uid = (string)e.Attribute("UId");
            switch (e.Name.LocalName)
            {
                case "NameCon":
                    Node n;
                    if (uid == null || !nodes.TryGetValue(uid, out n) || n.Kind == "Access")
                        throw new NotConvertible("wire to an unknown box");
                    string pin = (string)e.Attribute("Name") ?? "?";
                    if (!n.Pins.Contains(pin)) n.Pins.Add(pin);
                    return new End { Kind = EndKind.Pin, UId = uid, Pin = pin };
                case "IdentCon":
                    Node a;
                    if (uid == null || !nodes.TryGetValue(uid, out a) || a.Kind != "Access")
                        throw new NotConvertible("wire to an unknown operand");
                    return new End { Kind = EndKind.Ident, UId = uid };
                case "OpenCon": return new End { Kind = EndKind.Open };
                case "Powerrail": return new End { Kind = EndKind.Rail };
                default: throw new NotConvertible("wire end <" + e.Name.LocalName + ">");
            }
        }

        // ------------------------------------------------------------------ analysis

        public NetworkCode Convert()
        {
            Classify();
            CollectUses();
            MakeStatements();
            OrderStatements();
            DecideSharing();
            Render();
            string conflict = OrderConflict();
            return new NetworkCode { Lines = lines, OrderNote = conflict != null, OrderDetail = conflict };
        }

        void Classify()
        {
            foreach (Node n in boxes)
            {
                if (n.Kind != "Part") continue;
                if (LogicParts.Contains(n.Name) || CompareOps.ContainsKey(n.Name) || EdgeParts.Contains(n.Name) || RangeParts.Contains(n.Name))
                    n.IsExpression = true;
                else if ((MathOps.ContainsKey(n.Name) || UnaryParts.Contains(n.Name)) && EnAlwaysOn(n) &&
                         !HasDest(n, "eno") && !Dests(n, "out").Any(d => d.Kind == EndKind.Ident))
                    n.IsExpression = true;
                else if (!CoilParts.Contains(n.Name) && n.Name != "Sr" && n.Name != "Rs" && !MathOps.ContainsKey(n.Name) &&
                         !UnaryParts.Contains(n.Name) && n.Name != "Move" && n.Name != "Inc" && n.Name != "Dec" &&
                         n.Instance == null && !n.Pins.Contains("en"))
                    throw new NotConvertible("box '" + n.Name + "' is not supported");
            }
        }

        bool EnAlwaysOn(Node n)
        {
            End e;
            if (!inputs.TryGetValue(n.Key("en"), out e)) return true;
            return (e.Kind == EndKind.Open || e.Kind == EndKind.Rail) && !n.Negated.Contains("en");
        }

        List<End> Dests(Node n, string pin)
        {
            List<End> list;
            return outputs.TryGetValue(n.Key(pin), out list) ? list : new List<End>();
        }

        bool HasDest(Node n, string pin)
        {
            return Dests(n, pin).Any(d => d.Kind != EndKind.Open);
        }

        static bool IsOperandPin(Node n, string pin)
        {
            if (n.Kind != "Part") return false;
            return (pin == "operand" && OperandParts.Contains(n.Name)) || (pin == "bit" && EdgeParts.Contains(n.Name));
        }

        bool IsInOut(Node n, string pin)
        {
            string section;
            return n.Kind == "Call" && n.Sections.TryGetValue(pin, out section) && section == "InOut";
        }

        // The operand wired to an operand pin (= box, S box, edge memory, InOut parameter).
        string Operand(Node n, string pin)
        {
            End e;
            if (!inputs.TryGetValue(n.Key(pin), out e) || e.Kind != EndKind.Ident)
                throw new NotConvertible(Describe(n) + ": " + pin + " is not an operand");
            Node a = nodes[e.UId];
            if (!a.IsVariable) throw new NotConvertible(Describe(n) + ": " + pin + " is a constant");
            return a.Operand;
        }

        Val Resolve(Node n, string pin)
        {
            End e;
            if (!inputs.TryGetValue(n.Key(pin), out e)) return null;
            Val v = ResolveEnd(e);
            if (v == null)
            {
                if (pin != "en") return null;          // unconnected input
                v = new Val { Key = "true" };          // unconnected EN: always on
            }
            if (n.Negated.Contains(pin)) v.Neg = !v.Neg;
            return v;
        }

        Val ResolveEnd(End e)
        {
            switch (e.Kind)
            {
                case EndKind.Open: return null;
                case EndKind.Rail: return new Val { Key = "true" };
                case EndKind.Ident: return new Val { Key = "id:" + e.UId };
            }
            Node n = nodes[e.UId];
            Val v;
            if (n.Kind == "Part" && CoilParts.Contains(n.Name) && e.Pin == "out")
            {
                // An =, S or R box passes its input on.
                if (n.Negated.Contains("in"))
                    throw new NotConvertible("the output of " + CoilName(n.Name) + " box with a negated input goes on to another box " +
                                             "(it is not certain whether the negation is passed on)");
                v = Resolve(n, "in");
                if (v == null) throw new NotConvertible(Describe(n) + " without input");
            }
            else if (n.DisabledEno && e.Pin == "eno")
            {
                v = Resolve(n, "en") ?? new Val { Key = "true" };     // ENO = EN for these boxes
            }
            else if (n.Kind == "Part" && n.Name == "Move" && e.Pin.StartsWith("out", StringComparison.Ordinal) && EnAlwaysOn(n))
            {
                v = Resolve(n, "in");
                if (v == null) throw new NotConvertible("MOVE without input");
            }
            else
            {
                return new Val { Key = n.Key(e.Pin), Neg = n.Negated.Contains(e.Pin) };
            }
            v.After.Add(n);
            return v;
        }

        // Input pins in their natural order: call parameters as declared, in1, in2, ... by
        // number, other boxes in the order of the wires.
        IEnumerable<string> PinOrder(Node n)
        {
            if (n.Kind == "Call") return new[] { "en" }.Concat(n.Params).Concat(n.Pins).Distinct();
            return n.Pins.OrderBy(p => IsNumberedIn(p) ? 1 : 0).ThenBy(p => IsNumberedIn(p) ? int.Parse(p.Substring(2)) : 0);
        }

        static string CoilName(string part)
        {
            return part == "SCoil" ? "an S" : part == "RCoil" ? "an R" : "an =";
        }

        IEnumerable<string> ValuePins(Node n)
        {
            return PinOrder(n).Where(p => inputs.ContainsKey(n.Key(p)) && !IsOperandPin(n, p) && !IsInOut(n, p));
        }

        void AddUse(Val v, Node consumer, string pin, int index)
        {
            var u = new Use { V = v, Consumer = consumer, Pin = pin, PinIndex = index };
            List<Use> list;
            if (!uses.TryGetValue(v.Key, out list)) uses[v.Key] = list = new List<Use>();
            list.Add(u);
            if (!usesBy.TryGetValue(consumer, out list)) usesBy[consumer] = list = new List<Use>();
            list.Add(u);
            int bar = v.Key.IndexOf('|');
            if (bar > 0)
            {
                string uid = v.Key.Substring(0, bar);
                if (!usesOfNode.TryGetValue(uid, out list)) usesOfNode[uid] = list = new List<Use>();
                list.Add(u);
            }
        }

        void CollectUses()
        {
            foreach (Node n in boxes)
            {
                int index = 0;
                foreach (string pin in ValuePins(n))
                {
                    Val v = Resolve(n, pin);
                    if (v != null) AddUse(v, n, pin, index++);
                }
                foreach (string pin in n.Pins.Where(p => IsInOut(n, p) && InOutWired(n, p))) Operand(n, pin);   // must be operands
            }
        }

        // An InOut parameter of an FB may be left unconnected.
        bool InOutWired(Node n, string pin)
        {
            End e;
            return inputs.TryGetValue(n.Key(pin), out e) && e.Kind != EndKind.Open;
        }

        Use UseOf(Node n, string pin)
        {
            List<Use> list;
            return usesBy.TryGetValue(n, out list) ? list.FirstOrDefault(u => u.Pin == pin) : null;
        }

        Use NeedUse(Node n, string pin)
        {
            Use u = UseOf(n, pin);
            if (u == null) throw new NotConvertible(Describe(n) + ": input " + pin + " is not connected");
            return u;
        }

        void MakeStatements()
        {
            foreach (Node n in boxes)
            {
                if (n.IsExpression)
                {
                    // An expression box whose output goes straight to an operand.
                    foreach (string pin in n.Pins.Where(p => outputs.ContainsKey(n.Key(p))))
                    {
                        foreach (End d in Dests(n, pin).Where(d => d.Kind == EndKind.Ident))
                        {
                            var assign = new Node { Kind = "Assign", UId = n.UId + "#" + pin, Order = n.Order, Name = n.Name };
                            var v = new Val { Key = n.Key(pin), Neg = n.Negated.Contains(pin) };
                            AddUse(v, assign, "in", 0);
                            var s = new Stmt { Box = assign, Target = nodes[d.UId].Operand, AssignUse = UseOf(assign, "in") };
                            s.Writes.Add(s.Target);
                            stmts.Add(s);
                            stmtOf[assign] = s;
                        }
                    }
                    if (!usesOfNode.ContainsKey(n.UId) && !n.Pins.Any(p => Dests(n, p).Any(d => d.Kind == EndKind.Ident)))
                        throw new NotConvertible(Describe(n) + ": output is not used");
                    continue;
                }

                var st = new Stmt { Box = n };
                if (CoilParts.Contains(n.Name) && n.Kind == "Part")
                {
                    st.Writes.Add(Operand(n, "operand"));
                    if (n.Name != "Coil") st.Cond = NeedUse(n, "in");
                }
                else
                {
                    if (OperandParts.Contains(n.Name) && n.Kind == "Part") st.Writes.Add(Operand(n, "operand"));
                    st.Cond = UseOf(n, "en");
                }
                foreach (string pin in n.Pins)
                {
                    if (IsInOut(n, pin) && InOutWired(n, pin)) st.Writes.Add(Operand(n, pin));
                    foreach (End d in Dests(n, pin).Where(d => d.Kind == EndKind.Ident)) st.Writes.Add(nodes[d.UId].Operand);
                }
                if (n.Comment != null) st.Comments.Add(n.Comment);
                stmts.Add(st);
                stmtOf[n] = st;
            }
        }

        readonly Dictionary<Node, HashSet<Stmt>> producerMemo = new Dictionary<Node, HashSet<Stmt>>();

        // Statements that must run before a value can be read.
        HashSet<Stmt> Producers(Val v)
        {
            var set = new HashSet<Stmt>();
            foreach (Node n in v.After) set.Add(stmtOf[n]);
            int bar = v.Key.IndexOf('|');
            if (bar > 0)
            {
                Node n = nodes[v.Key.Substring(0, bar)];
                if (!n.IsExpression) set.Add(stmtOf[n]);
                else set.UnionWith(ProducersOfExpression(n));
            }
            return set;
        }

        HashSet<Stmt> ProducersOfExpression(Node n)
        {
            HashSet<Stmt> set;
            if (producerMemo.TryGetValue(n, out set)) return set;
            producerMemo[n] = set = new HashSet<Stmt>();
            List<Use> list;
            if (usesBy.TryGetValue(n, out list))
                foreach (Use u in list) set.UnionWith(Producers(u.V));
            return set;
        }

        void OrderStatements()
        {
            foreach (Stmt s in stmts)
            {
                List<Use> list;
                if (usesBy.TryGetValue(s.Box, out list))
                    foreach (Use u in list) s.Deps.UnionWith(Producers(u.V));
                s.Deps.Remove(s);
            }

            // Data flow first; otherwise the order of the export.
            var ordered = new List<Stmt>();
            var done = new HashSet<Stmt>();
            var remaining = new List<Stmt>(stmts);
            while (remaining.Count > 0)
            {
                Stmt next = remaining.FirstOrDefault(s => s.Deps.All(done.Contains));
                if (next == null) throw new NotConvertible("boxes depend on each other in a loop");
                remaining.Remove(next);
                done.Add(next);
                next.Index = ordered.Count;
                ordered.Add(next);
            }
            stmts = ordered;

            foreach (Stmt s in stmts)
            {
                s.AllDeps = new HashSet<Stmt>(s.Deps);
                foreach (Stmt d in s.Deps) s.AllDeps.UnionWith(d.AllDeps);
            }

            // Edge memory bits are written where the edge box is evaluated; box comments
            // go above that statement.
            foreach (Node n in boxes.Where(b => b.IsExpression))
            {
                Stmt at = stmts[EvalIndex(n)];
                if (EdgeParts.Contains(n.Name)) at.Writes.Add(Operand(n, "bit"));
                if (n.Comment != null) at.Comments.Add(n.Comment);
            }
        }

        readonly Dictionary<Node, int> evalMemo = new Dictionary<Node, int>();

        // The statement where an expression box is evaluated: its first user.
        int EvalIndex(Node n)
        {
            int index;
            if (evalMemo.TryGetValue(n, out index)) return index;
            index = int.MaxValue;
            List<Use> list;
            if (usesOfNode.TryGetValue(n.UId, out list))
                foreach (Use u in list) index = Math.Min(index, UseIndex(u));
            if (index == int.MaxValue) throw new NotConvertible(Describe(n) + ": output is not used");
            evalMemo[n] = index;
            return index;
        }

        int UseIndex(Use u)
        {
            return u.Consumer.IsExpression ? EvalIndex(u.Consumer) : stmtOf[u.Consumer].Index;
        }

        // ------------------------------------------------------------------ shared values

        bool WrittenInNetwork(string operand, Stmt except)
        {
            return stmts.Any(s => s != except && s.Writes.Any(w => Overlaps(w, operand)));
        }

        static bool Overlaps(string a, string b)
        {
            if (a == b) return true;
            return Prefix(a, b) || Prefix(b, a);
        }

        static bool Prefix(string whole, string part)
        {
            return whole.Length > part.Length && whole.StartsWith(part, StringComparison.Ordinal) &&
                   (whole[part.Length] == '.' || whole[part.Length] == '[');
        }

        // A value that may be read again at every use without changing the result.
        bool IsReadable(string key)
        {
            if (IsConstantTrue(key)) return true;
            if (key.StartsWith("id:", StringComparison.Ordinal))
            {
                Node a = nodes[key.Substring(3)];
                return !a.IsVariable || !WrittenInNetwork(a.Operand, null);
            }
            Node n = nodes[key.Substring(0, key.IndexOf('|'))];
            if (n.IsExpression) return false;
            if ((n.Name == "Sr" || n.Name == "Rs") && n.Kind == "Part")
                return !WrittenInNetwork(Operand(n, "operand"), stmtOf[n]);
            return true;    // outputs of timers, FB calls, ENO: only changed by their own call
        }

        bool IsCondition(Use u)
        {
            Node c = u.Consumer;
            if (c.IsExpression || c.Kind == "Assign") return false;
            Stmt s = stmtOf[c];
            return s.Cond == u;
        }

        void DecideSharing()
        {
            foreach (KeyValuePair<string, List<Use>> kv in uses)
            {
                if (kv.Value.Count < 2 || IsReadable(kv.Key)) continue;
                List<Use> list = kv.Value.OrderBy(UseIndex).ThenBy(u => u.Consumer.Order).ThenBy(u => u.PinIndex).ToList();
                var s = new Shared { Key = kv.Key, Uses = list, DefinedAt = UseIndex(list[0]), IsBool = IsBool(kv.Key, list) };
                shared[kv.Key] = s;

                Use first = list[0];
                if (ConsecutiveConditions(list, first.V.Neg))
                    s.Mode = ShareMode.Group;
                else if (first.Consumer.Kind == "Part" && first.Consumer.Name == "Coil" && first.Pin == "in" && !first.V.Neg &&
                         PrivateOperand(Operand(first.Consumer, "operand"), stmtOf[first.Consumer]))
                {
                    s.Mode = ShareMode.Coil;
                    s.Name = Operand(first.Consumer, "operand");
                }
                else s.Mode = ShareMode.Temp;
            }

            // A group must not contain a statement that needs a new RLO/TMP (it would be
            // computed inside the IF) and groups must not overlap. A value that can't be
            // grouped gets a name instead; then start over.
            bool changed;
            do
            {
                changed = false;
                groupAt.Clear();
                inGroup.Clear();
                foreach (Shared s in shared.Values.OrderBy(x => x.DefinedAt).ThenBy(x => x.Uses[0].Consumer.Order))
                {
                    if (s.Mode == ShareMode.Group)
                    {
                        if (!AddGroup(s, s.DefinedAt, s.Uses.Count, s.Uses[0].V.Neg))
                        {
                            s.Mode = ShareMode.Temp;
                            changed = true;
                            break;
                        }
                        continue;
                    }
                    // A named value: consecutive boxes that use it as their condition share one IF.
                    var conds = s.Uses.Where(IsCondition).ToList();
                    int i = 0;
                    while (i < conds.Count)
                    {
                        int j = i;
                        while (j + 1 < conds.Count && UseIndex(conds[j + 1]) == UseIndex(conds[j]) + 1 && conds[j + 1].V.Neg == conds[i].V.Neg) j++;
                        if (j > i) AddGroup(s, UseIndex(conds[i]), j - i + 1, conds[i].V.Neg);
                        i = j + 1;
                    }
                }
            } while (changed);
        }

        bool AddGroup(Shared s, int start, int count, bool neg)
        {
            for (int k = start; k < start + count; k++)
                if (inGroup.Contains(k)) return false;
            if (shared.Values.Any(o => o.Mode == ShareMode.Temp && o.DefinedAt > start && o.DefinedAt < start + count))
                return false;
            groupAt[start] = new Group { S = s, Start = start, Count = count, Neg = neg };
            for (int k = start; k < start + count; k++) inGroup.Add(k);
            return true;
        }

        bool ConsecutiveConditions(List<Use> list, bool neg)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (!IsCondition(list[i]) || list[i].V.Neg != neg) return false;
                if (i > 0 && UseIndex(list[i]) != UseIndex(list[i - 1]) + 1) return false;
            }
            return true;
        }

        // An operand only this = box writes and nothing in the network reads.
        bool PrivateOperand(string operand, Stmt coil)
        {
            if (WrittenInNetwork(operand, coil)) return false;
            foreach (Node a in nodes.Values.Where(x => x.Kind == "Access" && x.IsVariable))
                if (Overlaps(a.Operand, operand) && uses.ContainsKey("id:" + a.UId)) return false;
            foreach (Node n in boxes)
                foreach (string pin in n.Pins.Where(p => IsOperandPin(n, p) || (IsInOut(n, p) && InOutWired(n, p))))
                    if (!(n == coil.Box && pin == "operand") && Overlaps(Operand(n, pin), operand)) return false;
            return true;
        }

        // TRUE, or an AND box of only TRUE inputs (a branch that starts at TRUE).
        bool IsConstantTrue(string key)
        {
            if (key == "true") return true;
            if (key.StartsWith("id:", StringComparison.Ordinal))
            {
                Node a = nodes[key.Substring(3)];
                return !a.IsVariable && a.Operand == "TRUE";
            }
            int bar = key.IndexOf('|');
            Node n = nodes[key.Substring(0, bar)];
            List<Use> ins;
            if (!n.IsExpression || n.Name != "A" || n.Negated.Contains("out") || !usesBy.TryGetValue(n, out ins)) return false;
            return ins.All(u => !u.V.Neg && IsConstantTrue(u.V.Key));
        }

        bool IsBool(string key, List<Use> list)
        {
            int bar = key.IndexOf('|');
            if (bar > 0)
            {
                Node n = nodes[key.Substring(0, bar)];
                string pin = key.Substring(bar + 1);
                return pin == "eno" || LogicParts.Contains(n.Name) || CompareOps.ContainsKey(n.Name) ||
                       EdgeParts.Contains(n.Name) || RangeParts.Contains(n.Name);
            }
            return list.Any(u => u.Pin == "en" || LogicParts.Contains(u.Consumer.Name) || CoilParts.Contains(u.Consumer.Name));
        }

        // ------------------------------------------------------------------ rendering

        void Render()
        {
            for (int i = 0; i < stmts.Count;)
            {
                current = stmts[i];
                EmitTempsDefinedAt(i);
                Group g;
                if (groupAt.TryGetValue(i, out g))
                {
                    Expr head = g.S.Mode == ShareMode.Group ? RawExpr(g.S.Key) : NameOf(g.S);
                    if (g.Neg) head = Expr.Not(head);
                    Track(head);
                    var body = new List<string>();
                    for (int k = i; k < i + g.Count; k++)
                    {
                        current = stmts[k];
                        foreach (string c in stmts[k].Comments) body.Add("// " + Flat(c));
                        body.AddRange(Body(stmts[k]));
                    }
                    Add(IfBlock(head, body));
                    i += g.Count;
                }
                else
                {
                    foreach (string c in current.Comments) Add(new[] { "// " + Flat(c) });
                    Add(WithCondition(current, Body(current)));
                    i++;
                }
            }
        }

        static string Flat(string s)
        {
            return s.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        }

        void Add(IEnumerable<string> ls)
        {
            foreach (string l in ls) lines.Add(indent + l);
        }

        // RLO/TMP values are written just before the statement that first needs them.
        void EmitTempsDefinedAt(int index)
        {
            foreach (Shared s in shared.Values.Where(x => x.DefinedAt == index && x.Mode == ShareMode.Temp)
                                              .OrderBy(x => x.Uses[0].Consumer.Order).ThenBy(x => x.Uses[0].PinIndex))
                EnsureTemp(s);
        }

        void EnsureTemp(Shared s)
        {
            if (s.Mode != ShareMode.Temp || s.Name != null) return;
            Expr e = RawExpr(s.Key);     // may write other temps first
            s.Name = (s.IsBool ? "RLO" : "TMP") + (++tempCount);
            Track(e);
            Add(e.Layout(s.Name + " := ", ";"));
        }

        Expr NameOf(Shared s)
        {
            EnsureTemp(s);
            return Expr.Leaf(s.Name);
        }

        void Track(Expr e)
        {
            current.Reads.AddRange(e.Reads());
        }

        Expr BuildUse(Use u)
        {
            Shared s;
            Expr e;
            if (shared.TryGetValue(u.V.Key, out s))
            {
                if (s.Mode == ShareMode.Group)
                {
                    // Only the condition of a box inside the IF that already checks it.
                    if (!IsCondition(u) || !inGroup.Contains(stmtOf[u.Consumer].Index))
                        throw new InvalidOperationException("grouped value used outside its IF");
                    return Expr.True;
                }
                e = s.Mode == ShareMode.Coil && u == s.Uses[0] ? RawExpr(u.V.Key) : NameOf(s);
            }
            else e = RawExpr(u.V.Key);
            return u.V.Neg ? Expr.Not(e) : e;
        }

        Expr RawExpr(string key)
        {
            if (key == "true") return Expr.True;
            if (key.StartsWith("id:", StringComparison.Ordinal))
            {
                Node a = nodes[key.Substring(3)];
                return Expr.Leaf(a.Operand, a.IsVariable);
            }
            int bar = key.IndexOf('|');
            Node n = nodes[key.Substring(0, bar)];
            string pin = key.Substring(bar + 1);
            return n.IsExpression ? BoxExpr(n, pin) : OutputLeaf(n, pin);
        }

        Expr BoxExpr(Node n, string pin)
        {
            if (pin != "out") throw new NotConvertible(Describe(n) + ": output " + pin);
            List<Use> ins;
            usesBy.TryGetValue(n, out ins);
            ins = ins ?? new List<Use>();
            foreach (string p in n.Pins.Where(p => inputs.ContainsKey(n.Key(p)) && !IsOperandPin(n, p)))
                if (!ins.Any(u => u.Pin == p) && p != "en") throw new NotConvertible(Describe(n) + ": input " + p + " is not connected");

            if (LogicParts.Contains(n.Name))
            {
                var args = ins.Where(u => IsNumberedIn(u.Pin)).Select(BuildUse).ToList();
                if (args.Count != ins.Count) throw new NotConvertible(Describe(n) + " with unexpected inputs");
                return Expr.Bin(LogicOps[n.Name], args);
            }
            if (CompareOps.ContainsKey(n.Name))
                return Expr.Bin(CompareOps[n.Name], new[] { BuildUse(NeedUse(n, "in1")), BuildUse(NeedUse(n, "in2")) });
            if (RangeParts.Contains(n.Name))
                return Expr.Fn(n.Name == "InRange" ? "IN_RANGE" : "OUT_RANGE", new[] { "MIN", "VAL", "MAX" },
                               new[] { BuildUse(NeedUse(n, "min")), BuildUse(NeedUse(n, "in")), BuildUse(NeedUse(n, "max")) });
            if (EdgeParts.Contains(n.Name))
                return Expr.Fn(n.Name == "PBox" ? "P_TRIG" : "N_TRIG", new[] { "CLK", "M_BIT" },
                               new[] { BuildUse(NeedUse(n, "in")), Expr.Leaf(Operand(n, "bit"), true) });
            return MathExpr(n);
        }

        static bool IsNumberedIn(string pin)
        {
            return pin.Length > 2 && pin.StartsWith("in", StringComparison.Ordinal) && pin.Substring(2).All(char.IsDigit);
        }

        Expr MathExpr(Node n)
        {
            List<Use> ins;
            usesBy.TryGetValue(n, out ins);
            ins = (ins ?? new List<Use>()).Where(u => u.Pin != "en").ToList();
            if (n.Name == "Abs") return Expr.Fn("ABS", null, new[] { BuildUse(NeedUse(n, "in")) });
            if (n.Name == "Inv") return Expr.Not(BuildUse(NeedUse(n, "in")));
            if (ins.Count < 2 || ins.Any(u => !IsNumberedIn(u.Pin))) throw new NotConvertible(Describe(n) + " with unexpected inputs");
            return Expr.Bin(MathOps[n.Name], ins.Select(BuildUse));
        }

        Expr OutputLeaf(Node n, string pin)
        {
            if (pin == "eno") return Expr.Leaf("ENO(" + Callee(n) + ")");
            if (n.Kind == "Part" && (n.Name == "Sr" || n.Name == "Rs") && pin == "q") return Expr.Leaf(Operand(n, "operand"), true);
            if (n.Instance != null && !IsReturn(n, pin)) return Expr.Leaf(n.Instance + "." + Scl.Name(pin));
            throw new NotConvertible("output " + pin + " of " + Describe(n) + " goes straight into another box");
        }

        List<string> WithCondition(Stmt s, List<string> body)
        {
            if (s.Cond == null) return body;
            Expr c = BuildUse(s.Cond);
            if (c.IsTrue) return body;
            Track(c);
            return IfBlock(c, body);
        }

        static List<string> IfBlock(Expr cond, List<string> body)
        {
            List<string> head = cond.Layout("IF ", " THEN");
            if (head.Count == 1 && body.Count == 1 && head[0].Length + body[0].Length + 9 <= Expr.LineLimit)
                return new List<string> { head[0] + " " + body[0] + " END_IF;" };
            var result = new List<string>();
            if (head.Count == 1) result.Add(head[0]);
            else { result.AddRange(cond.Layout("IF ", "")); result.Add("THEN"); }
            result.AddRange(body.Select(l => "    " + l));
            result.Add("END_IF;");
            return result;
        }

        List<string> Body(Stmt s)
        {
            if (s.Target != null)
            {
                Expr e = BuildUse(s.AssignUse);
                Track(e);
                return e.Layout(s.Target + " := ", ";");
            }
            Node n = s.Box;
            if (n.Kind == "Part")
            {
                switch (n.Name)
                {
                    case "Coil":
                    {
                        Expr e = BuildUse(NeedUse(n, "in"));
                        Track(e);
                        return e.Layout(Operand(n, "operand") + " := ", ";");
                    }
                    case "SCoil": return new List<string> { Operand(n, "operand") + " := TRUE;" };
                    case "RCoil": return new List<string> { Operand(n, "operand") + " := FALSE;" };
                    case "Sr":
                    case "Rs":
                    {
                        string op = Operand(n, "operand");
                        bool sr = n.Name == "Sr";
                        Expr set = BuildUse(NeedUse(n, sr ? "s" : "s1")), reset = BuildUse(NeedUse(n, sr ? "r1" : "r"));
                        Expr self = Expr.Leaf(op, true);
                        Expr e = sr ? Expr.Bin("AND", new[] { Expr.Bin("OR", new[] { self, set }), Expr.Not(reset) })
                                    : Expr.Bin("OR", new[] { Expr.Bin("AND", new[] { self, Expr.Not(reset) }), set });
                        Track(e);
                        return e.Layout(op + " := ", sr ? ";   // SR flip-flop, reset wins" : ";   // RS flip-flop, set wins");
                    }
                    case "Inc": case "Dec":
                    {
                        string op = Operand(n, "operand");
                        current.Reads.Add(op);
                        return new List<string> { op + " := " + op + (n.Name == "Inc" ? " + 1;" : " - 1;") };
                    }
                    case "Move":
                        return MoveBody(n);
                }
                if (MathOps.ContainsKey(n.Name) || UnaryParts.Contains(n.Name))
                {
                    if (Dests(n, "out").Any(d => d.Kind == EndKind.Pin))
                        throw new NotConvertible("result of " + Describe(n) + " with EN goes straight into another box");
                    Expr e = MathExpr(n);
                    Track(e);
                    var result = new List<string>();
                    foreach (string target in IdentTargets(n, "out")) result.AddRange(e.Layout(target + " := ", ";"));
                    return result;
                }
            }
            return CallBody(n);
        }

        List<string> IdentTargets(Node n, string pin)
        {
            var targets = Dests(n, pin).Where(d => d.Kind == EndKind.Ident).Select(d => nodes[d.UId].Operand).ToList();
            if (targets.Count > 0 && n.Negated.Contains(pin)) throw new NotConvertible(Describe(n) + ": negated output " + pin);
            return targets;
        }

        List<string> MoveBody(Node n)
        {
            Expr value = BuildUse(NeedUse(n, "in"));
            Track(value);
            var result = new List<string>();
            string first = null;
            foreach (string pin in n.Pins.Where(p => p.StartsWith("out", StringComparison.Ordinal)))
            {
                foreach (string target in IdentTargets(n, pin))
                {
                    Expr e = first == null || value.Op == null ? value : Expr.Leaf(first);
                    result.AddRange(e.Layout(target + " := ", ";"));
                    if (first == null) first = target;
                }
            }
            return result;
        }

        string Callee(Node n)
        {
            if (n.Instance != null) return n.Instance;
            if (n.Kind == "Call") return Scl.Quoted(n.Name);
            return n.Name;
        }

        bool IsReturn(Node n, string pin)
        {
            if (n.Kind == "Call") { string sec; return n.Sections.TryGetValue(pin, out sec) && sec == "Return"; }
            return pin.Equals("RET_VAL", StringComparison.OrdinalIgnoreCase) || (pin == "OUT" && OutIsReturn.Contains(n.Name));
        }

        List<string> CallBody(Node n)
        {
            string comment = n.Kind == "Call" ? (n.BlockType == "FB" ? "FB " + Scl.Quoted(n.Name) : null)
                                              : (n.Instance != null ? n.Name : null);
            IEnumerable<string> pins = PinOrder(n);
            var args = new List<KeyValuePair<string, Expr>>();     // "NAME := " / "NAME => " and the value
            string ret = null;
            foreach (string pin in pins)
            {
                if (pin == "en" || pin == "eno") continue;
                bool isInput = inputs.ContainsKey(n.Key(pin)), isOutput = outputs.ContainsKey(n.Key(pin));
                if (isInput)
                {
                    if (IsInOut(n, pin))
                    {
                        if (InOutWired(n, pin)) args.Add(new KeyValuePair<string, Expr>(Scl.Name(pin) + " := ", Expr.Leaf(Operand(n, pin))));
                        continue;
                    }
                    Use u = UseOf(n, pin);
                    if (u == null) continue;     // not connected
                    Expr e = BuildUse(u);
                    Track(e);
                    args.Add(new KeyValuePair<string, Expr>(Scl.Name(pin) + " := ", e));
                }
                else if (isOutput)
                {
                    List<string> targets = IdentTargets(n, pin);
                    if (targets.Count == 0) continue;
                    if (targets.Count > 1) throw new NotConvertible(Describe(n) + ": output " + pin + " goes to several operands");
                    if (IsReturn(n, pin)) ret = targets[0];
                    else args.Add(new KeyValuePair<string, Expr>(Scl.Name(pin) + " => ", Expr.Leaf(targets[0])));
                }
            }
            foreach (string pin in n.Pins.Where(p => IsReturn(n, p) && Dests(n, p).Any(d => d.Kind == EndKind.Pin)))
                throw new NotConvertible("return value of " + Describe(n) + " goes straight into another box");

            string prefix = (ret != null ? ret + " := " : "") + Callee(n) + "(";
            string tail = comment != null ? "   // " + comment : "";
            string oneLine = prefix + string.Join(", ", args.Select(a => a.Key + a.Value.Flat())) + ");";
            if (oneLine.Length <= Expr.LineLimit || args.Count == 0) return new List<string> { oneLine + tail };
            var result = new List<string> { prefix + tail };
            for (int i = 0; i < args.Count; i++)
                result.AddRange(args[i].Value.Layout("    " + args[i].Key, i < args.Count - 1 ? "," : ");"));
            return result;
        }

        string Describe(Node n)
        {
            if (n.Kind == "Call") return (n.BlockType ?? "") + " call " + Scl.Quoted(n.Name);
            return n.Name + " box";
        }

        // ------------------------------------------------------------------ order check

        // Two statements that don't depend on each other but touch the same variable: their
        // order (taken from the export) matters. Returns a description of the first such pair.
        string OrderConflict()
        {
            for (int i = 0; i < stmts.Count; i++)
            {
                for (int j = i + 1; j < stmts.Count; j++)
                {
                    Stmt a = stmts[i], b = stmts[j];
                    if (b.AllDeps.Contains(a)) continue;
                    foreach (string w in a.Writes)
                    {
                        string x = b.Reads.FirstOrDefault(r => Overlaps(w, r));
                        if (x != null) return "statement " + (i + 1) + " writes " + w + ", statement " + (j + 1) + " reads " + x;
                        x = b.Writes.FirstOrDefault(r => Overlaps(w, r));
                        if (x != null) return "statements " + (i + 1) + " and " + (j + 1) + " both write " + w + " / " + x;
                    }
                    foreach (string w in b.Writes)
                    {
                        string x = a.Reads.FirstOrDefault(r => Overlaps(w, r));
                        if (x != null) return "statement " + (j + 1) + " writes " + w + ", statement " + (i + 1) + " reads " + x;
                    }
                }
            }
            return null;
        }
    }
}
