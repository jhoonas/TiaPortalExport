// Project data besides blocks, types, tags and texts. All of it is read only and none of it is in
// index.csv:
//   <out>\<PLC>\Technology objects\<name>.xml      technology objects (PID_Compact, ...) with their parameters
//   <out>\<PLC>\Watch tables\<folders>\<name>.xml  watch tables and force tables
//   <out>\<PLC>\Snapshots\<DB>.xml                 snapshot values of the data blocks that have them
//   <out>\<PLC>\OPC UA\*.xml                       OPC UA server interfaces and the server's address space
//   <out>\<PLC>\SystemConstants.csv                hardware identifiers and other system constants
//   <out>\<PLC>\Blocks.csv                         per block: dates, consistent, know-how protected
//   <out>\Project.csv, ProjectHistory.csv          project properties, languages, products, history
//   <out>\ProjectLibrary.csv                       library types and their versions
//   <out>\AlarmClasses.*                           PLC alarm classes
//   <out>\SystemDiagnostics.*                      system diagnostics settings
//   <out>\HardwareParameters.csv                   every parameter Openness shows for each device item and channel

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.HW.Systemdiagnostics.Settings;
using Siemens.Engineering.HW.Utilities;
using Siemens.Engineering.Library.Types;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Alarm;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.OpcUa;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.TechnologicalObjects;
using Siemens.Engineering.SW.WatchAndForceTables;

namespace TiaPortalExport
{
    static class ProjectData
    {
        public static void ExportPlc(ExportRun run, Project project, PlcSoftware plc, string plcDir)
        {
            TechnologyObjects(run, plc, Path.Combine(plcDir, "Technology objects"));
            WatchTables(run, plc.WatchAndForceTableGroup, Path.Combine(plcDir, "Watch tables"), "");
            SystemConstants(run, plc, Path.Combine(plcDir, "SystemConstants.csv"));
            BlocksAndSnapshots(run, plc, plcDir);
            OpcUa(run, project, plc, Path.Combine(plcDir, "OPC UA"));
        }

        public static void ExportProject(ExportRun run, Project project)
        {
            Console.WriteLine("Exporting project data...");
            run.Try("project properties", () => Properties(run, project));
            run.Try("project library", () => Library(run, project));
            Provider(run, "alarm classes", () => project.GetService<AlarmClassDataProvider>(), (p, file) =>
            {
                AlarmClassExportImportResult r = ((AlarmClassDataProvider)p).Export(new FileInfo(file));
                if (r.State.ToString() == "Error") throw new IOException(string.Join(" ", r.Messages.Cast<object>().Select(m => Text(m))));
            }, Path.Combine(run.Root, "AlarmClasses"));
            Provider(run, "system diagnostics settings", () => project.GetService<SystemdiagnosticsSettingsDataProvider>(),
                     (p, file) => ((SystemdiagnosticsSettingsDataProvider)p).Export(new FileInfo(file)), Path.Combine(run.Root, "SystemDiagnostics"));
            run.Try("hardware parameters", () => HardwareParameters(run, project));
        }

        static void TechnologyObjects(ExportRun run, PlcSoftware plc, string dir)
        {
            List<TechnologicalInstanceDB> tos = plc.TechnologicalObjectGroup.TechnologicalObjects.ToList();
            if (tos.Count == 0) return;
            Console.WriteLine("  Technology objects: " + tos.Count);
            Directory.CreateDirectory(dir);
            foreach (TechnologicalInstanceDB to in tos)
                run.Try(to.Name + " (technology object)", () =>
                    to.Export(new FileInfo(Path.Combine(dir, Util.Safe(to.Name) + ".xml")), ExportOptions.WithDefaults));
        }

        static void WatchTables(ExportRun run, PlcWatchAndForceTableGroup group, string dir, string folder)
        {
            int n = group.WatchTables.Count + group.ForceTables.Count;
            if (n > 0)
            {
                Console.WriteLine("  Watch and force tables: " + Util.ShowFolder(folder) + " (" + n + ")");
                Directory.CreateDirectory(dir);
            }
            foreach (PlcWatchTable t in group.WatchTables)
                run.Try(t.Name + " (watch table)", () => TableCsv(t.Entries.Cast<IEngineeringObject>(), Path.Combine(dir, Util.Safe(t.Name) + ".csv")));
            foreach (PlcForceTable t in group.ForceTables)
                run.Try(t.Name + " (force table)", () => TableCsv(t.Entries.Cast<IEngineeringObject>(), Path.Combine(dir, Util.Safe(t.Name) + ".csv")));
            foreach (PlcWatchAndForceTableUserGroup sub in group.Groups)
                WatchTables(run, sub, Path.Combine(dir, Util.Safe(sub.Name)), Util.SubFolder(folder, sub.Name));
        }

        // TIA Portal refuses the XML export of a table it finds inconsistent (e.g. an entry whose
        // tag was renamed), so the entries are read one by one: one row per entry.
        static readonly string[] EntryColumns = { "Name", "Address", "DisplayFormat", "MonitorTrigger", "ModifyTrigger", "ModifyValue", "ModifyIntention", "ForceValue", "ForceIntention", "Comment" };

        static void TableCsv(IEnumerable<IEngineeringObject> entries, string file)
        {
            var rows = new List<string[]>();
            List<string> columns = null;
            foreach (IEngineeringObject e in entries)
            {
                if (columns == null)
                {
                    var names = new HashSet<string>(e.GetAttributeInfos().Select(a => a.Name)) { "Comment" };
                    columns = EntryColumns.Where(names.Contains).ToList();
                    rows.Add(columns.ToArray());
                }
                rows.Add(Values(e, columns).ToArray());
            }
            if (columns == null) rows.Add(EntryColumns);
            WriteCsv(file, rows);
        }

        // The tag table export leaves system constants out. Columns are the attributes TIA
        // Portal shows for a system constant, after the tag table it belongs to.
        static void SystemConstants(ExportRun run, PlcSoftware plc, string file)
        {
            run.Try("system constants", () =>
            {
                var rows = new List<string[]>();
                List<string> names = null;
                foreach (PlcTagTable table in AllTagTables(plc.TagTableGroup))
                    foreach (PlcSystemConstant c in table.SystemConstants)
                    {
                        if (names == null)
                        {
                            names = ((IEngineeringObject)c).GetAttributeInfos().Select(a => a.Name).Where(a => a != "Parent").ToList();
                            rows.Add(new[] { "Tag table" }.Concat(names).ToArray());
                        }
                        rows.Add(new[] { table.Name }.Concat(Values(c, names)).ToArray());
                    }
                if (names == null) return;
                Console.WriteLine("  System constants: " + (rows.Count - 1));
                WriteCsv(file, rows);
            });
        }

        static IEnumerable<PlcTagTable> AllTagTables(PlcTagTableGroup group)
        {
            foreach (PlcTagTable t in group.TagTables) yield return t;
            foreach (PlcTagTableUserGroup sub in group.Groups)
                foreach (PlcTagTable t in AllTagTables(sub)) yield return t;
        }

        // Blocks.csv: what the block export leaves out. Compile dates are left out on purpose:
        // they change with every compile, also when nothing else changed.
        // Snapshots: TIA Portal keeps the actual values of a data block when someone takes a
        // snapshot online; the export of a data block without one is not kept.
        static void BlocksAndSnapshots(ExportRun run, PlcSoftware plc, string plcDir)
        {
            var rows = new List<string[]> { new[] { "Folder", "Name", "Number", "Type", "Modified", "Code modified", "Interface modified", "Created", "Consistent", "Know-how protected" } };
            string snapDir = Path.Combine(plcDir, "Snapshots");
            int snapshots = 0;
            foreach (var fb in AllBlocks(plc.BlockGroup, ""))
            {
                PlcBlock b = fb.Value;
                rows.Add(new[] { fb.Key, b.Name, Get(() => b.Number.ToString(CultureInfo.InvariantCulture)), b.GetType().Name,
                                 Get(() => Time(b.ModifiedDate)), Get(() => Time(b.CodeModifiedDate)), Get(() => Time(b.InterfaceModifiedDate)),
                                 Get(() => Time(b.CreationDate)), Get(() => b.IsConsistent ? "yes" : "no"), Get(() => b.IsKnowHowProtected ? "yes" : "no") });
                if (b is DataBlock && !b.IsKnowHowProtected)
                    run.Try(b.Name + " (snapshot)", () =>
                    {
                        InterfaceSnapshot snap = b.GetService<InterfaceSnapshot>();
                        if (snap == null) return;
                        Directory.CreateDirectory(snapDir);
                        string file = Path.Combine(snapDir, Util.Safe(b.Name) + ".xml");
                        snap.Export(new FileInfo(file), ExportOptions.WithDefaults);
                        if (HasSnapshotValues(file)) snapshots++;
                        else File.Delete(file);
                    });
            }
            WriteCsv(Path.Combine(plcDir, "Blocks.csv"), rows);
            if (Directory.Exists(snapDir) && !Directory.EnumerateFileSystemEntries(snapDir).Any()) Directory.Delete(snapDir);
            Console.WriteLine("  Block dates: " + (rows.Count - 1) + " blocks; data blocks with snapshot values: " + snapshots);
        }

        // The export of a data block without snapshot values holds only the block name:
        // <SW.Blocks.InterfaceSnapshot><AttributeList><Name>..</Name></AttributeList></SW.Blocks.InterfaceSnapshot>
        internal static bool HasSnapshotValues(string file)
        {
            XElement snap = XDocument.Load(file).Root.Elements().FirstOrDefault(e => e.Name.LocalName == "SW.Blocks.InterfaceSnapshot");
            if (snap == null) return true;
            return snap.Elements().Any(e => e.Name.LocalName != "AttributeList") ||
                   snap.Elements().Where(e => e.Name.LocalName == "AttributeList").Elements().Any(e => e.Name.LocalName != "Name");
        }

        static IEnumerable<KeyValuePair<string, PlcBlock>> AllBlocks(PlcBlockGroup group, string folder)
        {
            foreach (PlcBlock b in group.Blocks) yield return new KeyValuePair<string, PlcBlock>(folder, b);
            foreach (PlcBlockUserGroup sub in group.Groups)
                foreach (var b in AllBlocks(sub, Util.SubFolder(folder, sub.Name))) yield return b;
        }

        // The address space of the CPU's OPC UA server and each server interface.
        static void OpcUa(ExportRun run, Project project, PlcSoftware plc, string dir)
        {
            DeviceItem cpu = (plc.Parent as SoftwareContainer)?.Parent as DeviceItem;
            OpcUaExportProvider provider = ((IEnumerable)project.HwUtilities).OfType<OpcUaExportProvider>().FirstOrDefault();
            if (cpu != null && provider != null)
                run.Try("OPC UA server (" + cpu.Name + ")", () =>
                {
                    Directory.CreateDirectory(dir);
                    string file = Path.Combine(dir, "Server.xml");
                    provider.Export(cpu, new FileInfo(file));
                    WithoutExportTime(file);
                });
            OpcUaProvider ua = plc.GetService<OpcUaProvider>();
            if (ua == null) return;
            ServerInterfaceGroup g = ua.CommunicationGroup.ServerInterfaceGroup;
            foreach (ServerInterface s in g.ServerInterfaces)
                run.Try(s.Name + " (OPC UA server interface)", () => { Directory.CreateDirectory(dir); s.Export(new FileInfo(Path.Combine(dir, "Interface - " + Util.Safe(s.Name) + ".xml"))); });
            foreach (SimaticInterface s in g.SimaticInterfaces)
                run.Try(s.Name + " (OPC UA SIMATIC interface)", () => { Directory.CreateDirectory(dir); s.Export(new FileInfo(Path.Combine(dir, "SIMATIC - " + Util.Safe(s.Name) + ".xml"))); });
            foreach (ReferenceNamespace s in g.ReferenceNamespaces)
                run.Try(s.Name + " (OPC UA reference namespace)", () => { Directory.CreateDirectory(dir); s.Export(new FileInfo(Path.Combine(dir, "Reference - " + Util.Safe(s.Name) + ".xml"))); });
            if (Directory.Exists(dir)) Console.WriteLine("  OPC UA: " + Directory.GetFiles(dir).Length + " files");
        }

        // The server's address space is generated at export: its LastModified is the export time,
        // so it is removed, and the same project gives the same file.
        internal static void WithoutExportTime(string file)
        {
            byte[] raw = File.ReadAllBytes(file);
            bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
            string xml = new UTF8Encoding(false).GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0));
            string fixedXml = System.Text.RegularExpressions.Regex.Replace(xml, "(<UANodeSet)\\s+LastModified=\"[^\"]*\"", "$1", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(10));
            if (fixedXml != xml) File.WriteAllText(file, fixedXml, new UTF8Encoding(bom));
        }

        // Exports through a TIA Portal service that writes one file in the format its extension
        // names. An Excel file is kept as CSV.
        static readonly string[] Extensions = { ".xml", ".xlsx", ".csv", ".dat", ".txt", ".json", ".aml" };

        static void Provider(ExportRun run, string what, Func<object> get, Action<object, string> export, string stem)
        {
            object p;
            try { p = get(); } catch (Exception) { p = null; }
            if (p == null) return;
            string tmp = Path.Combine(Path.GetTempPath(), "TiaPortalExport", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                run.Try(what, () =>
                {
                    var refused = new List<string>();
                    foreach (string ext in Extensions)
                    {
                        string file = Path.Combine(tmp, "x" + ext);
                        try { export(p, file); }
                        catch (Exception ex) { refused.Add(ext + ": " + ex.Message.Trim().Split('\n').Last().Trim()); continue; }
                        if (!File.Exists(file)) { refused.Add(ext + ": no file"); continue; }
                        if (ext == ".xlsx") XlsxText.ToCsv(file, Path.GetDirectoryName(stem), Path.GetFileName(stem));
                        else File.Copy(file, stem + ext, true);
                        Console.WriteLine("  " + what + ": " + ext);
                        return;
                    }
                    throw new IOException(string.Join("; ", refused));
                });
            }
            finally { Util.TryDeleteDirectory(tmp); }
        }

        static void Properties(ExportRun run, Project project)
        {
            var rows = new List<string[]> { new[] { "Property", "Value" } };
            foreach (string n in new[] { "Name", "Author", "Comment", "Copyright", "Family", "Version", "CreationTime", "LastModified", "LastModifiedBy" })
            {
                string v = Attr(project, n);
                if (v != null) rows.Add(new[] { n, v });
            }
            LanguageSettings languages = project.LanguageSettings;
            rows.Add(new[] { "ReferenceLanguage", languages.ReferenceLanguage.Culture.Name });
            foreach (Language l in languages.ActiveLanguages) rows.Add(new[] { "ProjectLanguage", l.Culture.Name });
            foreach (UsedProduct u in project.UsedProducts) rows.Add(new[] { "UsedProduct", u.Name + " " + u.Version });
            WriteCsv(Path.Combine(run.Root, "Project.csv"), rows);

            var history = new List<string[]> { new[] { "Time", "Text" } };
            foreach (HistoryEntry e in project.HistoryEntries) history.Add(new[] { Time(e.DateTime), Text(e.Text) });
            WriteCsv(Path.Combine(run.Root, "ProjectHistory.csv"), history);
        }

        static void Library(ExportRun run, Project project)
        {
            var rows = new List<string[]> { new[] { "Folder", "Type", "Kind", "Version", "Default", "State", "Author", "Modified", "Comment" } };
            AddTypes(project.ProjectLibrary.TypeFolder, "", rows);
            WriteCsv(Path.Combine(run.Root, "ProjectLibrary.csv"), rows);
            Console.WriteLine("  Project library: " + (rows.Count - 1) + " type versions");
        }

        static void AddTypes(LibraryTypeFolder folder, string path, List<string[]> rows)
        {
            foreach (LibraryType t in folder.Types)
            {
                string kind = t.GetType().Name.Replace("LibraryType", "");
                foreach (LibraryTypeVersion v in t.Versions)
                    rows.Add(new[] { path, t.Name, kind.Length == 0 ? "PLC" : kind, Get(() => v.VersionNumber.ToString()), Get(() => v.IsDefault ? "yes" : "no"),
                                     Get(() => v.State.ToString()), Get(() => v.Author), Get(() => Time(v.ModifiedDate)), Get(() => Text(v.Comment)) });
            }
            foreach (LibraryTypeUserFolder sub in folder.Folders)
                AddTypes(sub, Util.SubFolder(path, sub.Name), rows);
        }

        // Every attribute Openness shows for each device item and each channel, one row per value
        // that is not empty. The CAx export (Hardware.aml) has the modules and addresses but not
        // these parameters. "Items" and "Container" are left out: the Item column already has them.
        static void HardwareParameters(ExportRun run, Project project)
        {
            var rows = new List<string[]> { new[] { "Device", "Item", "Channel", "Parameter", "Value" } };
            Action<string, string, string, IEngineeringObject> add = (device, item, channel, o) =>
            {
                foreach (var a in Attributes(o))
                    if (a.Value.Length > 0 && a.Key != "Items" && a.Key != "Container")
                        rows.Add(new[] { device, item, channel, a.Key, a.Value });
            };
            var devices = Exporter.AllDevices(project).ToList();
            foreach (Device d in project.UngroupedDevicesGroup.Devices) devices.Add(d);
            foreach (Device d in devices)
            {
                add(d.Name, "", "", d);
                foreach (var item in Items(d.DeviceItems, ""))
                {
                    add(d.Name, item.Key, "", item.Value);
                    foreach (Channel ch in item.Value.Channels)
                        add(d.Name, item.Key, Get(() => ch.Type + " " + ch.Number.ToString(CultureInfo.InvariantCulture)), ch);
                }
            }
            WriteCsv(Path.Combine(run.Root, "HardwareParameters.csv"), rows);
            Console.WriteLine("  Hardware parameters: " + devices.Count + " devices, " + (rows.Count - 1) + " values");
        }

        static IEnumerable<KeyValuePair<string, DeviceItem>> Items(DeviceItemComposition items, string path)
        {
            foreach (DeviceItem i in items)
            {
                string p = path.Length == 0 ? i.Name : path + "/" + i.Name;
                yield return new KeyValuePair<string, DeviceItem>(p, i);
                foreach (var sub in Items(i.DeviceItems, p)) yield return sub;
            }
        }

        // Readable attributes of one object; device items of the same .NET type have different
        // attributes, so they are asked per object. Attributes that don't apply are left out.
        static IEnumerable<KeyValuePair<string, string>> Attributes(IEngineeringObject o)
        {
            List<string> names;
            try
            {
                names = o.GetAttributeInfos()
                         .Where(a => a.AccessMode == EngineeringAttributeAccessMode.Read || a.AccessMode == EngineeringAttributeAccessMode.ReadWrite)
                         .Select(a => a.Name)
                         .Where(n => n != "Parent" && n.IndexOf("Password", StringComparison.OrdinalIgnoreCase) < 0 &&
                                     n.IndexOf("Certificate", StringComparison.OrdinalIgnoreCase) < 0)
                         .ToList();
            }
            catch (Exception) { yield break; }
            IList<object> values = null;
            try { values = o.GetAttributes(names); } catch (Exception) { values = null; }
            for (int i = 0; i < names.Count; i++)
            {
                object v;
                if (values != null && values.Count == names.Count) v = values[i];
                else
                {
                    try { v = o.GetAttribute(names[i]); }
                    catch (Exception) { continue; }
                }
                yield return new KeyValuePair<string, string>(names[i], Show(v));
            }
        }

        static IEnumerable<string> Values(IEngineeringObject o, List<string> names)
        {
            foreach (string n in names)
            {
                string v;
                try { v = Show(o.GetAttribute(n)); } catch (Exception) { v = ""; }
                yield return v;
            }
        }

        static string Show(object v)
        {
            if (v == null) return "";
            if (v is string s) return s;
            if (v is MultilingualText) return Text(v);
            if (v is DateTime t) return Time(t);
            if (v is IFormattable f) return f.ToString(null, CultureInfo.InvariantCulture);
            if (v is IEngineeringObject e) { try { return e.GetAttribute("Name") as string ?? v.GetType().Name; } catch { return v.GetType().Name; } }
            if (v is IEnumerable list) return string.Join("; ", list.Cast<object>().Select(Show));
            return v.ToString();
        }

        static string Attr(IEngineeringObject o, string name)
        {
            try { string s = Show(o.GetAttribute(name)); return s.Length == 0 ? null : s; }
            catch (Exception) { return null; }
        }

        // A multilingual text as "en-US: text | de-DE: text"; just the text with one language.
        static string Text(object v)
        {
            var mt = v as MultilingualText;
            if (mt == null) return v == null ? "" : v.ToString();
            var items = mt.Items.Where(i => !string.IsNullOrEmpty(i.Text)).ToList();
            if (items.Count == 1) return items[0].Text;
            return string.Join(" | ", items.Select(i => i.Language.Culture.Name + ": " + i.Text));
        }

        static string Time(DateTime t) { return t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); }

        static string Get(Func<string> read)
        {
            try { return read() ?? ""; } catch (Exception) { return "?"; }
        }

        static void WriteCsv(string file, List<string[]> rows)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, XlsxText.Csv(rows), new UTF8Encoding(true));
        }
    }
}
