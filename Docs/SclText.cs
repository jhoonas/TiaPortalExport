// The text of an SCL network (<StructuredText> in the block XML). TIA stores SCL as a
// list of tokens, blanks, line breaks, comments and operand accesses; written out in
// order they give the code as it is shown in TIA.

using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace TiaPortalExport.Docs
{
    static class SclText
    {
        // Throws NotConvertible for an element it doesn't know.
        public static List<string> Lines(XElement structuredText)
        {
            var sb = new StringBuilder();
            foreach (XElement e in structuredText.Elements()) Append(sb, e);
            var lines = sb.ToString().Split('\n').Select(l => l.TrimEnd()).ToList();
            while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
            return lines;
        }

        static int Num(XElement e)
        {
            int n;
            return int.TryParse((string)e.Attribute("Num"), out n) ? n : 1;
        }

        static void Append(StringBuilder sb, XElement e)
        {
            switch (e.Name.LocalName)
            {
                case "Token": sb.Append((string)e.Attribute("Text")); break;
                case "Blank": sb.Append(' ', Num(e)); break;
                case "NewLine": sb.Append('\n', Num(e)); break;
                case "Text": sb.Append(e.Value); break;        // e.g. the name after REGION
                case "LineComment":
                    // Inserted="true" is a (* ... *) comment, otherwise a // comment.
                    bool block = (string)e.Attribute("Inserted") == "true";
                    sb.Append(block ? "(*" : "//");
                    foreach (XElement c in e.Elements()) Append(sb, c);
                    if (block && (string)e.Attribute("NoClosingBracket") != "true") sb.Append("*)");
                    break;
                case "Access": AppendAccess(sb, e); break;
                default: throw new NotConvertible("SCL element <" + e.Name.LocalName + ">");
            }
        }

        static void AppendAccess(StringBuilder sb, XElement access)
        {
            string scope = (string)access.Attribute("Scope") ?? "";
            switch (scope)
            {
                case "LocalVariable":
                    sb.Append('#');
                    AppendSymbol(sb, access, false);
                    break;
                case "GlobalVariable":
                    AppendSymbol(sb, access, true);
                    break;
                case "Call":
                    AppendChildren(sb, access);
                    break;
                case "LiteralConstant":
                case "TypedConstant":
                    XElement constant = Scl.Child(access, "Constant");
                    string value = constant == null ? null : (string)Scl.Child(constant, "ConstantValue");
                    if (value == null) throw new NotConvertible("SCL constant without value");
                    sb.Append(value);
                    break;
                case "LocalConstant":
                    sb.Append('#').Append(ConstantName(access));
                    break;
                case "GlobalConstant":
                    sb.Append('"').Append(ConstantName(access)).Append('"');
                    break;
                case "PredefinedVariable":
                    XElement pre = Scl.Child(access, "PredefinedVariable");
                    if (pre == null) throw new NotConvertible("SCL predefined variable without name");
                    sb.Append((string)pre.Attribute("Name"));
                    break;
                case "Address":
                    // %DB4330.DBX68.3: <Symbol> with <Address> parts and "." tokens.
                    XElement holder = Scl.Child(access, "Symbol") ?? access;
                    foreach (XElement c in holder.Elements())
                    {
                        if (c.Name.LocalName == "Address") sb.Append(Address(c));
                        else AppendPart(sb, c);
                    }
                    break;
                default: throw new NotConvertible("SCL operand of kind '" + scope + "'");
            }
        }

        static string ConstantName(XElement access)
        {
            string name = (string)Scl.Child(access, "Constant")?.Attribute("Name");
            if (name == null) throw new NotConvertible("SCL constant without name");
            return name;
        }

        static void AppendChildren(StringBuilder sb, XElement e)
        {
            foreach (XElement c in e.Elements()) AppendPart(sb, c);
        }

        // The <Symbol> of a variable access, or the components of an <Instance>. A global
        // name is always shown in quotes, whether or not the XML marks it.
        static void AppendSymbol(StringBuilder sb, XElement access, bool global)
        {
            XElement holder = Scl.Child(access, "Symbol") ?? access;
            bool first = true;
            foreach (XElement c in holder.Elements())
            {
                if (c.Name.LocalName == "Component")
                {
                    AppendComponent(sb, c, first && global);
                    first = false;
                }
                else AppendPart(sb, c);
            }
        }

        static void AppendComponent(StringBuilder sb, XElement c, bool forceQuotes)
        {
            if (Flag(c, "HasHash")) sb.Append('#');
            string name = (string)c.Attribute("Name") ?? "?";
            bool quotes = forceQuotes || Flag(c, "HasQuotes") || Scl.Name(name) != name;   // "2Hz" needs quotes
            sb.Append(quotes ? "\"" + name + "\"" : name);
            foreach (XElement x in c.Elements().Where(x => x.Name.LocalName != "BooleanAttribute")) AppendPart(sb, x);
        }

        // Inside an access: symbols, components, calls and their parameters.
        static void AppendPart(StringBuilder sb, XElement e)
        {
            switch (e.Name.LocalName)
            {
                case "Symbol":
                case "NamelessParameter":
                    AppendChildren(sb, e);
                    break;
                case "Component":
                    AppendComponent(sb, e, false);
                    break;
                case "Instance":
                    string scope = (string)e.Attribute("Scope");
                    if (scope == "LocalVariable") sb.Append('#');
                    else if (scope != "GlobalVariable") throw new NotConvertible("SCL instance of kind '" + scope + "'");
                    AppendSymbol(sb, e, scope == "GlobalVariable");
                    break;
                case "CallInfo":
                    AppendChildren(sb, e);
                    break;
                case "Instruction":
                    // A data type given in the XML is part of the name, as in TIA: PEEK_WORD, SQRT_REAL.
                    sb.Append((string)e.Attribute("Name") ?? "");
                    foreach (XElement t in e.Elements().Where(t => t.Name.LocalName == "TemplateValue"))
                        sb.Append('_').Append(t.Value.Trim().ToUpperInvariant());
                    AppendChildren(sb, e);
                    break;
                case "TemplateValue":
                    break;      // written with the instruction name
                case "Parameter":
                    sb.Append((string)e.Attribute("Name"));
                    AppendChildren(sb, e);
                    break;
                case "Access":
                    AppendAccess(sb, e);
                    break;
                default:
                    Append(sb, e);       // Token, Blank, NewLine, comments
                    break;
            }
        }

        static bool Flag(XElement component, string name)
        {
            return component.Elements().Any(b => b.Name.LocalName == "BooleanAttribute" &&
                                                 (string)b.Attribute("Name") == name && b.Value == "true");
        }

        // One part of an absolute address: "%DB12" (a data block), "DBX3.4" (inside it) or "%M3.4".
        static string Address(XElement a)
        {
            string area = (string)a.Attribute("Area"), type = (string)a.Attribute("Type");
            int bitOffset, block;
            bool hasBlock = int.TryParse((string)a.Attribute("BlockNumber"), out block);
            if (!int.TryParse((string)a.Attribute("BitOffset"), out bitOffset))
            {
                if (area == "DB" && hasBlock) return "%DB" + block;
                throw new NotConvertible("SCL address without offset");
            }
            string size;
            switch (type)
            {
                case "Bool": size = "X"; break;
                case "Byte": case "SInt": case "USInt": case "Char": size = "B"; break;
                case "Word": case "Int": case "UInt": size = "W"; break;
                case "DWord": case "DInt": case "UDInt": case "Real": size = "D"; break;
                default: throw new NotConvertible("SCL address of type " + type);
            }
            string offset = (bitOffset / 8) + (size == "X" ? "." + (bitOffset % 8) : "");
            if (area == "DB") return (hasBlock ? "%DB" + block + "." : "") + "DB" + size + offset;
            string letter = area == "Input" ? "I" : area == "Output" ? "Q" : area == "Memory" ? "M" : null;
            if (letter == null) throw new NotConvertible("SCL address in area " + area);
            return "%" + letter + (size == "X" ? "" : size) + offset;
        }
    }
}
