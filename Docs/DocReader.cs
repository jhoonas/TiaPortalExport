// Reads an export folder (index.csv and the files it lists) into the document model.
// Uses only .NET, no Siemens assemblies, so documents can be made without TIA Portal.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace TiaPortalExport.Docs
{
    static class DocReader
    {
        public static DocProject Read(string exportDir)
        {
            var project = new DocProject
            {
                ExportDir = exportDir,
                Name = Path.GetFileName(exportDir.TrimEnd('\\', '/'))
            };
            foreach (ExportEntry e in ExportIndex.Read(exportDir))
            {
                if (e.Category == "Hardware")
                {
                    if (e.XmlFile.Length > 0)
                    {
                        try { project.Hardware = HardwareReader.Read(Path.Combine(exportDir, e.XmlFile)); }
                        catch (Exception ex) when (ex is IOException || ex is XmlException || ex is UnauthorizedAccessException)
                        {
                            Console.WriteLine("WARNING: hardware configuration not read: " + ex.Message);
                        }
                    }
                    continue;
                }

                DocPlc plc = project.Plcs.FirstOrDefault(p => p.Name == e.Plc);
                if (plc == null) project.Plcs.Add(plc = new DocPlc { Name = e.Plc });
                var item = new DocItem { Entry = e };
                try
                {
                    switch (e.Category)
                    {
                        case "Block": ReadBlock(project, item); plc.Blocks.Add(item); break;
                        case "PLC data type": ReadType(project, item); plc.Types.Add(item); break;
                        case "Tag table": ReadTagTable(project, item); plc.TagTables.Add(item); break;
                        default: continue;
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is XmlException || ex is UnauthorizedAccessException || ex is InvalidDataException)
                {
                    item.Problem = ex.Message;
                }
            }
            if (project.Hardware != null && !string.IsNullOrEmpty(project.Hardware.Name)) project.Name = project.Hardware.Name;
            try { project.Hmis = HmiReader.Read(exportDir); }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is InvalidOperationException || ex is UnauthorizedAccessException)
            {
                Console.WriteLine("WARNING: the HMI export could not be read: " + ex.Message);
            }
            LinkCalls(project);
            foreach (DocPlc plc in project.Plcs) DataUse.ResolveParams(plc);
            LinkHmi(project);
            TextsDocs.Read(project);
            AssignPaths(project);
            return project;
        }

        // A block whose data an HMI screen shows or writes: "Tank_DB.Level.Max" -> Tank_DB.
        static void LinkHmi(DocProject project)
        {
            foreach (DocItem screen in project.Hmis.SelectMany(h => h.Screens))
            {
                foreach (string plcTag in screen.Screen.PlcTags)
                {
                    DocItem block = PlcBlockOf(project, plcTag);
                    if (block != null && !block.HmiScreens.Contains(screen)) block.HmiScreens.Add(screen);
                }
            }
        }

        // The data block of a PLC tag ("Tank_DB.Level.Max") or an absolute address ("%DB800.DBX0.0").
        public static DocItem PlcBlockOf(DocProject project, string plcData)
        {
            if (string.IsNullOrEmpty(plcData)) return null;
            string first = plcData.Split('.', '[')[0].Trim('"');
            var blocks = project.Plcs.SelectMany(p => p.Blocks);
            if (first.StartsWith("%DB", StringComparison.Ordinal))
                return blocks.FirstOrDefault(b => b.Entry.Number == first.Substring(3) && b.Entry.Type.EndsWith("DB", StringComparison.Ordinal));
            return blocks.FirstOrDefault(b => string.Equals(b.Name, first, StringComparison.OrdinalIgnoreCase));
        }

        // ------------------------------------------------------------------ blocks

        static XElement LoadMain(DocProject project, DocItem item)
        {
            if (item.Entry.XmlFile.Length == 0) return null;
            XDocument doc = XDocument.Load(Path.Combine(project.ExportDir, item.Entry.XmlFile));
            XElement root = doc.Root;
            if (project.ExportedAt == null)
            {
                XElement info = Scl.Child(root, "DocumentInfo");
                DateTime created;
                string text = (string)Scl.Child(info, "Created");
                if (text != null && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out created))
                    project.ExportedAt = created.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC";
                XElement products = Scl.Child(info, "InstalledProducts");
                if (products != null)
                    project.TiaVersion = products.Elements()
                        .Where(p => (string)Scl.Child(p, "DisplayName") == "Totally Integrated Automation Portal")
                        .Select(p => (string)Scl.Child(p, "DisplayVersion")).FirstOrDefault();
            }
            XElement main = root.Elements().FirstOrDefault(x => x.Name.LocalName.StartsWith("SW.", StringComparison.Ordinal));
            if (main == null) throw new InvalidDataException("No TIA object in " + item.Entry.XmlFile);
            return main;
        }

        static void ReadBlock(DocProject project, DocItem item)
        {
            XElement block = LoadMain(project, item);
            if (block == null) return;      // know-how protected or not exported
            XElement attrs = Scl.Child(block, "AttributeList");
            item.Author = Text(attrs, "HeaderAuthor");
            item.Family = Text(attrs, "HeaderFamily");
            item.Version = Text(attrs, "HeaderVersion");
            item.InstanceOf = Text(attrs, "InstanceOfName");
            XElement itf = Scl.Child(attrs, "Interface");
            if (itf != null) item.Interface = InterfaceText.Lines(itf);

            XElement objects = Scl.Child(block, "ObjectList");
            item.Title = Multilingual(objects, "Title");
            item.Comment = Multilingual(objects, "Comment");

            var units = objects == null ? new List<XElement>()
                : objects.Elements().Where(x => x.Name.LocalName == "SW.Blocks.CompileUnit").ToList();
            if (units.Count > 0) item.Networks = units.Select((u, i) => ReadNetwork(u, i + 1)).ToList();

            if (item.Entry.Language == "SCL" && item.Entry.SourceFile.Length > 0)
                item.Code = SclBody(Path.Combine(project.ExportDir, item.Entry.SourceFile));

            foreach (XElement call in block.Descendants().Where(x => x.Name.LocalName == "CallInfo"))
            {
                string name = (string)call.Attribute("Name");
                XElement inst = Scl.Child(call, "Instance");
                if (name == null && (string)call.Attribute("BlockType") == "FC")
                {
                    // An FC called in SCL: the block name is stored like an operand.
                    XElement comp = inst == null ? null : Scl.Child(inst, "Component");
                    name = comp == null ? null : (string)comp.Attribute("Name");
                    inst = null;
                }
                if (name == null) continue;
                item.Calls.Add(name);
                item.CallOrder.Add(name);
                if (inst != null && (string)inst.Attribute("Scope") == "GlobalVariable")
                {
                    XElement comp = Scl.Child(inst, "Component");
                    if (comp != null) item.CallInstances.Add(new KeyValuePair<string, string>(name, (string)comp.Attribute("Name")));
                }
            }
            DataUse.Collect(block, item);
        }

        static DocNetwork ReadNetwork(XElement unit, int number)
        {
            var net = new DocNetwork { Number = number };
            XElement attrs = Scl.Child(unit, "AttributeList");
            net.Language = Text(attrs, "ProgrammingLanguage");
            XElement objects = Scl.Child(unit, "ObjectList");
            net.Title = Multilingual(objects, "Title");
            net.Comment = Multilingual(objects, "Comment");

            XElement source = Scl.Child(attrs, "NetworkSource");
            XElement content = source == null ? null : source.Elements().FirstOrDefault();
            if (content == null) { net.Empty = true; return net; }
            switch (content.Name.LocalName)
            {
                case "FlgNet":
                    NetworkCode code = FbdConverter.Convert(content);
                    net.Code = code.Lines;
                    net.Problem = code.Problem;
                    net.OrderNote = code.OrderNote;
                    net.OrderDetail = code.OrderDetail;
                    net.Empty = code.Problem == null && code.Lines.Count == 0;
                    if (!net.Empty && (net.Language == "FBD" || net.Language == "F_FBD"))
                    {
                        try { net.Diagram = FbdDiagram.Draw(content); }
                        catch (Exception ex) { net.DiagramProblem = ex.GetType().Name + ": " + ex.Message; }
                    }
                    break;
                case "StructuredText":
                    try { net.Code = SclText.Lines(content); net.Empty = net.Code.Count == 0; }
                    catch (NotConvertible ex) { net.Problem = ex.Message; }
                    break;
                default:
                    net.Problem = "networks in " + content.Name.LocalName + " are not converted";
                    break;
            }
            return net;
        }

        // The code part of a TIA SCL source: between BEGIN and END_FUNCTION(_BLOCK) or
        // END_ORGANIZATION_BLOCK, one tab level less, tabs as 4 spaces.
        static List<string> SclBody(string path)
        {
            if (!File.Exists(path)) return null;
            string[] lines = File.ReadAllLines(path);
            int begin = Array.FindIndex(lines, l => l.Trim() == "BEGIN");
            int end = Array.FindLastIndex(lines, l => Regex.IsMatch(l.Trim(), "^END_(FUNCTION_BLOCK|FUNCTION|ORGANIZATION_BLOCK)$"));
            if (begin < 0 || end <= begin) return null;
            var body = lines.Skip(begin + 1).Take(end - begin - 1).ToList();
            if (body.Where(l => l.Trim().Length > 0).All(l => l.StartsWith("\t", StringComparison.Ordinal)))
                body = body.Select(l => l.Length > 0 ? l.Substring(1) : l).ToList();
            body = body.Select(l => Detab(l).TrimEnd()).ToList();
            while (body.Count > 0 && body[0].Length == 0) body.RemoveAt(0);
            while (body.Count > 0 && body[body.Count - 1].Length == 0) body.RemoveAt(body.Count - 1);
            return body;
        }

        static string Detab(string line)
        {
            if (line.IndexOf('\t') < 0) return line;
            var sb = new System.Text.StringBuilder();
            foreach (char c in line)
            {
                if (c == '\t') sb.Append(' ', 4 - sb.Length % 4);
                else sb.Append(c);
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ types and tags

        static void ReadType(DocProject project, DocItem item)
        {
            XElement type = LoadMain(project, item);
            if (type == null) return;
            XElement attrs = Scl.Child(type, "AttributeList");
            XElement itf = Scl.Child(attrs, "Interface");
            if (itf != null) item.Interface = InterfaceText.Lines(itf);
            XElement objects = Scl.Child(type, "ObjectList");
            item.Title = Multilingual(objects, "Title");
            item.Comment = Multilingual(objects, "Comment");
        }

        static void ReadTagTable(DocProject project, DocItem item)
        {
            XElement table = LoadMain(project, item);
            if (table == null) return;
            item.Tags = new List<TagRow>();
            item.Constants = new List<TagRow>();
            XElement objects = Scl.Child(table, "ObjectList");
            if (objects == null) return;
            foreach (XElement o in objects.Elements())
            {
                XElement attrs = Scl.Child(o, "AttributeList");
                var row = new TagRow
                {
                    Name = Text(attrs, "Name"),
                    DataType = Text(attrs, "DataTypeName"),
                    Comment = Multilingual(Scl.Child(o, "ObjectList"), "Comment")
                };
                if (o.Name.LocalName == "SW.Tags.PlcTag")
                {
                    row.Address = Text(attrs, "LogicalAddress");
                    row.Flags = HmiFlags(attrs);
                    item.Tags.Add(row);
                }
                else if (o.Name.LocalName == "SW.Tags.PlcUserConstant")
                {
                    row.Value = Text(attrs, "Value");
                    item.Constants.Add(row);
                }
            }
        }

        // Same wording as the interface text: only what differs from "accessible, visible, writable".
        static string HmiFlags(XElement attrs)
        {
            Func<string, bool> no = name => Text(attrs, name) == "false";
            var flags = new List<string>();
            if (no("ExternalAccessible")) flags.Add("no HMI");
            else
            {
                if (no("ExternalWritable")) flags.Add("HMI read-only");
                if (no("ExternalVisible")) flags.Add("hidden in HMI");
            }
            return string.Join(", ", flags);
        }

        // ------------------------------------------------------------------ helpers

        static string Text(XElement attrs, string name)
        {
            XElement e = Scl.Child(attrs, name);
            if (e == null) return null;
            string s = e.Value.Trim();
            return s.Length > 0 ? s : null;
        }

        // The first non-empty language of a <MultilingualText CompositionName="...">.
        static string Multilingual(XElement objects, string composition)
        {
            if (objects == null) return null;
            XElement text = objects.Elements().FirstOrDefault(x => x.Name.LocalName == "MultilingualText" &&
                                                                   (string)x.Attribute("CompositionName") == composition);
            if (text == null) return null;
            foreach (XElement item in text.Descendants().Where(x => x.Name.LocalName == "MultilingualTextItem"))
            {
                string s = Text(Scl.Child(item, "AttributeList"), "Text");
                if (s != null) return s.Replace("\r\n", "\n").Replace('\r', '\n');
            }
            return null;
        }

        static void LinkCalls(DocProject project)
        {
            foreach (DocPlc plc in project.Plcs)
            {
                var byName = new Dictionary<string, DocItem>(StringComparer.OrdinalIgnoreCase);
                foreach (DocItem b in plc.Blocks) byName[b.Name] = b;
                foreach (DocItem b in plc.Blocks)
                {
                    foreach (string callee in b.Calls)
                    {
                        DocItem target;
                        if (byName.TryGetValue(callee, out target)) target.CalledBy.Add(b.Name);
                    }
                    DocItem fb;
                    if (b.InstanceOf != null && byName.TryGetValue(b.InstanceOf, out fb)) fb.Instances.Add(b.Name);
                }
            }
        }

        // Markdown files mirror the XML export: PLC1/Blocks/<TIA folders>/Name.md, HMI/<HMI>/Screens/...
        static void AssignPaths(DocProject project)
        {
            var anchors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var groups = project.Plcs.Select(p => new { Name = p.Name, Items = p.All().Concat(new[] { p.TextListPage, p.AlarmPage }.Where(x => x != null)) })
                .Concat(new[] { project.HmiTextListPage }.Where(x => x != null).Select(x => new { Name = "HMI", Items = (IEnumerable<DocItem>)new[] { x } }))
                .Concat(project.Hmis.Select(h => new { Name = h.Name, Items = h.Screens.Concat(new[] { h.TagPage }) }));
            foreach (var plc in groups)
            {
                // The folder of an item that was not exported (know-how protected, failed): the
                // folder of an exported item in the same TIA folder. TIA folder names can contain
                // "/" ("MFC / MFM"), so the Folder column can't simply be split.
                var dirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (DocItem item in plc.Items.Where(i => i.Entry.XmlFile.Length > 0))
                    dirs[item.Entry.Category + "|" + item.Entry.Folder] = Path.GetDirectoryName(item.Entry.XmlFile).Replace('\\', '/');
                foreach (DocItem item in plc.Items)
                {
                    string rel, dir;
                    if (item.PresetPath != null)
                        rel = item.PresetPath;
                    else if (item.Entry.XmlFile.Length > 0)
                        rel = Path.ChangeExtension(item.Entry.XmlFile, ".md").Replace('\\', '/');
                    else if (dirs.TryGetValue(item.Entry.Category + "|" + item.Entry.Folder, out dir))
                        rel = dir + "/" + Util.Safe(item.Name) + ".md";
                    else
                    {
                        string area = item.Entry.Category == "Block" ? "Blocks" : item.Entry.Category == "Tag table" ? "Tags" : "Types";
                        var parts = new List<string> { Util.Safe(plc.Name), area };
                        // "/" between folders has no spaces around it; " / " belongs to a folder name
                        if (item.Entry.Folder.Length > 0)
                            parts.AddRange(Regex.Split(item.Entry.Folder, "(?<! )/(?! )").Select(f => Util.Safe(f).Trim().TrimEnd('.')));
                        parts.Add(Util.Safe(item.Name) + ".md");
                        rel = string.Join("/", parts);
                    }
                    item.DocPath = rel;

                    string anchor = Regex.Replace(plc.Name + "-" + item.Entry.Type + "-" + item.Name, "[^A-Za-z0-9_.-]+", "-");
                    string unique = anchor;
                    for (int n = 2; !anchors.Add(unique); n++) unique = anchor + "-" + n;
                    item.Anchor = unique;
                }
            }
        }
    }

    // A summary of Hardware.aml: devices, their modules, I/O addresses and network addresses.
    static class HardwareReader
    {
        public static HwProject Read(string amlPath)
        {
            XDocument doc = XDocument.Load(amlPath);
            XElement hierarchy = doc.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "InstanceHierarchy");
            var hw = new HwProject();
            if (hierarchy == null) return hw;
            XElement projectElement = Elements(hierarchy).FirstOrDefault();
            if (projectElement == null) return hw;
            hw.Name = (string)projectElement.Attribute("Name");
            Walk(hw, projectElement);
            return hw;
        }

        static IEnumerable<XElement> Elements(XElement e)
        {
            return e.Elements().Where(c => c.Name.LocalName == "InternalElement");
        }

        static string Attr(XElement e, string name)
        {
            XElement a = e.Elements().FirstOrDefault(c => c.Name.LocalName == "Attribute" && (string)c.Attribute("Name") == name);
            XElement v = a == null ? null : a.Elements().FirstOrDefault(c => c.Name.LocalName == "Value");
            return v == null ? null : v.Value.Trim();
        }

        static bool IsDevice(XElement e)
        {
            string type = Attr(e, "TypeIdentifier") ?? "";
            return type.StartsWith("System:Device", StringComparison.Ordinal) ||
                   (type.StartsWith("GSD:", StringComparison.Ordinal) && type.EndsWith("/D", StringComparison.Ordinal));
        }

        static bool IsRack(XElement e)
        {
            string type = Attr(e, "TypeIdentifier") ?? "";
            return type.StartsWith("System:Rack", StringComparison.Ordinal) || Regex.IsMatch(type, "^GSD:.*/R/");
        }

        static void Walk(HwProject hw, XElement e)
        {
            foreach (XElement c in Elements(e))
            {
                if (IsDevice(c)) hw.Devices.Add(ReadDevice(c));
                else if (!Elements(c).Any()) hw.Subnets.Add((string)c.Attribute("Name"));   // e.g. "PN/IE_1"
                else Walk(hw, c);       // a device folder, e.g. "Ungrouped devices"
            }
        }

        static HwDevice ReadDevice(XElement d)
        {
            var dev = new HwDevice { Name = (string)d.Attribute("Name") };
            foreach (XElement rack in Elements(d).Where(IsRack))
            {
                foreach (XElement m in Elements(rack))
                {
                    var module = new HwModule
                    {
                        Slot = Attr(m, "PositionNumber"),
                        Name = (string)m.Attribute("Name"),
                        Type = Attr(m, "TypeName"),
                        Firmware = Attr(m, "FirmwareVersion"),
                        Addresses = Addresses(m)
                    };
                    string id = Attr(m, "TypeIdentifier") ?? "";
                    if (id.StartsWith("OrderNumber:", StringComparison.Ordinal)) module.OrderNumber = id.Substring(12);
                    dev.Modules.Add(module);
                    if (dev.Type == null && module.Type != null) dev.Type = module.Type;
                }
            }
            foreach (XElement node in d.Descendants().Where(x => x.Name.LocalName == "InternalElement" && Attr(x, "NetworkAddress") != null))
            {
                string pn = Attr(node, "ProfinetDeviceName");
                dev.Network.Add((pn != null ? pn + " " : "") + Attr(node, "NetworkAddress"));
            }
            return dev;
        }

        // "I 170..177, Q 4" from the Address attributes of a module and its built-in parts.
        static string Addresses(XElement module)
        {
            var list = new List<string>();
            foreach (XElement holder in new[] { module }.Concat(module.Descendants().Where(x => x.Name.LocalName == "InternalElement")))
            {
                XElement address = holder.Elements().FirstOrDefault(c => c.Name.LocalName == "Attribute" && (string)c.Attribute("Name") == "Address");
                if (address == null) continue;
                foreach (XElement range in address.Elements().Where(c => c.Name.LocalName == "Attribute"))
                {
                    int start, bits;
                    if (!int.TryParse(Attr(range, "StartAddress"), out start) || !int.TryParse(Attr(range, "Length"), out bits)) continue;
                    string io = Attr(range, "IoType");
                    string area = io == "Input" ? "I" : io == "Output" ? "Q" : io ?? "?";
                    int bytes = Math.Max(1, (bits + 7) / 8);
                    list.Add(area + " " + start + (bytes > 1 ? ".." + (start + bytes - 1) : ""));
                }
            }
            return string.Join(", ", list);
        }
    }
}
