// What each block's own code reads and writes, read from the XML export. The connections
// diagrams use it: two blocks are connected by data when one writes a variable that the
// other reads (a global variable, or a variable in an FB's instance DB).
//
//   FBD/LAD  an operand wired into a box input is read; an operand at a box output, or the
//            operand of an =, S, R, SR or RS box, is written. The edge memory of a P or N
//            box, the operand of INC/DEC and an operand at an InOut parameter of a call are
//            read and written.
//   SCL      an operand before := is written, before += -= *= /= read and written. In a call,
//            after => it is written, after := read (read and written at an InOut parameter
//            of a block in this PLC). Everything else is read.
//
// A path is the operand without array indexes and bit slices: "Tank_DB".Valve[2].Open and
// "Tank_DB".Valve[3].Open are both "Tank_DB".Valve.Open. Absolute addresses (%DB12.DBX0.1)
// are not used for connections.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace TiaPortalExport.Docs
{
    class DataAccess
    {
        public string Path;             // "\"Tank_DB\".Level.Max" or "#Motor.Running"
        public bool Read, Write;
        public int Network;             // first network that uses it (1-based)

        public bool Global { get { return Path.StartsWith("\"", StringComparison.Ordinal); } }

        // "Tank_DB" for a global path, "Motor" for a local one
        public string Root
        {
            get
            {
                if (Global) return Path.Substring(1, Path.IndexOf('"', 1) - 1);
                int dot = Path.IndexOf('.');
                return dot < 0 ? Path.Substring(1) : Path.Substring(1, dot - 1);
            }
        }

        // what follows the root: "Level.Max" ("" for the whole variable)
        public string Member
        {
            get
            {
                int start = Global ? Path.IndexOf('"', 1) + 1 : 1 + Root.Length;
                return start < Path.Length ? Path.Substring(start + 1) : "";
            }
        }
    }

    static class DataUse
    {
        static readonly HashSet<string> OperandWritten = new HashSet<string> { "Coil", "SCoil", "RCoil", "Sr", "Rs" };
        static readonly HashSet<string> EdgeBoxes = new HashSet<string> { "PBox", "NBox" };
        static readonly HashSet<string> IncDec = new HashSet<string> { "Inc", "Dec" };
        static readonly HashSet<string> Compound = new HashSet<string> { "+=", "-=", "*=", "/=" };

        // block: the SW.Blocks.* element. SCL parameters that may be InOut are kept in item.PendingParams
        // until every block is read (ResolveParams).
        public static void Collect(XElement block, DocItem item)
        {
            XElement attrs = Scl.Child(block, "AttributeList");
            XElement itf = Scl.Child(attrs, "Interface");
            XElement sections = itf == null ? null : Scl.Child(itf, "Sections");
            if (sections != null)
                foreach (XElement s in Scl.Children(sections, "Section"))
                    foreach (XElement m in Scl.Children(s, "Member"))
                        item.Sections[(string)m.Attribute("Name") ?? ""] = (string)s.Attribute("Name") ?? "";

            XElement objects = Scl.Child(block, "ObjectList");
            if (objects == null) return;
            int number = 0;
            foreach (XElement unit in Scl.Children(objects, "SW.Blocks.CompileUnit"))
            {
                number++;
                XElement source = Scl.Child(Scl.Child(unit, "AttributeList"), "NetworkSource");
                XElement content = source == null ? null : source.Elements().FirstOrDefault();
                if (content == null) continue;
                if (content.Name.LocalName == "FlgNet") Flg(content, number, item);
                else if (content.Name.LocalName == "StructuredText") Scl_(content, number, item);
            }
        }

        static void Add(DocItem item, string path, bool read, bool write, int network)
        {
            if (path == null) return;
            DataAccess a;
            if (!item.Data.TryGetValue(path, out a)) item.Data[path] = a = new DataAccess { Path = path, Network = network };
            a.Read |= read;
            a.Write |= write;
        }

        // The path of an <Access> or <Instance>: quoted root for globals, # for locals; null for anything else.
        public static string PathOf(XElement access)
        {
            string scope = (string)access.Attribute("Scope") ?? "";
            if (scope != "GlobalVariable" && scope != "LocalVariable") return null;
            XElement holder = Scl.Child(access, "Symbol") ?? access;      // <Instance> has its components directly
            var names = Scl.Children(holder, "Component").Select(c => (string)c.Attribute("Name")).Where(n => n != null).ToList();
            if (names.Count == 0) return null;
            return (scope == "GlobalVariable" ? "\"" + names[0] + "\"" : "#" + names[0]) +
                   string.Concat(names.Skip(1).Select(n => "." + n));
        }

        // ------------------------------------------------------------------ FBD / LAD

        static void Flg(XElement flg, int network, DocItem item)
        {
            XElement parts = Scl.Child(flg, "Parts"), wires = Scl.Child(flg, "Wires");
            if (parts == null || wires == null) return;
            var operands = new Dictionary<string, string>();
            var boxes = new Dictionary<string, XElement>();
            foreach (XElement p in parts.Elements())
            {
                string uid = (string)p.Attribute("UId") ?? "";
                if (p.Name.LocalName == "Access") operands[uid] = PathOf(p);
                else if (p.Name.LocalName == "Part" || p.Name.LocalName == "Call")
                {
                    boxes[uid] = p;
                    // a timer or multi-instance is read and written by its box
                    XElement info = p.Name.LocalName == "Call" ? Scl.Child(p, "CallInfo") : p;
                    XElement inst = info == null ? null : Scl.Child(info, "Instance");
                    if (inst != null && (p.Name.LocalName == "Part" || (string)inst.Attribute("Scope") == "LocalVariable"))
                        Add(item, PathOf(inst), true, true, network);
                }
            }
            foreach (XElement w in wires.Elements())
            {
                List<XElement> ends = w.Elements().ToList();
                if (ends.Count < 2) continue;
                XElement src = ends[0];
                string srcUid = (string)src.Attribute("UId") ?? "";
                foreach (XElement d in ends.Skip(1))
                {
                    string uid = (string)d.Attribute("UId") ?? "";
                    if (src.Name.LocalName == "IdentCon" && d.Name.LocalName == "NameCon" && operands.ContainsKey(srcUid))
                    {
                        XElement box;
                        string pin = (string)d.Attribute("Name") ?? "";
                        bool write = false, read = true;
                        if (boxes.TryGetValue(uid, out box))
                        {
                            string name = (string)box.Attribute("Name") ?? "";
                            if (pin == "operand" && OperandWritten.Contains(name)) { write = true; read = false; }
                            else if ((pin == "bit" && EdgeBoxes.Contains(name)) || (pin == "operand" && IncDec.Contains(name))) write = true;
                            else if (box.Name.LocalName == "Call" && Section(box, pin) == "InOut") write = true;
                        }
                        Add(item, operands[srcUid], read, write, network);
                    }
                    else if (src.Name.LocalName == "NameCon" && d.Name.LocalName == "IdentCon" && operands.ContainsKey(uid))
                        Add(item, operands[uid], false, true, network);
                }
            }
        }

        static string Section(XElement call, string pin)
        {
            XElement info = Scl.Child(call, "CallInfo");
            XElement p = info == null ? null : Scl.Children(info, "Parameter").FirstOrDefault(x => (string)x.Attribute("Name") == pin);
            return p == null ? null : (string)p.Attribute("Section");
        }

        // ------------------------------------------------------------------ SCL

        static void Scl_(XElement st, int network, DocItem item)
        {
            foreach (XElement a in st.Descendants().Where(x => x.Name.LocalName == "Access"))
            {
                string path = PathOf(a);
                if (path == null)
                {
                    // the instance of an FB called in SCL: a multi-instance is read and written by the call
                    XElement info = Scl.Child(a, "CallInfo");
                    XElement inst = info == null ? null : Scl.Child(info, "Instance");
                    if (inst != null && (string)inst.Attribute("Scope") == "LocalVariable") Add(item, PathOf(inst), true, true, network);
                    continue;
                }
                bool read = true, write = false;
                XElement parent = a.Parent;
                if (parent != null && parent.Name.LocalName == "Parameter")
                {
                    string before = Previous(a);
                    if (before == "=>") { read = false; write = true; }
                    else if (before == ":=")
                    {
                        XElement callee = parent.Parent;
                        string name = callee == null ? null : (string)callee.Attribute("Name");
                        if (name != null) item.PendingParams.Add(new[] { path, name, (string)parent.Attribute("Name") ?? "" });
                    }
                }
                else if (parent != null && parent.Name.LocalName != "Component")    // not an array index
                {
                    string after = Next(a);
                    if (after == ":=") { read = false; write = true; }
                    else if (after != null && Compound.Contains(after)) write = true;
                }
                Add(item, path, read, write, network);
            }
        }

        // An SCL parameter given with := is also written when it is an InOut parameter of the called block.
        public static void ResolveParams(DocPlc plc)
        {
            var byName = new Dictionary<string, DocItem>(StringComparer.OrdinalIgnoreCase);
            foreach (DocItem b in plc.Blocks) byName[b.Name] = b;
            foreach (DocItem b in plc.Blocks)
            {
                foreach (string[] p in b.PendingParams)
                {
                    DocItem callee;
                    string section;
                    if (byName.TryGetValue(p[1], out callee) && callee.Sections.TryGetValue(p[2], out section) && section == "InOut")
                        b.Data[p[0]].Write = true;
                }
                b.PendingParams.Clear();
            }
        }

        static readonly HashSet<string> Space = new HashSet<string> { "Blank", "NewLine", "LineComment", "Comment" };

        static string Next(XElement e)
        {
            XElement n = e.ElementsAfterSelf().FirstOrDefault(x => !Space.Contains(x.Name.LocalName));
            return n != null && n.Name.LocalName == "Token" ? (string)n.Attribute("Text") : null;
        }

        static string Previous(XElement e)
        {
            XElement n = e.ElementsBeforeSelf().Reverse().FirstOrDefault(x => !Space.Contains(x.Name.LocalName));
            return n != null && n.Name.LocalName == "Token" ? (string)n.Attribute("Text") : null;
        }
    }
}
