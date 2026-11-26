// TiaPortalExport: export TIA Portal V18 projects to files with TIA Portal Openness.
// This is the command-line program; TiaPortalExportGui.exe (folder Gui) is a window
// around it.
//
//   TiaPortalExport.exe [--markdown] [--html] <project> <output folder> [<project> <output folder> ...]
//   TiaPortalExport.exe docs [--markdown] [--html] <export folder>
//
// A project is an .ap18 file or a .zap18 archive. Archives are retrieved into
// %TEMP%\TiaPortalExport first. Several projects are exported with one TIA Portal
// instance, which saves a minute of start-up time per project. Projects are always
// closed without saving.
//
// --markdown and --html also write readable documents into each export folder
// (Markdown\ and Documentation.html). "docs" makes them from an existing export folder,
// without TIA Portal; without a flag it writes both.
//
// Exit codes: 0 everything exported, 3 some objects failed (see the FAIL lines),
// 1 wrong arguments, 2 error (a project could not be opened or exported, or the
// documents could not be written).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace TiaPortalExport
{
    static class Program
    {
        // Folder that holds Siemens.Engineering.dll for V18.
        const string ApiDir = @"C:\Program Files\Siemens\Automation\Portal V18\PublicAPI\V18";

        [STAThread]
        static int Main(string[] args)
        {
            // Load Siemens assemblies from the TIA install folder, not from bin.
            AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
            {
                string path = Path.Combine(ApiDir, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };

            bool docsMode = args.Length > 0 && args[0].Equals("docs", StringComparison.OrdinalIgnoreCase);
            var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var positional = new List<string>();
            foreach (string a in args.Skip(docsMode ? 1 : 0))
            {
                if (a.StartsWith("--", StringComparison.Ordinal)) flags.Add(a);
                else positional.Add(a);
            }
            var known = new[] { "--markdown", "--html", "--check" };
            string unknown = flags.FirstOrDefault(f => !known.Contains(f, StringComparer.OrdinalIgnoreCase));
            if (unknown != null)
            {
                Console.WriteLine("Unknown option: " + unknown);
                PrintUsage();
                return 1;
            }
            bool markdown = flags.Contains("--markdown"), html = flags.Contains("--html"), check = flags.Contains("--check");

            if (docsMode) return MakeDocs(positional, markdown || !html, html || !markdown, check);

            if (positional.Count == 0 || positional.Count % 2 != 0)
            {
                PrintUsage();
                return 1;
            }

            try
            {
                var projects = new List<string>();
                var outDirs = new List<string>();
                for (int i = 0; i < positional.Count; i += 2)
                {
                    string project = Path.GetFullPath(positional[i]);
                    string outDir = Path.GetFullPath(positional[i + 1]);
                    CheckProject(project);
                    if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
                    {
                        Console.WriteLine("The output folder must be empty or not exist yet: " + outDir);
                        return 1;
                    }
                    if (outDirs.Contains(outDir, StringComparer.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("Each project needs its own output folder: " + outDir);
                        return 1;
                    }
                    projects.Add(project);
                    outDirs.Add(outDir);
                }

                int failures = Exporter.ExportProjects(projects.ToArray(), outDirs.ToArray());
                if (markdown || html)
                {
                    try
                    {
                        foreach (string outDir in outDirs) Docs.DocsCommand.Run(outDir, markdown, html, check);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("ERROR: The export worked, but the documents could not be written: " + ex.Message);
                        return 2;
                    }
                }
                Console.WriteLine(failures == 0
                    ? "Done, no failures."
                    : "Done, with " + failures + " failure(s). See the FAIL lines above.");
                return failures == 0 ? 0 : 3;
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR: " + ex.Message);
                return 2;
            }
        }

        static int MakeDocs(List<string> positional, bool markdown, bool html, bool check)
        {
            if (positional.Count != 1)
            {
                PrintUsage();
                return 1;
            }
            string dir = Path.GetFullPath(positional[0]);
            if (!Directory.Exists(dir))
            {
                Console.WriteLine("Export folder not found: " + dir);
                return 1;
            }
            try
            {
                Docs.DocsCommand.Run(dir, markdown, html, check);
                Console.WriteLine("Done.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR: " + ex.Message);
                return 2;
            }
        }

        static void PrintUsage()
        {
            Console.WriteLine("Usage:");
            Console.WriteLine("  TiaPortalExport.exe [--markdown] [--html] <project> <output folder> [<project> <output folder> ...]");
            Console.WriteLine("  TiaPortalExport.exe docs [--markdown] [--html] <export folder>");
            Console.WriteLine("A project is an .ap18 file or a .zap18 archive. Output folders must be empty or not exist yet.");
            Console.WriteLine("--markdown and --html also write readable documents into each export folder.");
            Console.WriteLine("docs makes them from an existing export folder, without TIA Portal (both if no option is given).");
            Console.WriteLine("For a window to choose the project in, start TiaPortalExportGui.exe.");
        }

        static bool IsProjectFile(string path)
        {
            string ext;
            try { ext = Path.GetExtension(path.Trim().Trim('"')).ToLowerInvariant(); }
            catch (ArgumentException) { return false; }
            return ext == ".ap18" || ext == ".zap18";
        }

        static void CheckProject(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException("Project not found: " + path);
            if (!IsProjectFile(path))
                throw new ArgumentException("Expected an .ap18 project or a .zap18 archive: " + path);
        }
    }
}
