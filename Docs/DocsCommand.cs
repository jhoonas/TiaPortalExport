// Makes the readable documents from an export folder:
//   <export folder>\Markdown\README.md (+ one .md per block, PLC data type and tag table)
//   <export folder>\Documentation.html
// Needs no TIA Portal: it only reads the exported files.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TiaPortalExport.Docs
{
    static class DocsCommand
    {
        public const string MarkdownFolder = "Markdown";
        public const string HtmlFile = "Documentation.html";

        public static void Run(string exportDir, bool markdown, bool html, bool check)
        {
            Console.WriteLine("Making documents from " + exportDir + " ...");
            DocProject project = DocReader.Read(exportDir);

            if (markdown)
            {
                string dir = Path.Combine(exportDir, MarkdownFolder);
                ClearOldMarkdown(dir);
                var md = new MarkdownOut(dir);
                DocContent.Write(project, md);
                Console.WriteLine("Markdown: " + md.Files + " files" + (md.Diagrams > 0 ? " and " + md.Diagrams + " diagrams" : "") + " in " + dir);
            }
            if (html)
            {
                var h = new HtmlOut(project);
                DocContent.Write(project, h);
                string path = Path.Combine(exportDir, HtmlFile);
                h.Save(path);
                Console.WriteLine("HTML: " + path);
            }
            PrintSummary(project, check);
        }

        // The Markdown folder is made by this program (.md pages, .svg diagrams); it is replaced
        // only if it holds nothing else.
        static void ClearOldMarkdown(string dir)
        {
            if (!Directory.Exists(dir)) return;
            string other = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                                    .FirstOrDefault(f => !f.EndsWith(".md", StringComparison.OrdinalIgnoreCase) &&
                                                         !f.EndsWith(".svg", StringComparison.OrdinalIgnoreCase));
            if (other != null)
                throw new IOException("The folder " + dir + " contains other files than Markdown (" + other + "). Move them first.");
            Directory.Delete(dir, true);
        }

        static void PrintSummary(DocProject project, bool check)
        {
            var networks = project.Plcs.SelectMany(p => p.Blocks).Where(b => b.Networks != null)
                                  .SelectMany(b => b.Networks.Select(n => new { Block = b, Net = n })).ToList();
            int graphic = networks.Count(x => x.Net.Language != "SCL" && !x.Net.Empty);
            int scl = networks.Count(x => x.Net.Language == "SCL" && !x.Net.Empty && x.Block.Code == null);
            var open = networks.Where(x => x.Net.Problem != null).ToList();
            Console.WriteLine("Networks: " + graphic + " FBD/LAD shown as text" + (open.Count > 0 ? " (" + open.Count + " not converted)" : "") +
                              ", " + scl + " SCL networks in FBD/LAD blocks.");
            foreach (var x in open)
                Console.WriteLine("  not converted: " + x.Block.Heading + " network " + x.Net.Number + ": " + x.Net.Problem);
            int unreadable = project.Plcs.SelectMany(p => p.All()).Count(i => i.Problem != null);
            if (unreadable > 0) Console.WriteLine("WARNING: " + unreadable + " exported files could not be read; see the documents.");

            int fbd = networks.Count(x => (x.Net.Language == "FBD" || x.Net.Language == "F_FBD") && !x.Net.Empty);
            int drawn = networks.Count(x => x.Net.Diagram != null && x.Net.Diagram.Missing.Count == 0);
            var badDiagrams = networks.Where(x => x.Net.DiagramProblem != null || (x.Net.Diagram != null && x.Net.Diagram.Missing.Count > 0)).ToList();
            Console.WriteLine("Diagrams: " + drawn + " of " + fbd + " FBD networks" + (badDiagrams.Count > 0 ? ", " + badDiagrams.Count + " incomplete" : "") + ".");
            foreach (var x in badDiagrams)
                Console.WriteLine("  diagram: " + x.Block.Heading + " network " + x.Net.Number + ": " +
                                  (x.Net.DiagramProblem ?? string.Join("; ", x.Net.Diagram.Missing)));

            if (!check) return;
            Console.WriteLine("Diagram sizes: largest " + string.Join(", ", networks.Where(x => x.Net.Diagram != null)
                .OrderByDescending(x => x.Net.Diagram.Width * x.Net.Diagram.Height).Take(3)
                .Select(x => x.Block.Heading + " NW" + x.Net.Number + " " + FbdDrawing.N(x.Net.Diagram.Width) + "x" + FbdDrawing.N(x.Net.Diagram.Height))));

            // Development checks: notes per network, and the SCL renderer against TIA's own sources.
            Console.WriteLine("Order notes: " + networks.Count(x => x.Net.OrderNote));
            foreach (var x in networks.Where(x => x.Net.OrderNote))
                Console.WriteLine("  order note: " + x.Block.Heading + " network " + x.Net.Number + ": " + x.Net.OrderDetail);
            int same = 0, diff = 0;
            foreach (DocItem b in project.Plcs.SelectMany(p => p.Blocks).Where(b => b.Code != null && b.Networks != null))
            {
                List<string> mine = b.Networks.SelectMany(n => n.Code ?? new List<string>()).Select(Norm).Where(l => l.Length > 0).ToList();
                List<string> tia = b.Code.Select(Norm).Where(l => l.Length > 0).ToList();
                int i = 0;
                while (i < mine.Count && i < tia.Count && mine[i] == tia[i]) i++;
                if (i == mine.Count && i == tia.Count) { same++; continue; }
                diff++;
                Console.WriteLine("  SCL differs: " + b.Heading + " line " + (i + 1) + "\n    xml: " +
                                  (i < mine.Count ? mine[i] : "(end)") + "\n    scl: " + (i < tia.Count ? tia[i] : "(end)"));
            }
            Console.WriteLine("SCL check: " + same + " blocks same as TIA's source, " + diff + " differ.");
        }

        static string Norm(string line)
        {
            return string.Join(" ", line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
