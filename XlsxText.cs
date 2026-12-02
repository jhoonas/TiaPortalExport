// Turns the sheets of an .xlsx file into CSV files (UTF-8, comma-separated, quoted where
// needed). TIA Portal exports PLC alarm texts and text lists only as Excel files; an .xlsx is
// a zip whose bytes change with every export, so it is kept as CSV: readable, comparable,
// and still opens in Excel.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace TiaPortalExport
{
    static class XlsxText
    {
        // name of each sheet with its rows (cells in column order, empty cells as "")
        public static List<KeyValuePair<string, List<string[]>>> Read(string xlsx)
        {
            var result = new List<KeyValuePair<string, List<string[]>>>();
            using (ZipArchive zip = ZipFile.OpenRead(xlsx))
            {
                Func<string, XDocument> load = name =>
                {
                    ZipArchiveEntry e = zip.Entries.FirstOrDefault(x => string.Equals(x.FullName.TrimStart('/'), name, StringComparison.OrdinalIgnoreCase));
                    if (e == null) return null;
                    using (Stream s = e.Open()) return XDocument.Load(s);
                };
                var shared = new List<string>();
                XDocument sst = load("xl/sharedStrings.xml");
                if (sst != null)
                    foreach (XElement si in sst.Root.Elements().Where(x => x.Name.LocalName == "si"))
                        shared.Add(string.Concat(si.Descendants().Where(x => x.Name.LocalName == "t").Select(t => t.Value)));

                XDocument rels = load("xl/_rels/workbook.xml.rels");
                var targets = rels == null ? new Dictionary<string, string>() :
                    rels.Root.Elements().ToDictionary(r => (string)r.Attribute("Id") ?? "", r => (string)r.Attribute("Target") ?? "");
                XDocument workbook = load("xl/workbook.xml");
                if (workbook == null) throw new InvalidDataException(xlsx + " is not an Excel workbook.");
                foreach (XElement sheet in workbook.Descendants().Where(x => x.Name.LocalName == "sheet"))
                {
                    string id = sheet.Attributes().Where(a => a.Name.LocalName == "id").Select(a => a.Value).FirstOrDefault() ?? "";
                    string target;
                    if (!targets.TryGetValue(id, out target)) continue;
                    target = target.StartsWith("/", StringComparison.Ordinal) ? target.TrimStart('/') : "xl/" + target;
                    XDocument data = load(target);
                    if (data == null) continue;
                    result.Add(new KeyValuePair<string, List<string[]>>((string)sheet.Attribute("name") ?? "Sheet", Rows(data, shared)));
                }
            }
            return result;
        }

        static List<string[]> Rows(XDocument sheet, List<string> shared)
        {
            var rows = new List<string[]>();
            foreach (XElement row in sheet.Descendants().Where(x => x.Name.LocalName == "row"))
            {
                var cells = new SortedDictionary<int, string>();
                int next = 0;
                foreach (XElement c in row.Elements().Where(x => x.Name.LocalName == "c"))
                {
                    string r = (string)c.Attribute("r");
                    int col = r != null ? Column(r) : next;
                    next = col + 1;
                    string type = (string)c.Attribute("t") ?? "";
                    XElement v = c.Elements().FirstOrDefault(x => x.Name.LocalName == "v");
                    string value;
                    if (type == "s") { int i; value = v != null && int.TryParse(v.Value, out i) && i < shared.Count ? shared[i] : ""; }
                    else if (type == "inlineStr") value = string.Concat(c.Descendants().Where(x => x.Name.LocalName == "t").Select(t => t.Value));
                    else if (type == "b") value = v != null && v.Value == "1" ? "TRUE" : "FALSE";
                    else value = v != null ? v.Value : "";
                    cells[col] = value;
                }
                int width = cells.Count == 0 ? 0 : cells.Keys.Max() + 1;
                rows.Add(Enumerable.Range(0, width).Select(i => { string s; return cells.TryGetValue(i, out s) ? s : ""; }).ToArray());
            }
            while (rows.Count > 0 && rows[rows.Count - 1].All(string.IsNullOrEmpty)) rows.RemoveAt(rows.Count - 1);
            return rows;
        }

        // "C12" -> 2
        static int Column(string reference)
        {
            int col = 0;
            foreach (char ch in reference)
            {
                if (ch < 'A' || ch > 'Z') break;
                col = col * 26 + (ch - 'A' + 1);
            }
            return col - 1;
        }

        // Writes <stem>.csv for a workbook with one sheet, else "<stem> - <sheet>.csv" per sheet.
        // Returns the files written.
        public static List<string> ToCsv(string xlsx, string dir, string stem)
        {
            var files = new List<string>();
            var sheets = Read(xlsx);
            Directory.CreateDirectory(dir);
            foreach (var sheet in sheets)
            {
                string name = sheets.Count == 1 ? stem : stem + " - " + Util.Safe(sheet.Key);
                string path = Path.Combine(dir, name + ".csv");
                File.WriteAllText(path, Csv(sheet.Value), new UTF8Encoding(true));    // with BOM: Excel reads it as UTF-8
                files.Add(path);
            }
            return files;
        }

        public static string Csv(IEnumerable<string[]> rows)
        {
            var sb = new StringBuilder();
            foreach (string[] row in rows)
                sb.Append(string.Join(",", row.Select(Field))).Append("\r\n");
            return sb.ToString();
        }

        static string Field(string s)
        {
            s = (s ?? "").Replace("\r\n", "\n");
            return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        // Reads a CSV written by Csv (quoted fields may hold commas, quotes and line breaks).
        public static List<string[]> ReadCsv(string path)
        {
            string text = File.ReadAllText(path);
            var rows = new List<string[]>();
            var row = new List<string>();
            var field = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else if (c == '"') quoted = false;
                    else field.Append(c);
                }
                else if (c == '"') quoted = true;
                else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
                else if (c == '\r') { }
                else if (c == '\n') { row.Add(field.ToString()); field.Clear(); rows.Add(row.ToArray()); row.Clear(); }
                else field.Append(c);
            }
            if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row.ToArray()); }
            return rows;
        }
    }
}
