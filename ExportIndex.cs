// The export folder's index.csv: one line per exported object. TiaPortalDiff reads
// this file, so the columns and their meaning must stay the same.

using System;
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

        // Reads index.csv of an export folder (used to make documents from an export).
        public static List<ExportEntry> Read(string exportDir)
        {
            string path = Path.Combine(exportDir, FileName);
            if (!File.Exists(path))
                throw new FileNotFoundException("No " + FileName + " in " + exportDir + ". Is it a folder exported by TiaPortalExport?");
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            if (lines.Length == 0) throw new InvalidDataException(FileName + " is empty.");
            List<string> header = SplitCsv(lines[0]);
            Func<List<string>, string, string> field = (row, name) =>
            {
                int i = header.IndexOf(name);
                return i >= 0 && i < row.Count ? row[i] : "";
            };
            var entries = new List<ExportEntry>();
            foreach (string line in lines.Skip(1).Where(l => l.Length > 0))
            {
                List<string> row = SplitCsv(line);
                entries.Add(new ExportEntry
                {
                    Category = field(row, "Category"), Plc = field(row, "PLC"), Folder = field(row, "Folder"),
                    Name = field(row, "Name"), Type = field(row, "Type"), Number = field(row, "Number"),
                    Language = field(row, "Language"), Status = field(row, "Status"),
                    XmlFile = field(row, "XmlFile"), SourceFile = field(row, "SourceFile")
                });
            }
            return entries;
        }

        static List<string> SplitCsv(string line)
        {
            var fields = new List<string>();
            var sb = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quoted)
                {
                    if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else if (c == '"') quoted = false;
                    else sb.Append(c);
                }
                else if (c == '"') quoted = true;
                else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(c);
            }
            fields.Add(sb.ToString());
            return fields;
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

        // A TIA Portal that has just stopped can hold the files for a few seconds.
        public static void TryDeleteDirectory(string dir)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                    return;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                System.Threading.Thread.Sleep(3000);
            }
            Console.WriteLine("Could not remove the temporary copy " + dir);
        }
    }
}
