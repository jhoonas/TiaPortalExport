// Writes the document as one HTML file: a table of contents on the left (with a filter
// box), the overview and every block, PLC data type and tag table. No external files;
// prints from the browser (Ctrl+P, "Save as PDF").

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaPortalExport.Docs
{
    class HtmlOut : IDocOut
    {
        class TocEntry
        {
            public int Level;           // 0 section, 1 overview heading, 2 sub heading, 3 item
            public string Text, Anchor, Folder;
        }

        readonly DocProject project;
        readonly StringBuilder body = new StringBuilder();
        readonly List<TocEntry> toc = new List<TocEntry>();
        DocItem item;                   // current page, null = overview

        public HtmlOut(DocProject project) { this.project = project; }

        public void BeginPage(DocItem i)
        {
            item = i;
            body.Append(i == null ? "<section class=\"overview\">\n" : "<article class=\"item\">\n");
        }

        public void EndPage()
        {
            body.Append(item == null ? "</section>\n" : "</article>\n");
        }

        public void Section(string title, string anchor)
        {
            body.Append("<h2 class=\"section\" id=\"").Append(Attr(anchor)).Append("\">").Append(E(title)).Append("</h2>\n");
            toc.Add(new TocEntry { Level = 0, Text = title, Anchor = anchor });
        }

        public void Heading(int level, string text, string anchor = null)
        {
            int h;
            if (item == null)
            {
                if (level == 1) return;     // the project name is the page title
                h = level;
                if (anchor != null && level <= 3) toc.Add(new TocEntry { Level = level - 1, Text = text, Anchor = anchor });
            }
            else
            {
                h = Math.Min(level + 2, 6);
                if (level == 1 && anchor != null)
                    toc.Add(new TocEntry { Level = 3, Text = item.Heading, Anchor = anchor, Folder = item.Entry.Folder });
            }
            body.Append("<h").Append(h);
            if (anchor != null) body.Append(" id=\"").Append(Attr(anchor)).Append('"');
            body.Append('>').Append(E(text)).Append("</h").Append(h).Append(">\n");
        }

        public void Paragraph(IList<Inline> parts)
        {
            body.Append("<p>").Append(Inlines(parts)).Append("</p>\n");
        }

        public void Text(string text)
        {
            body.Append("<p class=\"comment\">").Append(E(text.Replace("\r\n", "\n").Trim('\n').TrimEnd())).Append("</p>\n");
        }

        public void Facts(IList<KeyValuePair<string, IList<Inline>>> facts)
        {
            body.Append("<dl class=\"facts\">\n");
            foreach (var f in facts)
                body.Append("<dt>").Append(E(f.Key)).Append("</dt><dd>").Append(Inlines(f.Value)).Append("</dd>\n");
            body.Append("</dl>\n");
        }

        public void Code(IList<string> lines, string collapsedTitle = null, string language = "scl")
        {
            if (collapsedTitle != null) body.Append("<details><summary>").Append(E(collapsedTitle)).Append("</summary>\n");
            body.Append("<pre><code>");
            foreach (string l in lines) body.Append(Highlight(l)).Append('\n');
            body.Append("</code></pre>\n");
            if (collapsedTitle != null) body.Append("</details>\n");
        }

        public void Note(IList<Inline> parts, bool warning)
        {
            body.Append("<div class=\"note").Append(warning ? " warn" : "").Append("\">").Append(Inlines(parts)).Append("</div>\n");
        }

        // Inside <details>: a closed one is not laid out by the browser, so many diagrams cost little.
        public void Diagram(ISvgPicture d, string title, string name, bool open)
        {
            body.Append("<details class=\"fbd\"").Append(open ? " open" : "").Append("><summary>").Append(E(title)).Append("</summary>")
                .Append("<div class=\"fbd\" title=\"Click: real size / fit to page\">").Append(d.Svg(false)).Append("</div></details>\n");
        }

        public void Table(IList<string> header, IList<IList<Inline>> rows)
        {
            body.Append("<table>\n<thead><tr>");
            foreach (string h in header) body.Append("<th>").Append(E(h)).Append("</th>");
            body.Append("</tr></thead>\n<tbody>\n");
            foreach (IList<Inline> row in rows)
            {
                body.Append("<tr>");
                foreach (Inline c in row) body.Append("<td>").Append(Inlines(new[] { c })).Append("</td>");
                body.Append("</tr>\n");
            }
            body.Append("</tbody>\n</table>\n");
        }

        public void Tree(IList<KeyValuePair<int, IList<Inline>>> items)
        {
            int depth = -1;
            foreach (var i in items)
            {
                if (i.Key > depth) { for (int d = depth; d < i.Key; d++) body.Append("<ul class=\"tree\">\n"); }
                else { body.Append("</li>\n"); for (int d = i.Key; d < depth; d++) body.Append("</ul>\n</li>\n"); }
                depth = i.Key;
                body.Append("<li>").Append(Inlines(i.Value));
            }
            if (depth >= 0) { body.Append("</li>\n"); for (int d = 0; d < depth; d++) body.Append("</ul>\n</li>\n"); body.Append("</ul>\n"); }
        }

        // ------------------------------------------------------------------ file

        public void Save(string path)
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n");
            sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
            sb.Append("<title>").Append(E(project.Name)).Append(" - PLC documentation</title>\n");
            sb.Append("<style>\n").Append(Css).Append("</style>\n</head>\n<body>\n");

            sb.Append("<nav id=\"toc\">\n<div class=\"toc-head\"><a href=\"#top\">").Append(E(project.Name)).Append("</a></div>\n");
            sb.Append("<input id=\"filter\" type=\"search\" placeholder=\"Filter blocks...\" autocomplete=\"off\">\n");
            AppendToc(sb);
            sb.Append("</nav>\n<main>\n<header id=\"top\"><h1>").Append(E(project.Name)).Append("</h1>\n<p class=\"sub\">PLC documentation");
            if (project.ExportedAt != null) sb.Append(" &middot; exported ").Append(E(project.ExportedAt));
            if (project.TiaVersion != null) sb.Append(" &middot; TIA Portal ").Append(E(project.TiaVersion));
            sb.Append("</p></header>\n");
            sb.Append(body);
            sb.Append("</main>\n<script>\n").Append(Script).Append("</script>\n</body>\n</html>\n");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        void AppendToc(StringBuilder sb)
        {
            sb.Append("<ul class=\"toc\">\n");
            string folder = null;
            bool inFolder = false;
            foreach (TocEntry t in toc)
            {
                if (t.Level < 3 && inFolder) { sb.Append("</ul></li>\n"); inFolder = false; }
                if (t.Level < 3) folder = null;
                if (t.Level == 3 && t.Folder != folder)
                {
                    if (inFolder) sb.Append("</ul></li>\n");
                    folder = t.Folder;
                    inFolder = folder.Length > 0;
                    if (inFolder) sb.Append("<li class=\"folder\"><span>").Append(E(folder.Replace("/", " / "))).Append("</span><ul>\n");
                }
                sb.Append("<li class=\"l").Append(t.Level).Append("\"><a href=\"#").Append(Attr(t.Anchor)).Append("\">")
                  .Append(E(t.Text)).Append("</a></li>\n");
            }
            if (inFolder) sb.Append("</ul></li>\n");
            sb.Append("</ul>\n");
        }

        // ------------------------------------------------------------------ text

        string Inlines(IEnumerable<Inline> parts)
        {
            var s = new StringBuilder();
            foreach (Inline p in parts)
            {
                if (p.Parts != null) s.Append(Inlines(p.Parts));
                else if (p.IsCode) s.Append("<code>").Append(E(p.Text)).Append("</code>");
                else if (p.Target != null || p.Anchor != null)
                {
                    string href = p.Anchor ?? (p.Network != null ? p.Target.Anchor + "-n" + p.Network.Number : p.Target.Anchor);
                    s.Append("<a href=\"#").Append(Attr(href)).Append("\">").Append(E(p.Text)).Append("</a>");
                }
                else s.Append(E(p.Text ?? ""));
            }
            return s.ToString();
        }

        static string E(string s)
        {
            return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        static string Attr(string s) { return E(s); }

        static readonly Regex Tokens = new Regex(
            @"(?<c>//.*$|\(\*.*?\*\))|(?<s>'(?:[^'$]|\$.)*')|(?<l>#""[^""]*""|#[A-Za-z_][A-Za-z0-9_]*)|(?<g>""[^""]*"")|" +
            @"(?<k>\b(?:IF|THEN|ELSIF|ELSE|END_IF|CASE|OF|END_CASE|FOR|TO|BY|DO|END_FOR|WHILE|END_WHILE|REPEAT|UNTIL|END_REPEAT|" +
            @"RETURN|EXIT|CONTINUE|GOTO|AND|OR|XOR|NOT|MOD|TRUE|FALSE|REGION|END_REGION|VAR_INPUT|VAR_OUTPUT|VAR_IN_OUT|VAR_TEMP|" +
            @"VAR_RETURN|VAR|END_VAR|CONSTANT|STRUCT|END_STRUCT|TYPE|END_TYPE)\b)", RegexOptions.Compiled);

        static string Highlight(string line)
        {
            var sb = new StringBuilder();
            int pos = 0;
            foreach (Match m in Tokens.Matches(line))
            {
                sb.Append(E(line.Substring(pos, m.Index - pos)));
                string cls = m.Groups["c"].Success ? "c" : m.Groups["s"].Success ? "s" : m.Groups["l"].Success ? "l" : m.Groups["g"].Success ? "g" : "k";
                sb.Append("<span class=\"").Append(cls).Append("\">").Append(E(m.Value)).Append("</span>");
                pos = m.Index + m.Length;
            }
            sb.Append(E(line.Substring(pos)));
            return sb.ToString();
        }

        const string Css = @"
:root { --text:#1f2328; --muted:#59636e; --line:#d1d9e0; --bg:#ffffff; --side:#f6f8fa; --code:#f6f8fa;
        --link:#0b57d0; --k:#0b4f9e; --c:#4d7a4d; --s:#9a4a00; --g:#7a3e9d; --l:#0f6e6e; --warn:#fff4e5; --warnline:#d97706; --note:#eef4ff; --noteline:#3b82f6; }
* { box-sizing: border-box; }
html { scroll-padding-top: 12px; }
body { margin:0; font: 15px/1.5 -apple-system, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif; color:var(--text); background:var(--bg); }
a { color:var(--link); text-decoration:none; } a:hover { text-decoration:underline; }
#toc { position:fixed; top:0; left:0; bottom:0; width:320px; overflow-y:auto; background:var(--side); border-right:1px solid var(--line); padding:14px 12px 40px; font-size:13px; }
#toc .toc-head { font-weight:600; font-size:15px; margin-bottom:8px; }
#toc .toc-head a { color:var(--text); }
#filter { width:100%; padding:6px 8px; border:1px solid var(--line); border-radius:6px; font:inherit; margin-bottom:10px; background:#fff; }
.toc, .toc ul { list-style:none; margin:0; padding:0; }
.toc ul { padding-left:12px; border-left:1px solid var(--line); margin-left:4px; }
.toc li { margin:1px 0; }
.toc li a { display:block; padding:1px 4px; border-radius:4px; color:var(--text); white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
.toc li a:hover { background:#e7ecf0; text-decoration:none; }
.toc .l0 { margin-top:12px; font-weight:600; }
.toc .l1 { margin-top:6px; font-weight:600; }
.toc .l2 { padding-left:12px; }
.toc .folder > span { display:block; color:var(--muted); padding:4px 4px 1px; font-size:12px; }
main { margin-left:320px; padding:24px 40px 80px; max-width:1240px; }
header h1 { margin:0 0 2px; font-size:28px; }
header .sub { margin:0 0 24px; color:var(--muted); }
h2 { font-size:22px; margin:36px 0 10px; padding-bottom:4px; border-bottom:1px solid var(--line); }
h2.section { font-size:24px; margin-top:56px; border-bottom:2px solid var(--text); }
h3 { font-size:19px; margin:34px 0 6px; }
.item h3 { padding-top:10px; border-top:1px solid var(--line); }
h4 { font-size:15px; margin:22px 0 6px; }
h5 { font-size:14px; margin:16px 0 4px; }
p { margin:6px 0 10px; }
p.comment { color:#33373d; background:#fafbfc; border-left:3px solid var(--line); padding:4px 10px; white-space:pre-wrap; }
dl.facts { display:grid; grid-template-columns:max-content 1fr; gap:2px 14px; margin:6px 0 12px; font-size:14px; }
dl.facts dt { color:var(--muted); }
dl.facts dd { margin:0; }
pre { background:var(--code); border:1px solid var(--line); border-radius:6px; padding:10px 12px; overflow-x:auto; margin:6px 0 14px; }
code { font: 13px/1.45 Consolas, 'Cascadia Mono', 'Courier New', monospace; }
p code, dd code, td code { background:var(--code); padding:1px 4px; border-radius:4px; font-size:12.5px; }
.k { color:var(--k); font-weight:600; } .c { color:var(--c); font-style:italic; } .s { color:var(--s); } .g { color:var(--g); } .l { color:var(--l); }
details > summary { cursor:pointer; color:var(--link); margin:4px 0; }
details.fbd { margin:-6px 0 14px; }
details.fbd > summary { font-size:13.5px; }
div.fbd { overflow-x:auto; border:1px solid var(--line); border-radius:6px; background:#fff; padding:4px; margin-top:4px; cursor:zoom-out; }
div.fbd.fit { cursor:zoom-in; }
div.fbd.fit svg { max-width:100%; height:auto; }
svg.fbd { display:block; }
svg.fbd text { font:12px Consolas, 'Cascadia Mono', 'DejaVu Sans Mono', monospace; fill:var(--text); }
svg.fbd .w { stroke:#57606a; fill:none; stroke-width:1.2; }
svg.fbd .b { fill:#f6f8fa; stroke:var(--text); stroke-width:1.2; }
svg.fbd .n { fill:#fff; stroke:var(--text); stroke-width:1.2; }
svg.fbd .j { fill:#57606a; }
svg.fbd .h { font-weight:700; }
svg.fbd .ty, svg.fbd .p { font-size:10.5px; fill:var(--muted); }
svg.fbd .ol { fill:var(--l); } svg.fbd .og { fill:var(--g); } svg.fbd .oc { fill:var(--s); }
svg.fbd .x { fill:var(--link); font-weight:700; }
svg.graph { display:block; }
svg.graph text { font:12px Consolas, 'Cascadia Mono', 'DejaVu Sans Mono', monospace; fill:var(--text); }
svg.graph .gs, svg.graph .gl { font-size:10.5px; fill:var(--muted); }
svg.graph .gt { font-weight:700; }
svg.graph .ge { stroke:#8c959f; fill:none; stroke-width:1.2; }
svg.graph .ge.d { stroke:#8250df; stroke-dasharray:5 3; }
svg.graph .ga { fill:#8c959f; } svg.graph .ga.d { fill:#8250df; }
svg.graph .n { stroke-width:1.2; }
svg.graph .ob { fill:#ddf4ff; stroke:#0969da; } svg.graph .fb { fill:#dafbe1; stroke:#1a7f37; } svg.graph .fc { fill:#fff8c5; stroke:#9a6700; }
svg.graph .db { fill:#fbefff; stroke:#8250df; } svg.graph .idb { fill:#fbefff; stroke:#a475f9; } svg.graph .tag { fill:#f6f8fa; stroke:#57606a; }
svg.graph .more { fill:#fff; stroke:#8c959f; stroke-dasharray:3 2; }
svg.graph .shared { fill-opacity:.45; } svg.graph .self { stroke-width:2.6; } svg.graph .off { opacity:.55; stroke-dasharray:4 2; }
svg.graph a:hover rect { stroke-width:2.4; }
.note { background:var(--note); border-left:4px solid var(--noteline); padding:6px 10px; margin:8px 0 12px; font-size:14px; }
.note.warn { background:var(--warn); border-left-color:var(--warnline); }
table { border-collapse:collapse; margin:6px 0 16px; font-size:13.5px; }
th, td { border:1px solid var(--line); padding:3px 8px; text-align:left; vertical-align:top; }
th { background:var(--side); }
ul.tree { list-style:none; margin:0; padding-left:18px; font-size:14px; }
section.overview > ul.tree { padding-left:0; }
ul.tree li { margin:1px 0; }
@media (max-width: 900px) {
  #toc { position:static; width:auto; max-height:40vh; border-right:none; border-bottom:1px solid var(--line); }
  main { margin-left:0; padding:16px; }
}
@media print {
  #toc { position:static; width:auto; overflow:visible; border:none; background:none; padding:0; }
  #filter { display:none; }
  .toc li a { white-space:normal; }
  main { margin:0; padding:0; max-width:none; }
  h2.section { break-before:page; }
  h2, h3, h4 { break-after:avoid; }
  pre { white-space:pre-wrap; word-break:break-word; overflow:visible; }
  code { font-size:10.5px; }
  a { color:inherit; }
}
";

        const string Script = @"
// A click on a diagram switches between its real size and the width of the page.
document.addEventListener('click', function (e) {
  var d = e.target.closest ? e.target.closest('div.fbd') : null;
  if (d) d.classList.toggle('fit');
});
(function () {
  var box = document.getElementById('filter');
  if (!box) return;
  box.addEventListener('input', function () {
    var q = box.value.toLowerCase();
    var items = document.querySelectorAll('#toc li');
    for (var i = 0; i < items.length; i++) {
      var li = items[i];
      if (li.classList.contains('folder')) continue;
      li.style.display = !q || li.textContent.toLowerCase().indexOf(q) >= 0 ? '' : 'none';
    }
    var folders = document.querySelectorAll('#toc li.folder');
    for (var j = 0; j < folders.length; j++) {
      var f = folders[j], shown = false, kids = f.querySelectorAll('li');
      for (var k = 0; k < kids.length; k++) if (kids[k].style.display !== 'none') { shown = true; break; }
      f.style.display = shown || f.textContent.toLowerCase().indexOf(q) >= 0 ? '' : 'none';
    }
  });
})();
";
    }
}
