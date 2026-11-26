// The export folder's index.csv: one line per exported object. TiaPortalDiff reads
// this file, so the columns and their meaning must stay the same.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TiaPortalExport
{
    // One exported object, as listed in index.csv.
    class ExportEntry
    {
        public string Category = "";   // Block, PLC data type, Tag table, Hardware
        public string Plc = "";
        public string Folder = "";     // folder inside TIA, "/"-separated, "" = top level
        public string Name = "";
        public string Type = "";       // FB, FC, OB, GlobalDB, InstanceDB, UDT, ...
        public string Number = "";
        public string Language = "";   // SCL, LAD, FBD, STL, DB, ...
        public string Status = "";     // exported, partly exported, failed, protected
        public string XmlFile = "";    // relative to the export folder
        public string SourceFile = ""; // relative to the export folder
    }

    static class ExportIndex
    {
        public const string FileName = "index.csv";

        static readonly string[] Columns =
            { "Category", "PLC", "Folder", "Name", "Type", "Number", "Language", "Status", "XmlFile", "SourceFile" };

        public static void Write(string exportDir, IEnumerable<ExportEntry> entries)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(",", Columns));
            foreach (ExportEntry e in entries)
            {
                string[] fields = { e.Category, e.Plc, e.Folder, e.Name, e.Type, e.Number,
                                    e.Language, e.Status, e.XmlFile, e.SourceFile };
                sb.AppendLine(string.Join(",", fields.Select(Quote)));
            }
            File.WriteAllText(Path.Combine(exportDir, FileName), sb.ToString(), new UTF8Encoding(true));
        }

        static string Quote(string s)
        {
            return "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        }
    }

    static class Util
    {
        public static string Safe(string name)
        {
            char[] bad = Path.GetInvalidFileNameChars();
            return new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray());
        }

        public static string ShowFolder(string folder)
        {
            return folder.Length == 0 ? "(top level)" : folder;
        }

        public static string SubFolder(string parent, string name)
        {
            return parent.Length == 0 ? name : parent + "/" + name;
        }

        public static void TryDeleteDirectory(string dir)
        {
            try { Directory.Delete(dir, true); } catch { /* leave it in TEMP */ }
        }
    }
}
