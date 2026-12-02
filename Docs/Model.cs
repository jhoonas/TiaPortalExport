// The document model: everything the Markdown files and the HTML document show. It is
// read from an export folder (index.csv, the XML files, the SCL sources and Hardware.aml),
// so both outputs always show the same content.

using System;
using System.Collections.Generic;

namespace TiaPortalExport.Docs
{
    class DocProject
    {
        public string Name;                 // from Hardware.aml, else the export folder name
        public string ExportDir;
        public string ExportedAt;           // "2026-11-26 08:32 UTC", from the XML files
        public string TiaVersion;
        public readonly List<DocPlc> Plcs = new List<DocPlc>();
        public HwProject Hardware;          // null without Hardware.aml
        public List<DocHmi> Hmis = new List<DocHmi>();   // exported with --hmi
        public DocItem HmiTextListPage;     // from ProjectTexts.csv
    }

    class DocPlc
    {
        public string Name;
        public readonly List<DocItem> Blocks = new List<DocItem>();
        public readonly List<DocItem> Types = new List<DocItem>();
        public readonly List<DocItem> TagTables = new List<DocItem>();
        public DocItem TextListPage, AlarmPage;     // from <PLC>\Alarms and ProjectTexts.csv

        public IEnumerable<DocItem> All()
        {
            foreach (DocItem i in Blocks) yield return i;
            foreach (DocItem i in Types) yield return i;
            foreach (DocItem i in TagTables) yield return i;
        }
    }

    // A block, PLC data type or tag table.
    class DocItem
    {
        public ExportEntry Entry;
        public string Title, Comment, Author, Family, Version;
        public string InstanceOf;           // instance DB: the FB
        public List<string> Interface;      // SCL-like declarations
        public List<string> Code;           // SCL block: the code between BEGIN and END_...
        public List<DocNetwork> Networks;   // LAD/FBD/SCL networks
        public List<TagRow> Tags;           // tag table
        public List<TagRow> Constants;      // tag table: user constants
        public readonly SortedSet<string> Calls = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly SortedSet<string> CalledBy = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly SortedSet<string> Instances = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        public string Problem;              // the XML could not be read
        public string DocPath;              // the .md, relative to the Markdown folder, "/"-separated
        public string Anchor;               // id in the HTML document
        public HmiScreen Screen;            // HMI screen page
        public List<PlcTextList> TextLists;         // text list page
        public List<PlcAlarmText> Alarms;           // FB or instance DB: its alarm texts
        public List<HmiTextList> HmiTextLists;      // HMI text list page
        public string PresetPath;                   // Markdown path of a page that is not an exported object
        public readonly List<DocItem> HmiScreens = new List<DocItem>();   // block: HMI screens that use its data

        // Data use (DataUse.cs): what the block's own code reads and writes, by variable path
        // ("\"Tank_DB\".Level.Max", "#Motor.Running"); top-level interface
        // members with their section (Input, Output, InOut, Static, Temp, Constant, Return);
        // and the global instance DB of each FB call.
        public readonly Dictionary<string, DataAccess> Data = new Dictionary<string, DataAccess>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> Sections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<KeyValuePair<string, string>> CallInstances = new List<KeyValuePair<string, string>>();
        public readonly List<string> CallOrder = new List<string>();   // callees in the order of the code, with repeats
        internal readonly List<string[]> PendingParams = new List<string[]>();   // while reading: { path, callee, parameter }

        public string Name { get { return Entry.Name; } }

        public bool IsBlock { get { return Entry.Category == "Block"; } }

        // "FB 3721", "Global DB 12", "PLC data type", "Tag table"
        public string Kind
        {
            get
            {
                switch (Entry.Type)
                {
                    case "GlobalDB": return "Global DB";
                    case "InstanceDB": return "Instance DB";
                    case "ArrayDB": return "Array DB";
                    case "UDT": return "PLC data type";
                    default: return Entry.Type;
                }
            }
        }

        public string Heading
        {
            get
            {
                if (Entry.Category == "HMI tags") return "HMI tags of " + Entry.Plc;
                if (Entry.Category == "Text lists") return "PLC text lists of " + Entry.Plc;
                if (Entry.Category == "Alarms") return "PLC alarms of " + Entry.Plc;
                if (Entry.Category == "HMI text lists") return "HMI text lists";
                if (!IsBlock) return Kind + " \"" + Name + "\"";
                return Kind + (Entry.Number.Length > 0 && Entry.Number != "?" ? " " + Entry.Number : "") + " \"" + Name + "\"";
            }
        }
    }

    class DocNetwork
    {
        public int Number;
        public string Title, Comment, Language;
        public List<string> Code = new List<string>();
        public string Problem;              // not converted, and why
        public bool OrderNote;
        public string OrderDetail;
        public bool Empty;
        public FbdDrawing Diagram;          // FBD networks: the picture
        public string DiagramProblem;       // the picture could not be made, and why
    }

    class TagRow
    {
        public string Name, DataType, Address, Value, Comment, Flags;
    }

    class HwProject
    {
        public string Name;
        public readonly List<string> Subnets = new List<string>();
        public readonly List<HwDevice> Devices = new List<HwDevice>();
    }

    class HwDevice
    {
        public string Name, Type;
        public readonly List<string> Network = new List<string>();     // "plc-1 192.168.0.10"
        public readonly List<HwModule> Modules = new List<HwModule>();
    }

    class HwModule
    {
        public string Slot, Name, Type, OrderNumber, Firmware, Addresses;
    }
}
