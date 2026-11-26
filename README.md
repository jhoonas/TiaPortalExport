# TiaPortalExport

Exports Siemens TIA Portal V18 projects to plain files with TIA Portal Openness:
program blocks, PLC data types, tag tables and the hardware configuration. The files
can be kept in version control, reviewed, searched, or compared with
[TiaPortalDiff](https://github.com/jhoonas/TiaPortalDiff).

TiaPortalExport only reads projects: it opens them without the TIA Portal user interface,
exports them and always closes them without saving. It never goes online and never
downloads to a PLC.

## Requirements

- Windows, TIA Portal V18 with Openness installed
- The user is a member of the local group "Siemens TIA Openness"
- .NET SDK (the tool targets .NET Framework 4.8, x64, as Openness V18 requires)

## Build

```
dotnet build -c Release
```

This builds two programs into `bin\Release\net48\`: `TiaPortalExportGui.exe` (the window)
and `TiaPortalExport.exe` (the command-line exporter, which the window uses). Keep them in
the same folder. `Siemens.Engineering.dll` is referenced from
the TIA Portal install folder and loaded from there at run time; it is not included in this
repository. If TIA Portal is not installed in `C:\Program Files\Siemens\Automation\Portal V18`,
change the `HintPath` in `TiaPortalExport.csproj` and `ApiDir` in `Program.cs`.

The first time a new program connects to TIA Portal through Openness, TIA Portal may ask
you to allow access.

## Using the window

Start `TiaPortalExportGui.exe` (pin it to the taskbar or make a desktop shortcut):

1. Choose the project (`.ap18`) or project archive (`.zap18`) with **Browse…**, or drop the
   file on the window or on the program icon.
2. Choose where to save exports. Each export goes into its own subfolder named
   `<project>_<date>_<time>`, so nothing is overwritten. The folders are remembered.
3. Click **Export**. Starting TIA Portal in the background takes a minute or two; the window
   shows the elapsed time and a log of what is being exported.
4. When it's done, click **Open export folder**.

## Command line

```
TiaPortalExport.exe <project> <output folder> [<project> <output folder> ...]
```

A project is an `.ap18` file or a `.zap18` archive. Archives are retrieved into
`%TEMP%\TiaPortalExport` and removed afterwards. Each output folder must be empty or not
exist yet. Several projects are exported with one TIA Portal instance, which saves
start-up time. A project must not be open in the TIA Portal user interface at the same
time. Starting TIA Portal without a user interface takes a minute or two.

Exit codes: `0` everything exported, `3` some objects failed to export (listed as `FAIL`
lines), `1` wrong arguments, `2` a project could not be opened or exported.

## Export layout

```
<out>\<PLC>\Blocks\<TIA folders>\Name.xml   + .scl / .awl / .db for SCL, STL and global DBs
<out>\<PLC>\Types\                          PLC data types (.xml + .udt)
<out>\<PLC>\Tags\                           tag tables (.xml)
<out>\Hardware.aml                          hardware configuration (AutomationML)
<out>\index.csv                             one line per exported object
```

- Blocks and PLC data types are exported as SimaticML XML. SCL and STL blocks, global DBs
  and PLC data types are also generated as source text. LAD, FBD and GRAPH blocks and
  instance DBs are XML only.
- Folders follow the program block, data type and tag table folders in TIA Portal.
  Characters that aren't allowed in file names are replaced with `_`.
- Know-how protected blocks are listed in `index.csv` with status `protected` but not
  exported.

`index.csv` (UTF-8, every field quoted) has these columns:

| Column | Meaning |
|---|---|
| Category | `Block`, `PLC data type`, `Tag table` or `Hardware` |
| PLC | PLC name |
| Folder | folder inside TIA Portal, `/`-separated, empty for the top level |
| Name | object name |
| Type | e.g. `FB`, `FC`, `OB`, `GlobalDB`, `InstanceDB`, `UDT` |
| Number | block number |
| Language | e.g. `SCL`, `LAD`, `FBD`, `STL`, `DB` |
| Status | `exported`, `partly exported`, `failed` or `protected` |
| XmlFile | exported XML, relative to the output folder |
| SourceFile | generated source text, relative to the output folder |

## Code

- `Program.cs`: command line
- `Exporter.cs`: all Siemens Openness calls
- `ExportIndex.cs`: `index.csv`
- `Gui\`: the window (`TiaPortalExportGui.exe`), which runs `TiaPortalExport.exe` without a
  console and shows its output. It doesn't use the Siemens API itself.
- `TiaPortalExport.ico`: the program icon

Tested with TIA Portal V18 and an S7-1500 project.

## License and disclaimer

MIT License, see [LICENSE](LICENSE).

This is an independent project, not affiliated with or endorsed by Siemens. TIA Portal and
SIMATIC are trademarks of Siemens AG. Use at your own risk.
