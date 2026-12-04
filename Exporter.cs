// Everything that talks to TIA Portal through Openness: opens or retrieves each
// project, exports blocks, PLC data types, tag tables and the hardware
// configuration, writes index.csv and closes the project without saving.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.Cax;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Alarm;
using Siemens.Engineering.SW.Alarm.Exceptions;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

namespace TiaPortalExport
{
    // Collects what one project export produced.
    class ExportRun
    {
        public readonly string Root;
        public readonly List<ExportEntry> Entries = new List<ExportEntry>();
        public int Failures;

        public ExportRun(string root)
        {
            Root = Path.GetFullPath(root);
        }

        public string Relative(string path)
        {
            string full = Path.GetFullPath(path);
            return full.StartsWith(Root, StringComparison.OrdinalIgnoreCase)
                ? full.Substring(Root.Length).TrimStart('\\', '/')
                : full;
        }

        public bool Try(string what, Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception ex)
            {
                Failures++;
                Console.WriteLine("FAIL " + what + ": " + ex.Message.Trim());
                return false;
            }
        }

        public static string StatusOf(ExportEntry e, bool wantsSource)
        {
            bool xml = e.XmlFile.Length > 0, source = e.SourceFile.Length > 0;
            if (xml && (source || !wantsSource)) return "exported";
            return xml || source ? "partly exported" : "failed";
        }
    }

    // Everything that uses the Siemens API is in this class.
    static class Exporter
    {
        // The running TIA Portal. It is replaced if TIA Portal stops during the HMI export.
        static TiaPortal tia;

        // Exports each project into its folder with one TIA Portal instance.
        // Returns the number of objects that failed to export.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int ExportProjects(string[] projects, string[] outDirs, bool hmi = false, bool projectData = false)
        {
            int failures = 0;
            Console.WriteLine("Starting TIA Portal V18 without user interface (this can take a minute)...");
            tia = new TiaPortal(TiaPortalMode.WithoutUserInterface);
            try
            {
                for (int i = 0; i < projects.Length; i++)
                    failures += ExportProject(projects[i], outDirs[i], hmi, projectData);
            }
            finally
            {
                try { tia.Dispose(); }
                catch (Exception ex) { Console.WriteLine("Could not close TIA Portal cleanly: " + ex.Message.Trim()); }
            }
            return failures;
        }

        static int ExportProject(string projectPath, string outDir, bool hmi, bool projectData)
        {
            var run = new ExportRun(outDir);
            Directory.CreateDirectory(run.Root);

            string retrieveDir = null;
            Project project = null;
            try
            {
                project = OpenProject(projectPath, ref retrieveDir);

                Console.WriteLine("Exporting project '" + project.Name + "' to " + run.Root);
                foreach (Device device in AllDevices(project))
                {
                    foreach (PlcSoftware plc in FindPlcs(device.DeviceItems))
                    {
                        Console.WriteLine("PLC '" + plc.Name + "'");
                        string plcDir = Path.Combine(run.Root, Util.Safe(plc.Name));
                        ExportBlocks(run, plc, plc.BlockGroup, Path.Combine(plcDir, "Blocks"), "");
                        ExportTypes(run, plc, plc.TypeGroup, Path.Combine(plcDir, "Types"), "");
                        ExportTags(run, plc, plc.TagTableGroup, Path.Combine(plcDir, "Tags"), "");
                        ExportAlarmTexts(run, plc, Path.Combine(plcDir, "Alarms"));
                        if (projectData) ProjectData.ExportPlc(run, project, plc, plcDir);
                    }
                }
                ExportProjectTexts(run, project);
                ExportHardware(run, project);
                ExportIndex.Write(run.Root, run.Entries);
                if (projectData) ProjectData.ExportProject(run, project);
                if (hmi)    // not in index.csv
                    HmiExporter.Export(run, project, () => project = Restart(projectPath, ref retrieveDir));
            }
            finally
            {
                // Close without saving: exporting changes nothing. If TIA Portal has stopped,
                // closing fails; the retrieved copy is removed anyway.
                if (project != null)
                {
                    try { project.Close(); }
                    catch (Exception ex) { Console.WriteLine("Could not close the project: " + ex.Message.Trim()); }
                }
                if (retrieveDir != null) Util.TryDeleteDirectory(retrieveDir); // also after a failed retrieve
            }
            return run.Failures;
        }

        // A .zap18 archive is retrieved into a new temporary folder; a project file is opened.
        static Project OpenProject(string projectPath, ref string retrieveDir)
        {
            if (!Path.GetExtension(projectPath).Equals(".zap18", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Opening " + projectPath + " ...");
                return tia.Projects.Open(new FileInfo(projectPath));
            }
            Console.WriteLine("Retrieving archive " + projectPath + " ...");
            retrieveDir = NewRetrieveDir();
            try
            {
                return tia.Projects.Retrieve(new FileInfo(projectPath), new DirectoryInfo(retrieveDir));
            }
            catch (Exception ex)
            {
                // Seen once with an archive that contains another .zap18: "Access to the path
                // ... was denied" right after extracting. The same archive retrieved fine
                // on the next try, so try once more before giving up.
                Console.WriteLine("Retrieve failed, trying once more in 15 s: " + ex.Message.Trim());
                Util.TryDeleteDirectory(retrieveDir);
                System.Threading.Thread.Sleep(15000);
                retrieveDir = NewRetrieveDir();
                return tia.Projects.Retrieve(new FileInfo(projectPath), new DirectoryInfo(retrieveDir));
            }
        }

        // TIA Portal stopped while the HMI was read: start it again and open the project again
        // (an archive is retrieved again, into a new folder). Nothing has been changed, so
        // nothing is lost.
        static Project Restart(string projectPath, ref string retrieveDir)
        {
            try { tia.Dispose(); } catch (Exception) { }
            if (retrieveDir != null) { Util.TryDeleteDirectory(retrieveDir); retrieveDir = null; }
            Console.WriteLine("Starting TIA Portal again (this can take a minute)...");
            tia = new TiaPortal(TiaPortalMode.WithoutUserInterface);
            return OpenProject(projectPath, ref retrieveDir);
        }

        static string NewRetrieveDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "TiaPortalExport", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void ExportBlocks(ExportRun run, PlcSoftware plc, PlcBlockGroup group, string dir, string folder)
        {
            Console.WriteLine("  Blocks: " + Util.ShowFolder(folder));
            Directory.CreateDirectory(dir);
            foreach (PlcBlock block in group.Blocks)
            {
                var entry = new ExportEntry
                {
                    Category = "Block",
                    Plc = plc.Name,
                    Folder = folder,
                    Name = block.Name,
                    Type = block.GetType().Name,
                    Number = Get(() => block.Number.ToString(CultureInfo.InvariantCulture)),
                    Language = Get(() => block.ProgrammingLanguage.ToString())
                };

                if (block.IsKnowHowProtected)
                {
                    entry.Status = "protected";
                }
                else
                {
                    string baseName = Path.Combine(dir, Util.Safe(block.Name));
                    string ext = SourceExtension(block);
                    if (run.Try(block.Name + " (xml)", () =>
                            block.Export(new FileInfo(baseName + ".xml"), ExportOptions.WithDefaults)))
                        entry.XmlFile = run.Relative(baseName + ".xml");
                    if (ext != null && run.Try(block.Name + " (" + ext + ")", () =>
                            plc.ExternalSourceGroup.GenerateSource(new[] { block },
                                new FileInfo(baseName + ext), GenerateOptions.None)))
                        entry.SourceFile = run.Relative(baseName + ext);
                    entry.Status = ExportRun.StatusOf(entry, ext != null);
                }
                run.Entries.Add(entry);
            }

            foreach (PlcBlockUserGroup sub in group.Groups)
                ExportBlocks(run, plc, sub, Path.Combine(dir, Util.Safe(sub.Name)), Util.SubFolder(folder, sub.Name));
        }

        // Text sources TIA V18 can generate. LAD, FBD and GRAPH blocks stay XML only.
        static string SourceExtension(PlcBlock block)
        {
            if (block is GlobalDB) return ".db";
            if (block is DataBlock) return null; // instance DBs: the XML is enough
            if (block.ProgrammingLanguage == ProgrammingLanguage.SCL) return ".scl";
            if (block.ProgrammingLanguage == ProgrammingLanguage.STL) return ".awl";
            return null;
        }

        static void ExportTypes(ExportRun run, PlcSoftware plc, PlcTypeGroup group, string dir, string folder)
        {
            Directory.CreateDirectory(dir);
            foreach (PlcType type in group.Types)
            {
                var entry = new ExportEntry
                {
                    Category = "PLC data type", Plc = plc.Name, Folder = folder, Name = type.Name, Type = "UDT"
                };
                string baseName = Path.Combine(dir, Util.Safe(type.Name));
                if (run.Try(type.Name + " (xml)", () =>
                        type.Export(new FileInfo(baseName + ".xml"), ExportOptions.WithDefaults)))
                    entry.XmlFile = run.Relative(baseName + ".xml");
                if (run.Try(type.Name + " (.udt)", () =>
                        plc.ExternalSourceGroup.GenerateSource(new[] { type },
                            new FileInfo(baseName + ".udt"), GenerateOptions.None)))
                    entry.SourceFile = run.Relative(baseName + ".udt");
                entry.Status = ExportRun.StatusOf(entry, true);
                run.Entries.Add(entry);
            }
            foreach (PlcTypeUserGroup sub in group.Groups)
                ExportTypes(run, plc, sub, Path.Combine(dir, Util.Safe(sub.Name)), Util.SubFolder(folder, sub.Name));
        }

        static void ExportTags(ExportRun run, PlcSoftware plc, PlcTagTableGroup group, string dir, string folder)
        {
            Directory.CreateDirectory(dir);
            foreach (PlcTagTable table in group.TagTables)
            {
                var entry = new ExportEntry
                {
                    Category = "Tag table", Plc = plc.Name, Folder = folder, Name = table.Name, Type = "Tag table"
                };
                string file = Path.Combine(dir, Util.Safe(table.Name) + ".xml");
                if (run.Try(table.Name + " (tags)", () => table.Export(new FileInfo(file), ExportOptions.WithDefaults)))
                    entry.XmlFile = run.Relative(file);
                entry.Status = ExportRun.StatusOf(entry, false);
                run.Entries.Add(entry);
            }
            foreach (PlcTagTableUserGroup sub in group.Groups)
                ExportTags(run, plc, sub, Path.Combine(dir, Util.Safe(sub.Name)), Util.SubFolder(folder, sub.Name));
        }

        // PLC text lists and the texts of the PLC alarms (Program_Alarm and other instances: alarm
        // text, info text, additional texts, alarm class). TIA Portal writes them only as Excel
        // files; they are kept as CSV (see XlsxText). Not in index.csv.
        //   <out>\<PLC>\Alarms\TextLists*.csv, AlarmTexts*.csv
        static void ExportAlarmTexts(ExportRun run, PlcSoftware plc, string dir)
        {
            Console.WriteLine("  Alarm texts and text lists");
            string tmp = NewRetrieveDir();
            try
            {
                run.Try("PLC text lists", () =>
                {
                    var provider = plc.GetService<PlcAlarmTextListProvider>();
                    if (provider == null) throw new InvalidOperationException("TIA Portal offers no text list export for this PLC.");
                    string xlsx = Path.Combine(tmp, "TextLists.xlsx");
                    TextListXlsxResult result;
                    try { result = provider.ExportToXlsx(new FileInfo(xlsx)); }
                    catch (TextListNotFoundException) { Console.WriteLine("  No PLC text lists."); return; }
                    if (result.State == TextListXlsxResultState.Error || !File.Exists(xlsx))
                        throw new IOException("TIA Portal could not export the text lists. Log: " + result.LogFilePath);
                    if (result.State == TextListXlsxResultState.Warning) Console.WriteLine("  Text lists exported with warnings. Log: " + result.LogFilePath);
                    XlsxText.ToCsv(xlsx, dir, "TextLists");
                });
                run.Try("PLC alarm texts", () =>
                {
                    var provider = plc.GetService<PlcAlarmTextProvider>();
                    if (provider == null) throw new InvalidOperationException("TIA Portal offers no alarm text export for this PLC.");
                    string xlsx = Path.Combine(tmp, "AlarmTexts.xlsx");
                    PlcAlarmTextXlsxResult result = provider.ExportInstanceTextsToXlsx(new FileInfo(xlsx), null, PlcAlarmTextXlsxExportOption.All);
                    if (result.State == PlcAlarmTextXlsxResultState.Error || !File.Exists(xlsx))
                        throw new IOException("TIA Portal could not export the alarm texts. Log: " + result.LogFilePath);
                    if (result.State == PlcAlarmTextXlsxResultState.Warning) Console.WriteLine("  Alarm texts exported with warnings. Log: " + result.LogFilePath);
                    XlsxText.ToCsv(xlsx, dir, "AlarmTexts");
                });
            }
            finally { Util.TryDeleteDirectory(tmp); }
        }

        // Every text of the project (TIA Portal's "Export project texts"): alarm texts of FBs and
        // of each instance, text lists of the PLC and the HMI, comments, HMI screen texts. In the
        // reference language and one other project language. Written as <out>\ProjectTexts.csv:
        // without TIA's internal ID column, sorted by the path of the text, so the same project
        // gives the same file. Not in index.csv.
        static void ExportProjectTexts(ExportRun run, Project project)
        {
            Console.WriteLine("Exporting project texts...");
            string tmp = NewRetrieveDir();
            try
            {
                run.Try("project texts", () =>
                {
                    LanguageSettings languages = project.LanguageSettings;
                    var source = languages.ReferenceLanguage.Culture;
                    var target = languages.ActiveLanguages.Select(l => l.Culture).FirstOrDefault(c => !c.Equals(source)) ?? source;
                    string xlsx = Path.Combine(tmp, "ProjectTexts.xlsx");
                    project.ExportProjectTexts(new FileInfo(xlsx), source, target);
                    if (!File.Exists(xlsx)) throw new IOException("TIA Portal wrote no file.");
                    var sheets = XlsxText.Read(xlsx);
                    List<string[]> rows = sheets.Where(sh => sh.Key.IndexOf("User", StringComparison.OrdinalIgnoreCase) >= 0)
                                                .Select(sh => sh.Value).FirstOrDefault() ?? sheets.First().Value;
                    if (rows.Count == 0) return;
                    string[] header = rows[0];
                    int width = rows.Max(r => r.Length);
                    var keep = Enumerable.Range(0, width).Where(i => (i >= header.Length || header[i] != "Internal ID") &&
                                                                     rows.Skip(1).Any(r => i < r.Length && r[i].Length > 0)).ToList();
                    Func<string[], string[]> pick = r => keep.Select(i => i < r.Length ? r[i] : "").ToArray();
                    var body = rows.Skip(1).Select(pick)
                                   .OrderBy(r => r.Length > 1 ? r[1] : "", StringComparer.Ordinal).ThenBy(r => r[0], StringComparer.Ordinal)
                                   .ThenBy(r => string.Join("|", r), StringComparer.Ordinal);
                    File.WriteAllText(Path.Combine(run.Root, "ProjectTexts.csv"), XlsxText.Csv(new[] { pick(header) }.Concat(body)),
                                      new System.Text.UTF8Encoding(true));
                });
            }
            finally { Util.TryDeleteDirectory(tmp); }
        }

        // Whole-project hardware configuration as AutomationML.
        static void ExportHardware(ExportRun run, Project project)
        {
            Console.WriteLine("Exporting hardware configuration (AML)...");
            string aml = Path.Combine(run.Root, "Hardware.aml");
            var entry = new ExportEntry { Category = "Hardware", Name = "Hardware configuration", Type = "AML" };
            if (run.Try("hardware (aml)", () =>
                {
                    CaxProvider cax = project.GetService<CaxProvider>();
                    if (cax == null) throw new InvalidOperationException("CAx export is not available.");
                    cax.Export(project, new FileInfo(aml), new FileInfo(Path.Combine(run.Root, "Hardware_export.log")));
                    if (!File.Exists(aml)) throw new IOException("No AML file was written. See Hardware_export.log.");
                }))
                entry.XmlFile = run.Relative(aml);
            entry.Status = ExportRun.StatusOf(entry, false);
            run.Entries.Add(entry);
        }

        // Devices can sit at the top level or inside device folders.
        internal static IEnumerable<Device> AllDevices(Project project)
        {
            foreach (Device d in project.Devices) yield return d;
            foreach (DeviceUserGroup g in project.DeviceGroups)
                foreach (Device d in DevicesInGroup(g)) yield return d;
        }

        static IEnumerable<Device> DevicesInGroup(DeviceUserGroup group)
        {
            foreach (Device d in group.Devices) yield return d;
            foreach (DeviceUserGroup sub in group.Groups)
                foreach (Device d in DevicesInGroup(sub)) yield return d;
        }

        // The PLC software hangs off the CPU's device item, which can be nested.
        static IEnumerable<PlcSoftware> FindPlcs(DeviceItemComposition items)
        {
            foreach (DeviceItem item in items)
            {
                SoftwareContainer container = item.GetService<SoftwareContainer>();
                PlcSoftware plc = container != null ? container.Software as PlcSoftware : null;
                if (plc != null) yield return plc;
                foreach (PlcSoftware nested in FindPlcs(item.DeviceItems)) yield return nested;
            }
        }

        static string Get(Func<string> read)
        {
            try { return read(); } catch { return "?"; }
        }
    }
}
