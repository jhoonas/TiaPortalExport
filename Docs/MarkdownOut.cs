// Writes the document as Markdown files: README.md (the overview) and one .md per block,
// PLC data type and tag table, in the same folders as the XML export.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaPortalExport.Docs
{
    class MarkdownOut : IDocOut
    {
        public const string OverviewFile = "README.md";

        readonly string root;
        StringBuilder sb;
        string page;            // path of the current page, relative to root, "/"-separated
        public int Files;

        public MarkdownOut(string root) { this.root = root; }

        public void BeginPage(DocItem item)
        {
            sb = new StringBuilder();
            page = item == null ? OverviewFile : item.DocPath;
        }

        public void EndPage()
        {
            string full = Path.Combine(root, page.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, sb.ToString().TrimEnd() + "\n", new UTF8Encoding(false));
            Files++;
        }

        public void Section(string title, string anchor) { }

        public void Heading(int level, string text, string anchor = null)
        {
            sb.Append('#', Math.Min(level, 6)).Append(' ').AppendLine(Escape(text)).AppendLine();
        }

        public void Paragraph(IList<Inline> parts)
        {
            sb.AppendLine(Inlines(parts)).AppendLine();
        }

        // A one-line TIA comment is a paragraph; a longer one keeps its layout in a text block.
        public void Text(string text)
        {
            var lines = text.Replace("\r\n", "\n").Trim('\n').Split('\n').Select(l => l.TrimEnd()).ToList();
            if (lines.Count == 1)
            {
                sb.AppendLine(Escape(lines[0].Trim())).AppendLine();
                return;
            }
            sb.AppendLine("```text");
            foreach (string l in lines) sb.AppendLine(l.Replace("```", "'''"));
            sb.AppendLine("```").AppendLine();
        }

        public void Facts(IList<KeyValuePair<string, IList<Inline>>> facts)
        {
            foreach (var f in facts) sb.Append("- **").Append(f.Key).Append(":** ").AppendLine(Inlines(f.Value));
            sb.AppendLine();
        }

        public void Code(IList<string> lines, string collapsedTitle = null, string language = "scl")
        {
            sb.AppendLine("```" + language);
            foreach (string l in lines) sb.AppendLine(l);
            sb.AppendLine("```").AppendLine();
        }

        // The picture is a .svg file in one flat folder per PLC, Markdown\diagrams\<PLC>\<block>_NW3.svg
        // (block names are unique in a PLC; next to the page the path could get too long for Windows).
        public void Diagram(ISvgPicture d, string title, string name, bool open)
        {
            string stem = Path.GetFileNameWithoutExtension(page.Substring(page.LastIndexOf('/') + 1));
            string file = "diagrams/" + (page.Contains("/") ? page.Split('/')[0] + "/" : "") + stem + "_" + name + ".svg";
            string full = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, d.Svg(true), new UTF8Encoding(false));
            Diagrams++;
            sb.Append("![").Append(LinkText(title)).Append("](<").Append(Relative(page, file)).AppendLine(">)").AppendLine();
        }

        public int Diagrams;

        public void Note(IList<Inline> parts, bool warning)
        {
            sb.Append("> ").Append(warning ? "**" : "").Append(Inlines(parts)).AppendLine(warning ? "**" : "").AppendLine();
        }

        public void Table(IList<string> header, IList<IList<Inline>> rows)
        {
            sb.Append("| ").Append(string.Join(" | ", header.Select(Cell))).AppendLine(" |");
            sb.Append('|').Append(string.Join("|", header.Select(h => "---"))).AppendLine("|");
            foreach (IList<Inline> row in rows)
                sb.Append("| ").Append(string.Join(" | ", row.Select(c => Inlines(new[] { c }, true)))).AppendLine(" |");
            sb.AppendLine();
        }

        public void Tree(IList<KeyValuePair<int, IList<Inline>>> items)
        {
            foreach (var i in items) sb.Append(' ', 2 * i.Key).Append("- ").AppendLine(Inlines(i.Value));
            sb.AppendLine();
        }

        // ------------------------------------------------------------------ text

        string Inlines(IEnumerable<Inline> parts, bool inTable = false)
        {
            var s = new StringBuilder();
            foreach (Inline p in parts)
            {
                if (p.Parts != null) { s.Append(Inlines(p.Parts, inTable)); continue; }
                string text = p.Text ?? "";
                if (inTable) text = text.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");
                if (p.IsCode) s.Append('`').Append(text).Append('`');
                else if (p.Target != null || p.Anchor != null) s.Append('[').Append(LinkText(text)).Append("](<").Append(Href(p)).Append(">)");
                else s.Append(Escape(text));
            }
            return s.ToString();
        }

        string Href(Inline p)
        {
            if (p.Anchor != null) return Relative(page, OverviewFile) + "#" + p.Anchor;
            string href = Relative(page, p.Target.DocPath);
            if (p.Network != null) href += "#" + DocText.Slug(DocText.NetworkHeading(p.Network, p.Target.Entry.Language));
            return href;
        }

        // Path from the folder of one page to another page; both relative to root.
        static string Relative(string from, string to)
        {
            if (from == to) return Path.GetFileName(to);
            string[] f = from.Split('/'), t = to.Split('/');
            int common = 0;
            while (common < f.Length - 1 && common < t.Length - 1 && f[common] == t[common]) common++;
            var parts = new List<string>();
            for (int i = common; i < f.Length - 1; i++) parts.Add("..");
            parts.AddRange(t.Skip(common));
            return string.Join("/", parts);
        }

        static string LinkText(string s)
        {
            return s.Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]");
        }

        // Keep the text readable as plain text; only stop things that would be taken as HTML.
        static string Escape(string s)
        {
            s = Regex.Replace(s, "<(?=[A-Za-z/!?])", "\\<");
            if (s.StartsWith("#", StringComparison.Ordinal)) s = "\\" + s;
            return s;
        }

        static string Cell(string s)
        {
            return Escape(s.Replace("|", "\\|"));
        }
    }
}
