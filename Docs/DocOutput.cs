// The building blocks of a document page. DocContent decides what is shown and calls
// these; MarkdownOut writes them as Markdown files, HtmlOut as one HTML document.

using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace TiaPortalExport.Docs
{
    // Inline text: plain, code, or a link to an item (optionally one of its networks) or
    // to a heading of the overview.
    class Inline
    {
        public string Text;
        public DocItem Target;
        public DocNetwork Network;
        public string Anchor;
        public bool IsCode;
        public List<Inline> Parts;          // several pieces in one table cell

        public static Inline T(string text) { return new Inline { Text = text }; }
        public static Inline Group(IEnumerable<Inline> parts) { return new Inline { Parts = parts.ToList() }; }
        public static Inline Code(string text) { return new Inline { Text = text, IsCode = true }; }
        public static Inline Link(string text, DocItem target, DocNetwork network = null)
        {
            return new Inline { Text = text, Target = target, Network = network };
        }
        public static Inline ToOverview(string text, string anchor) { return new Inline { Text = text, Anchor = anchor }; }

        public static List<Inline> Line(params Inline[] parts) { return parts.ToList(); }
    }

    interface IDocOut
    {
        void BeginPage(DocItem item);                 // null: the overview
        void EndPage();
        void Section(string title, string anchor);    // a part of the single document (HTML only)
        void Heading(int level, string text, string anchor = null);
        void Paragraph(IList<Inline> parts);
        void Text(string text);                       // a TIA comment: line breaks kept
        void Facts(IList<KeyValuePair<string, IList<Inline>>> facts);
        void Code(IList<string> lines, string collapsedTitle = null, string language = "scl");
        void Diagram(ISvgPicture d, string title, string name, bool open);   // name: unique on the page, e.g. "NW3"
        void Note(IList<Inline> parts, bool warning);
        void Table(IList<string> header, IList<IList<Inline>> rows);
        void Tree(IList<KeyValuePair<int, IList<Inline>>> items);
    }

    static class DocText
    {
        // GitHub-style heading id: "Network 3: Open valve" -> "network-3-open-valve".
        public static string Slug(string heading)
        {
            var sb = new StringBuilder();
            foreach (char c in heading.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c) || c == '_' || c == '-') sb.Append(c);
                else if (c == ' ') sb.Append('-');
            }
            return sb.ToString();
        }

        public static string NetworkHeading(DocNetwork n, string blockLanguage)
        {
            string s = "Network " + n.Number;
            if (!string.IsNullOrEmpty(n.Title)) s += ": " + OneLine(n.Title);
            if (!string.IsNullOrEmpty(n.Language) && n.Language != blockLanguage) s += " (" + n.Language + ")";
            return s;
        }

        public static string OneLine(string s)
        {
            return s == null ? null : s.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
        }
    }
}
