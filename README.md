# TiaPortalExport

Exports Siemens TIA Portal V18 projects to plain files with TIA Portal Openness:
program blocks, PLC data types, tag tables and the hardware configuration. The files
can be kept in version control, reviewed, searched, or compared with
[TiaPortalDiff](https://github.com/jhoonas/TiaPortalDiff).

It can also write readable documentation of the project: Markdown files (one per block)
and one HTML document, with FBD and LAD networks shown as SCL-like text. Optionally it
exports WinCC Unified HMI devices too: screens, their items, tag connections, scripts and
faceplates, and which screens show which PLC data.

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
3. Tick **HMI** to export WinCC Unified HMI devices too (takes a few minutes more), and
   choose the documents to write: **Markdown files** and/or **One HTML document**. These
   choices are remembered.
4. Click **Export**. Starting TIA Portal in the background takes a minute or two; the window
   shows the elapsed time and a log of what is being exported.
5. When it's done, click **Open document** or **Open export folder**.

## Command line

```
TiaPortalExport.exe [--hmi] [--project-data] [--markdown] [--html] <project> <output folder> [<project> <output folder> ...]
TiaPortalExport.exe docs [--markdown] [--html] <export folder>
```

`--hmi` also exports WinCC Unified HMI devices (see below). `--project-data` also exports
technology objects, watch tables, OPC UA, hardware parameters and more (see Export layout).
`--markdown` and `--html` also write the documents into each output folder after the export.
`docs` writes them from an existing export folder without TIA Portal (in a few seconds);
without an option it writes both.

A project is an `.ap18` file or a `.zap18` archive. Archives are retrieved into
`%TEMP%\TiaPortalExport` and removed afterwards. Each output folder must be empty or not
exist yet. Several projects are exported with one TIA Portal instance, which saves
start-up time. A project must not be open in the TIA Portal user interface at the same
time. Starting TIA Portal without a user interface takes a minute or two.

Exit codes: `0` everything exported, `3` some objects failed to export (listed as `FAIL`
lines), `1` wrong arguments, `2` a project could not be opened or exported, or the
documents could not be written.

## Export layout

```
<out>\<PLC>\Blocks\<TIA folders>\Name.xml   + .scl / .awl / .db for SCL, STL and global DBs
<out>\<PLC>\Types\                          PLC data types (.xml + .udt)
<out>\<PLC>\Tags\                           tag tables (.xml)
<out>\<PLC>\Alarms\TextLists - *.csv        PLC text lists and their entries
<out>\<PLC>\Alarms\AlarmTexts.csv           PLC alarm instances (Program_Alarm ...)
<out>\ProjectTexts.csv                      every text of the project (see below)
<out>\Hardware.aml                          hardware configuration (AutomationML)
<out>\index.csv                             one line per exported object
```

With `--project-data` (in the window: "Also export: Project data"):

```
<out>\<PLC>\Technology objects\Name.xml     technology objects (PID_Compact, ...) with their parameters
<out>\<PLC>\Watch tables\<folders>\Name.csv watch and force tables, one row per entry
<out>\<PLC>\Snapshots\Name.xml              snapshot values of the data blocks that have them
<out>\<PLC>\OPC UA\Server.xml               address space of the CPU's OPC UA server
<out>\<PLC>\OPC UA\SIMATIC - Name.xml       OPC UA server interfaces (also "Interface - ", "Reference - ")
<out>\<PLC>\SystemConstants.csv             hardware identifiers and other system constants
<out>\<PLC>\Blocks.csv                      per block: modified and created dates, consistent, protected
<out>\Project.csv, ProjectHistory.csv       project properties, languages, products used, history
<out>\ProjectLibrary.csv                    project library types and their versions
<out>\HardwareParameters.csv                every parameter of each device, module and channel
```

Only `Blocks`, `Types` and `Tags` are listed in `index.csv`; the other files are extra.
`HardwareParameters.csv` has one row per value Openness shows (CPU settings such as cycle
time and clock memory, channel settings such as measuring ranges, GSD device parameters);
`Hardware.aml` has the modules and addresses but not these. Watch and force tables are read
entry by entry because TIA Portal refuses the XML export of a table it finds inconsistent.
`Blocks.csv` leaves out compile dates, which change with every compile. `Server.xml` is
written without its `LastModified`, which is the export time.

TIA Portal exports alarm texts, text lists and project texts only as Excel files, whose
bytes change with every export; they are kept as CSV (UTF-8, opens in Excel), so the same
project gives the same files. `ProjectTexts.csv` is TIA Portal's "Export project texts" in
the reference language and one other project language, sorted by the path of each text,
without TIA's internal ID column: alarm texts of FBs and of each instance, PLC and HMI text
lists, comments, HMI screen texts. Not exported by TIA Portal V18: the alarm class an FB
sets for its alarms, alarm numbers, and the value each entry of an HMI text list stands for.
These files are not in `index.csv`.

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

## HMI (--hmi)

For each WinCC Unified HMI device:

```
<out>\HMI\<HMI>\Screens\<screen groups>\<screen>.json   every screen with all its items
<out>\HMI\<HMI>\Tags\<groups>\<table>\<table>.hmi.yml   HMI tag tables, TIA Portal's own export
<out>\HMI\<HMI>\Tags.json, AlarmClasses.json, ...       the other HMI settings
<out>\HMI\ProjectLibrary.json                           types in the project library
```

TIA Portal V18 can export only the HMI tags of a Unified device as files. Everything else
is read through the Openness object model and written as JSON: every readable property,
tag connection (with its value mapping), event and script of every object. The HMI is
only read, and it is not listed in `index.csv`, so the export layout stays the same.

Limits of TIA Portal V18: global script modules and the content of faceplate types can't
be read, and some details make TIA Portal stop when they are read. The known ones are
skipped and marked `"$skipped"`; more can be listed in `HmiSkip.txt` next to
`TiaPortalExport.exe` (`TypeName.Member`, `*.Member`, `Collection/Member` or
`OuterType>TypeName.Member` for inside an object of that type, one per line).
If TIA Portal stops on a new one, the exporter starts it again, opens the project again,
skips that place (also marked `"$skipped"`, and listed at the end of the log) and goes on.
Unified Comfort Panels (MTP…) are WinCC Unified too and are exported. Classic HMI devices
(Comfort/Advanced panels with WinCC Comfort/Advanced) are not.

## Documents

```
<out>\Markdown\README.md                    overview: program structure, block lists, hardware
<out>\Markdown\<PLC>\Blocks\...\Name.md     one file per block, PLC data type and tag table,
                                            in the same folders as the XML
<out>\Markdown\diagrams\<PLC>\Name_NW3.svg  the diagram of each FBD network
<out>\Markdown\diagrams\<PLC>\Name_connections.svg, Name_users.svg, README_calls.svg: the charts
<out>\Documentation.html                    everything in one file; print to PDF from the browser
```

Each block page shows its folder, title and comment, which blocks it calls and is called
by, its interface (variables with start values) and its code:

- SCL blocks and SCL networks: the code as in TIA Portal.
- FBD and LAD networks: SCL-like statements that do the same as the network, with the
  network title and comment. For example, an S box behind an AND box becomes
  `IF #a AND #b THEN #x := TRUE; END_IF;`. The overview explains the notation.
- A network that the converter doesn't fully understand is not guessed: it is marked as
  not converted and listed in the overview.
- FBD networks also have a diagram, drawn from the export in the style of TIA Portal's FBD
  editor: boxes, operands at the pins, negations and branches. In the HTML document it is
  under "Diagram" below the text (open for networks that are not converted); a click
  switches between real size and page width. Every box, operand and connection of the
  network is in it, but the layout is not the one in TIA Portal.

Charts of the program:

- Call chart (overview): every block called from an OB, each once, OBs on the left, then
  what they call. Blocks of one folder with the same callers and callees are one box (a
  folder of valve FCs), blocks called from three or more places are lighter (libraries).
- Connections (each block page): who calls the block and what it calls (solid lines), and
  the data it shares with other blocks (dashed): which blocks write what it reads, and
  which read what it writes, through which DB or tag table. "Data used" at the end of the
  page lists the variables, read or written, with the other blocks that use them.
- Used in the program (each DB and tag table page): which blocks write and which read
  each variable.
- A block that no OB calls (directly or through other blocks) is marked "not called": its
  code does not run. The main block of an F-runtime group counts as called.

Read and write come from the code: in FBD/LAD an operand at a box input is read, at a box
output (or the operand of an =, S, R box) written; in SCL an operand before `:=` is written,
after `=>` in a call written. An FB's own variables count as the variables of each of its
instance DBs, so a block that reads `"Tank_FB_DB".Level` is connected to the FB that writes
`#Level`. Array elements count as the whole array.

Alarms and text lists (from the files above): a page of PLC alarms (the texts each FB
defines and each instance shows, associated values as `{#POSITION}`), a page of PLC text
lists, a page of HMI text lists, and an "Alarms" table on each FB and instance DB page.

With an HMI export, the documents also have one page per HMI screen: its faceplates with
their connections, values (HMI tag, PLC tag, read or write), buttons and events with their
scripts, dynamic properties, screen windows and texts. A page of HMI tags shows which
screens use each tag, and each data block page lists the HMI screens that show its data.

The documents are for reading. Changes are always made, compiled and checked in TIA Portal.

## Code

- `Program.cs`: command line
- `Exporter.cs`: all Siemens Openness calls for the PLC and hardware
- `HmiExporter.cs`: the HMI export (--hmi)
- `ExportIndex.cs`: `index.csv`
- `ProjectData.cs`: technology objects, watch tables, snapshots, OPC UA, system constants,
  block dates, project properties, library and hardware parameters
- `XlsxText.cs`: Excel files from TIA Portal to CSV
- `Docs\`: the documents. They are made from the export folder only, without the Siemens API.
  - `DocReader.cs` reads the export into the document model (`Model.cs`)
  - `FbdConverter.cs` turns FBD/LAD networks into SCL-like text, `SclText.cs` writes SCL networks
  - `FbdDiagram.cs` draws FBD networks as SVG diagrams
  - `DataUse.cs` finds what each block reads and writes; `ProgramDocs.cs` makes the call
    chart, the connections and the data tables; `GraphSvg.cs` lays out and draws the charts
  - `HmiReader.cs` reads the HMI export, `HmiDocs.cs` writes its pages
  - `TextsDocs.cs` reads the alarm texts and text lists and writes their pages
  - `DocContent.cs` decides what is shown; `MarkdownOut.cs` and `HtmlOut.cs` write it
- `Gui\`: the window (`TiaPortalExportGui.exe`), which runs `TiaPortalExport.exe` without a
  console and shows its output. It doesn't use the Siemens API itself.
- `TiaPortalExport.ico`: the program icon

Tested with TIA Portal V18 and an S7-1500 project.

## License and disclaimer

MIT License, see [LICENSE](LICENSE).

This is an independent project, not affiliated with or endorsed by Siemens. TIA Portal and
SIMATIC are trademarks of Siemens AG. Use at your own risk.
