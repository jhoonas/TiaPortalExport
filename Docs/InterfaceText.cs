// Block interfaces as SCL-like declarations. Same code as InterfaceText in TiaPortalDiff
// (Compare.cs), copied so that both programs stay independent.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaPortalExport.Docs
{
    // A block interface (the variable declarations of a block, DB or PLC data type)
    // as SCL-like text with one line per variable, instead of the exported XML:
    //
    //   VAR
    //      Speed {retain, HMI read-only} : Real := 1.5;   // comment
    //      Data : Struct
    //         Value : Int;
    //      END_STRUCT;
    //      Timer : TON_TIME V1.0;
    //         PT : Time;
    //   END_VAR
    //
    // Settings are listed in {} only where they differ from the usual value
    // (non-retain, not a setpoint, accessible/visible/writable from HMI), so
    // nothing in the XML is lost. Variables of a UDT, multi-instance or
    // instruction type are listed indented under it, with their start values.
    static class InterfaceText
    {
        public static List<string> Lines(XElement itf)
        {
            var lines = new List<string>();
            foreach (XElement e in itf.Elements())
            {
                if (e.Name.LocalName == "Sections") AddSections(lines, e, 0);
                else AddUnknown(lines, e, 0);
            }
            return lines;
        }

        // <Sections> holds <Section Name="Input|Output|InOut|Static|Temp|Constant|Return|None|Base">.
        // A <Sections> with a Datatype is the base type of a system type, e.g. ALARM_BASE in Program_Alarm.
        static void AddSections(List<string> lines, XElement sections, int depth)
        {
            var typeAttrs = sections.Attributes().Where(a => !a.IsNamespaceDeclaration).ToList();
            if (typeAttrs.Count > 0)
            {
                lines.Add(Indent(depth) + "TYPE " + string.Join(" ", typeAttrs.Select(a =>
                    a.Name.LocalName == "Datatype" ? a.Value :
                    a.Name.LocalName == "Version" ? "V" + a.Value : a.Name.LocalName + "=" + a.Value)));
                depth++;
            }

            foreach (XElement section in sections.Elements())
            {
                if (section.Name.LocalName != "Section") { AddUnknown(lines, section, depth); continue; }
                if (!section.HasElements) continue; // empty sections are left out

                string name = (string)section.Attribute("Name") ?? "";
                bool header = name != "None";
                int inner = header ? depth + 1 : depth;
                if (header) lines.Add(Indent(depth) + Header(name));
                foreach (XElement e in section.Elements())
                {
                    if (e.Name.LocalName == "Member") AddMember(lines, e, inner);
                    else if (e.Name.LocalName == "Sections") AddSections(lines, e, inner);
                    else AddUnknown(lines, e, inner);
                }
                if (header) lines.Add(Indent(depth) + "END_VAR");
            }
        }

        static string Header(string section)
        {
            switch (section)
            {
                case "Input": return "VAR_INPUT";
                case "Output": return "VAR_OUTPUT";
                case "InOut": return "VAR_IN_OUT";
                case "Static": return "VAR";
                case "Temp": return "VAR_TEMP";
                case "Constant": return "VAR CONSTANT";
                default: return "VAR_" + section.ToUpperInvariant(); // Return, Base
            }
        }

        static void AddMember(List<string> lines, XElement m, int depth)
        {
            string name = SclName((string)m.Attribute("Name") ?? "?");
            string type = (string)m.Attribute("Datatype") ?? "?";
            string at = null, start = null, comment = null;
            var flags = new List<string>();

            foreach (XAttribute a in m.Attributes().Where(a => !a.IsNamespaceDeclaration))
            {
                switch (a.Name.LocalName)
                {
                    case "Name": case "Datatype": break;
                    case "Version": type += " V" + a.Value; break;
                    case "Remanence":
                        if (a.Value == "Retain") flags.Add("retain");
                        else if (a.Value == "SetInIDB") flags.Add("retain set in IDB");
                        else if (a.Value != "NonRetain") flags.Add("Remanence=" + a.Value);
                        break;
                    case "Accessibility": if (a.Value != "Public") flags.Add("Accessibility=" + a.Value); break;
                    case "Informative": if (a.Value == "true") flags.Add("informative"); else flags.Add("Informative=" + a.Value); break;
                    default: flags.Add(a.Name.LocalName + "=" + a.Value); break;
                }
            }

            // First the parts that belong on the variable's own line.
            foreach (XElement c in m.Elements())
            {
                switch (c.Name.LocalName)
                {
                    case "AttributeList": AttributeFlags(c, flags, ref at); break;
                    case "Comment": comment = CommentText(c); break;
                    case "StartValue": start = StartValue(c, flags); break;
                }
            }

            bool isStruct = m.Elements().Any(c => c.Name.LocalName == "Member");
            lines.Add(Indent(depth) + name + (at != null ? " AT " + SclName(at) : "") +
                      (flags.Count > 0 ? " {" + string.Join(", ", flags) + "}" : "") +
                      " : " + type + (start != null ? " := " + start : "") + (isStruct ? "" : ";") +
                      (comment != null ? "   // " + comment : ""));

            // Then what goes below it, in the exported order.
            foreach (XElement c in m.Elements())
            {
                switch (c.Name.LocalName)
                {
                    case "AttributeList": case "Comment": case "StartValue": break;
                    case "Member": AddMember(lines, c, depth + 1); break;           // struct member
                    case "Sections": AddSections(lines, c, depth + 1); break;       // UDT, multi-instance, instruction
                    case "Subelement": AddSubelement(lines, c, depth + 1); break;   // array element start value
                    default: AddUnknown(lines, c, depth + 1); break;
                }
            }
            if (isStruct) lines.Add(Indent(depth) + "END_STRUCT;");
        }

        // Settings in <AttributeList>. The HMI flags are shown only when they are
        // not the usual "accessible, visible and writable".
        static void AttributeFlags(XElement list, List<string> flags, ref string at)
        {
            var values = new Dictionary<string, string>();
            foreach (XElement a in list.Elements())
                values[(string)a.Attribute("Name") ?? a.Name.LocalName] = Flat(a.Value).Trim();

            Func<string, bool> isFalse = key => values.ContainsKey(key) && values[key] == "false";
            bool accessible = !isFalse("ExternalAccessible"), visible = !isFalse("ExternalVisible"), writable = !isFalse("ExternalWritable");
            if (!accessible)
            {
                flags.Add("no HMI");
                if (visible) flags.Add("HMI visible");
                if (writable) flags.Add("HMI writable");
            }
            else
            {
                if (!writable) flags.Add("HMI read-only");
                if (!visible) flags.Add("hidden in HMI");
            }

            foreach (KeyValuePair<string, string> kv in values)
            {
                switch (kv.Key)
                {
                    case "ExternalAccessible": case "ExternalVisible": case "ExternalWritable": break;
                    case "SetPoint": if (kv.Value != "false") flags.Add(kv.Value == "true" ? "setpoint" : "SetPoint=" + kv.Value); break;
                    case "At": at = kv.Value; break;
                    case "S7_HiddenAssignment": // "Hide parameter" setting for block calls in LAD/FBD
                        flags.Add(kv.Value == "Show" ? "shown in call" :
                                  kv.Value == "Hide" ? "hidden in call" :
                                  kv.Value == "HideIfNoParamAssigned" ? "hidden in call if not assigned" :
                                  kv.Key + "=" + kv.Value);
                        break;
                    default: flags.Add(kv.Key + "=" + kv.Value); break;
                }
            }
        }

        static string StartValue(XElement sv, List<string> flags)
        {
            string constant = null;
            foreach (XAttribute a in sv.Attributes().Where(a => !a.IsNamespaceDeclaration))
            {
                if (a.Name.LocalName == "ConstantName") constant = a.Value;
                else flags.Add("start value " + a.Name.LocalName + "=" + a.Value);
            }
            string value = Flat(sv.Value);
            if (constant != null) return value.Length > 0 ? constant + " (" + value + ")" : constant;
            return value.Length > 0 ? value : "(empty)";
        }

        // <Subelement Path="1,2"> holds the start value or comment of one array element.
        static void AddSubelement(List<string> lines, XElement sub, int depth)
        {
            string start = null, comment = null;
            var flags = new List<string>();
            var unknown = new List<XElement>();
            foreach (XAttribute a in sub.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName != "Path"))
                flags.Add(a.Name.LocalName + "=" + a.Value);
            foreach (XElement c in sub.Elements())
            {
                if (c.Name.LocalName == "StartValue") start = StartValue(c, flags);
                else if (c.Name.LocalName == "Comment") comment = CommentText(c);
                else unknown.Add(c);
            }
            lines.Add(Indent(depth) + "[" + ((string)sub.Attribute("Path") ?? "?") + "]" +
                      (flags.Count > 0 ? " {" + string.Join(", ", flags) + "}" : "") +
                      (start != null ? " := " + start : "") + ";" +
                      (comment != null ? "   // " + comment : ""));
            foreach (XElement c in unknown) AddUnknown(lines, c, depth + 1);
        }

        // One language: just the text. Several: "en-US: ... | de-DE: ...".
        static string CommentText(XElement comment)
        {
            var texts = comment.Elements().Where(e => e.Name.LocalName == "MultiLanguageText")
                               .Select(e => new { Lang = (string)e.Attribute("Lang") ?? "", Text = Flat(e.Value).Trim() })
                               .ToList();
            string extra = string.Join(" ", comment.Attributes().Where(a => !a.IsNamespaceDeclaration)
                                                   .Select(a => "{" + a.Name.LocalName + "=" + a.Value + "}"));
            string text = texts.Count == 1 ? texts[0].Text : string.Join(" | ", texts.Select(t => t.Lang + ": " + t.Text));
            return extra.Length > 0 ? (extra + " " + text).Trim() : text;
        }

        // Anything this format doesn't know is kept as one line of XML.
        static void AddUnknown(List<string> lines, XElement e, int depth)
        {
            string xml = Regex.Replace(e.ToString(SaveOptions.DisableFormatting), " xmlns=\"[^\"]*\"", "");
            lines.Add(Indent(depth) + Flat(xml));
        }

        // Names that aren't plain identifiers are quoted, as in SCL: "Diagnose active".
        static string SclName(string name)
        {
            return Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$") ? name : "\"" + name + "\"";
        }

        static string Indent(int depth)
        {
            return new string(' ', 3 * depth);
        }

        static string Flat(string s)
        {
            return s.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        }
    }
}
