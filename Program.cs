// TiaPortalExport: export TIA Portal V18 projects to files with TIA Portal Openness.
// This is the command-line program; TiaPortalExportGui.exe (folder Gui) is a window
// around it.
//
//   TiaPortalExport.exe <project> <output folder> [<project> <output folder> ...]
//
// A project is an .ap18 file or a .zap18 archive. Archives are retrieved into
// %TEMP%\TiaPortalExport first. Several projects are exported with one TIA Portal
// instance, which saves a minute of start-up time per project. Projects are always
// closed without saving.
//
// Exit codes: 0 everything exported, 3 some objects failed (see the FAIL lines),
// 1 wrong arguments, 2 error (a project could not be opened or exported).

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

            if (args.Length == 0 || args.Length % 2 != 0)
            {
                PrintUsage();
                return 1;
            }

            try
            {
                var projects = new List<string>();
                var outDirs = new List<string>();
                for (int i = 0; i < args.Length; i += 2)
                {
                    string project = Path.GetFullPath(args[i]);
                    string outDir = Path.GetFullPath(args[i + 1]);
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

        static void PrintUsage()
        {
            Console.WriteLine("Usage:");
            Console.WriteLine("  TiaPortalExport.exe <project> <output folder> [<project> <output folder> ...]");
            Console.WriteLine("A project is an .ap18 file or a .zap18 archive. Output folders must be empty or not exist yet.");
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
