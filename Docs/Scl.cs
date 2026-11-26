// SCL spelling of names, operands and constants as they appear in an FBD/LAD network
// (<Access> and <Instance> elements of the FlgNet XML).
//
//   LocalVariable   #Motor.Speed, #"Start/Stop", #Alarms[3].Active, #Status.%X3
//   GlobalVariable  "Tank_DB".Level, "Motor_On"
//   constants       TRUE, 16#FF, T#5S, #cMax (local constant), "gcCount" (global constant)

using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaPortalExport.Docs
{
    static class Scl
    {
        static readonly Regex Identifier = new Regex("^[A-Za-z_][A-Za-z0-9_]*$");

        // A name that isn't a plain identifier is quoted: "Start/Stop".
        public static string Name(string name)
        {
            return Identifier.IsMatch(name) ? name : "\"" + name + "\"";
        }

        public static string Quoted(string name)
        {
            return "\"" + name + "\"";
        }

        // The operand or constant of an <Access>. Throws NotConvertible for anything unknown.
        public static string Access(XElement access)
        {
            string scope = (string)access.Attribute("Scope") ?? "";
            XElement constant = Child(access, "Constant");
            switch (scope)
            {
                case "LocalVariable":
                case "GlobalVariable":
                    XElement symbol = Child(access, "Symbol");
                    if (symbol == null) throw new NotConvertible("operand without symbol");
                    return Path(symbol.Elements(), scope == "GlobalVariable");
                case "LiteralConstant":
                case "TypedConstant":
                    return ConstantValue(constant);
                case "LocalConstant":
                    return "#" + Name(ConstantName(constant));
                case "GlobalConstant":
                    return Quoted(ConstantName(constant));
                default:
                    throw new NotConvertible("operand of kind '" + scope + "'");
            }
        }

        // An instance (<Instance Scope=...> with <Component> children) of a timer, FB call, ...
        public static string Instance(XElement instance)
        {
            string scope = (string)instance.Attribute("Scope") ?? "";
            if (scope != "LocalVariable" && scope != "GlobalVariable")
                throw new NotConvertible("instance of kind '" + scope + "'");
            return Path(instance.Elements(), scope == "GlobalVariable");
        }

        // Components joined with ".", with array indexes and bit slices.
        static string Path(IEnumerable<XElement> elements, bool global)
        {
            var sb = new StringBuilder(global ? "" : "#");
            bool first = true;
            foreach (XElement c in elements)
            {
                if (c.Name.LocalName != "Component") throw new NotConvertible("operand part <" + c.Name.LocalName + ">");
                string name = (string)c.Attribute("Name") ?? "?";
                if (!first) sb.Append('.');
                sb.Append(first && global ? Quoted(name) : Name(name));
                first = false;

                foreach (XAttribute a in c.Attributes())
                {
                    switch (a.Name.LocalName)
                    {
                        case "Name": break;
                        case "AccessModifier":
                            if (a.Value != "Array" && a.Value != "None") throw new NotConvertible("access modifier " + a.Value);
                            break;
                        case "SliceAccessModifier":
                            break;
                        default: throw new NotConvertible("operand attribute " + a.Name.LocalName);
                    }
                }

                var indexes = c.Elements().Where(e => e.Name.LocalName == "Access").ToList();
                if (c.Elements().Any(e => e.Name.LocalName != "Access"))
                    throw new NotConvertible("operand part <" + c.Elements().First(e => e.Name.LocalName != "Access").Name.LocalName + ">");
                if (indexes.Count > 0)
                    sb.Append('[').Append(string.Join(",", indexes.Select(Access))).Append(']');

                string slice = (string)c.Attribute("SliceAccessModifier");
                if (slice != null) sb.Append(".%").Append(slice.ToUpperInvariant());   // x3 -> .%X3
            }
            if (first) throw new NotConvertible("empty operand");
            return sb.ToString();
        }

        static string ConstantValue(XElement constant)
        {
            if (constant == null) throw new NotConvertible("constant without value");
            string value = (string)Child(constant, "ConstantValue");
            if (value == null) throw new NotConvertible("constant without value");
            string type = (string)Child(constant, "ConstantType");
            if (type == "Bool") value = value.ToUpperInvariant();
            return value;
        }

        static string ConstantName(XElement constant)
        {
            string name = constant == null ? null : (string)constant.Attribute("Name");
            if (name == null) throw new NotConvertible("constant without name");
            return name;
        }

        public static XElement Child(XElement e, string localName)
        {
            return e == null ? null : e.Elements().FirstOrDefault(c => c.Name.LocalName == localName);
        }

        public static IEnumerable<XElement> Children(XElement e, string localName)
        {
            return e.Elements().Where(c => c.Name.LocalName == localName);
        }

        // One language: the first non-empty text of a <Comment> with <MultiLanguageText> items.
        public static string CommentText(XElement comment)
        {
            if (comment == null) return null;
            foreach (XElement t in comment.Elements().Where(e => e.Name.LocalName == "MultiLanguageText"))
            {
                string s = t.Value.Trim();
                if (s.Length > 0) return s;
            }
            return null;
        }
    }

    class NotConvertible : System.Exception
    {
        public NotConvertible(string message) : base(message) { }
    }
}
