// The window: choose a project and a folder, then export. The export runs in
// TiaPortalExport.exe (next to this program) without a console window; its output
// lines are shown in the log and drive the status line.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Media;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TiaPortalExport.Gui
{
    sealed class ExportWindow : Form
    {
        const string ExporterExe = "TiaPortalExport.exe";

        readonly TextBox projectBox = new TextBox();
        readonly TextBox folderBox = new TextBox();
        readonly Label targetLabel = new Label();
        readonly Button exportButton = new Button();
        readonly ProgressBar progress = new ProgressBar();
        readonly Label statusLabel = new Label();
        readonly TextBox logBox = new TextBox();
        readonly Button openButton = new Button();
        readonly Button openDocButton = new Button();
        readonly CheckBox hmiBox = new CheckBox();
        readonly CheckBox dataBox = new CheckBox();
        readonly CheckBox markdownBox = new CheckBox();
        readonly CheckBox htmlBox = new CheckBox();
        readonly Button browseProjectButton = new Button();
        readonly Button browseFolderButton = new Button();
        readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer();

        readonly Settings settings = Settings.Load();
        string exportDir;     // folder of the running or last export
        string phase = "";
        string lastError;     // last "ERROR:" line from the exporter
        int failLines;        // "FAIL" lines from the exporter
        DateTime started;
        bool running;

        public ExportWindow(string project)
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = SystemFonts.MessageBoxFont;
            Text = "TIA Portal Export";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (ArgumentException) { }
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(800, 590);
            MinimumSize = new Size(600, 490);

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 3 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            // Project
            grid.Controls.Add(FieldLabel("TIA Portal project"), 0, 0);
            projectBox.Dock = DockStyle.Fill;
            grid.Controls.Add(projectBox, 1, 0);
            SetupButton(browseProjectButton, "Browse…", BrowseProject);
            grid.Controls.Add(browseProjectButton, 2, 0);

            // Output folder
            grid.Controls.Add(FieldLabel("Save exports in"), 0, 1);
            folderBox.Dock = DockStyle.Fill;
            grid.Controls.Add(folderBox, 1, 1);
            SetupButton(browseFolderButton, "Browse…", BrowseFolder);
            grid.Controls.Add(browseFolderButton, 2, 1);

            // Where the export goes, and what happens to the project
            targetLabel.AutoSize = true;
            targetLabel.ForeColor = SystemColors.GrayText;
            targetLabel.Margin = new Padding(3, 2, 3, 2);
            grid.Controls.Add(targetLabel, 1, 2);
            grid.SetColumnSpan(targetLabel, 2);
            var note = new Label
            {
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(3, 2, 3, 10),
                Text = "The project is opened in the background and closed without saving, so it is not changed.\n" +
                       "Close it in TIA Portal first. Starting TIA Portal takes 1–2 minutes."
            };
            grid.Controls.Add(note, 1, 3);
            grid.SetColumnSpan(note, 2);

            // Optional parts that take longer: HMI devices (WinCC Unified) and the other project data
            grid.Controls.Add(FieldLabel("Also export"), 0, 4);
            var extras = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0) };
            hmiBox.Text = "HMI (WinCC Unified screens, tags and scripts; takes a few minutes more)";
            dataBox.Text = "Project data (technology objects, watch tables, OPC UA, hardware parameters, library)";
            foreach (CheckBox box in new[] { hmiBox, dataBox })
            {
                box.AutoSize = true;
                box.Margin = new Padding(3, 5, 18, 3);
            }
            hmiBox.Checked = settings.Hmi;
            dataBox.Checked = settings.ProjectData;
            hmiBox.CheckedChanged += (s, e) => { settings.Hmi = hmiBox.Checked; settings.Save(); };
            dataBox.CheckedChanged += (s, e) => { settings.ProjectData = dataBox.Checked; settings.Save(); };
            extras.Controls.AddRange(new Control[] { hmiBox, dataBox });
            grid.Controls.Add(extras, 1, 4);
            grid.SetColumnSpan(extras, 2);

            // Readable documents made from the export
            grid.Controls.Add(FieldLabel("Also write"), 0, 5);
            var docs = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 0, 0, 8) };
            markdownBox.Text = "Markdown files (one per block, for reading and AI tools)";
            htmlBox.Text = "One HTML document (open in a browser, print to PDF)";
            foreach (CheckBox box in new[] { markdownBox, htmlBox })
            {
                box.AutoSize = true;
                box.Margin = new Padding(3, 5, 18, 3);
            }
            markdownBox.Checked = settings.Markdown;
            htmlBox.Checked = settings.Html;
            markdownBox.CheckedChanged += (s, e) => { settings.Markdown = markdownBox.Checked; settings.Save(); };
            htmlBox.CheckedChanged += (s, e) => { settings.Html = htmlBox.Checked; settings.Save(); };
            docs.Controls.AddRange(new Control[] { markdownBox, htmlBox });
            grid.Controls.Add(docs, 1, 5);
            grid.SetColumnSpan(docs, 2);

            // Export button, progress and status
            var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            SetupButton(exportButton, "Export", StartExport);
            exportButton.Font = new Font(Font, FontStyle.Bold);
            exportButton.MinimumSize = new Size(110, 32);
            progress.Style = ProgressBarStyle.Marquee;
            progress.MarqueeAnimationSpeed = 30;
            progress.Size = new Size(140, 18);
            progress.Margin = new Padding(12, 9, 6, 3);
            progress.Visible = false;
            statusLabel.AutoSize = true;
            statusLabel.Margin = new Padding(6, 9, 3, 3);
            actions.Controls.AddRange(new Control[] { exportButton, progress, statusLabel });
            grid.Controls.Add(actions, 0, 6);
            grid.SetColumnSpan(actions, 3);

            // Log
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Both;
            logBox.WordWrap = false;
            logBox.Dock = DockStyle.Fill;
            logBox.BackColor = SystemColors.Window;
            logBox.Font = new Font("Consolas", Font.SizeInPoints);
            logBox.Margin = new Padding(3, 8, 3, 8);
            grid.Controls.Add(logBox, 0, 7);
            grid.SetColumnSpan(logBox, 3);

            // Bottom buttons
            var bottom = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0) };
            var closeButton = new Button();
            SetupButton(closeButton, "Close", Close);
            SetupButton(openButton, "Open export folder", OpenExportFolder);
            SetupButton(openDocButton, "Open document", OpenDocument);
            openButton.Enabled = false;
            openDocButton.Enabled = false;
            bottom.Controls.AddRange(new Control[] { closeButton, openButton, openDocButton });
            grid.Controls.Add(bottom, 0, 8);
            grid.SetColumnSpan(bottom, 3);

            for (int i = 0; i < 9; i++)
                grid.RowStyles.Add(i == 7 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            Controls.Add(grid);

            projectBox.Text = project ?? "";
            folderBox.Text = settings.OutputFolder.Length > 0 ? settings.OutputFolder : Settings.DefaultOutputFolder;
            projectBox.TextChanged += (s, e) => UpdateTarget();
            folderBox.TextChanged += (s, e) => UpdateTarget();

            // A project file can be dropped anywhere on the window.
            foreach (Control c in new Control[] { this }.Concat(AllControls(this)))
            {
                c.AllowDrop = true;
                c.DragEnter += (s, e) => e.Effect = DroppedProject(e) != null && !running ? DragDropEffects.Copy : DragDropEffects.None;
                c.DragDrop += (s, e) => { string p = DroppedProject(e); if (p != null && !running) projectBox.Text = p; };
            }

            clock.Interval = 1000;
            clock.Tick += (s, e) => ShowStatus();
            AcceptButton = exportButton;
            Log("Choose a project (.ap18, or a .zap18 archive) and click Export.");
            Log("You can also drop a project file on this window or on the program icon.");
            UpdateTarget();
            ResumeLayout(true);
        }

        static IEnumerable<Control> AllControls(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                yield return c;
                foreach (Control child in AllControls(c)) yield return child;
            }
        }

        static Label FieldLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 9, 6) };
        }

        static void SetupButton(Button button, string text, Action onClick)
        {
            button.Text = text;
            button.AutoSize = true;
            button.MinimumSize = new Size(90, 28);
            button.Padding = new Padding(8, 0, 8, 0);
            button.Click += (s, e) => onClick();
        }

        // ------------------------------------------------------------- choosing

        void BrowseProject()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "Choose the TIA Portal project to export";
                dialog.Filter = "TIA Portal V18 project or archive (*.ap18;*.zap18)|*.ap18;*.zap18";
                string start = File.Exists(projectBox.Text) ? Path.GetDirectoryName(projectBox.Text)
                             : Directory.Exists(settings.ProjectFolder) ? settings.ProjectFolder
                             : Settings.DefaultProjectFolder;
                if (Directory.Exists(start)) dialog.InitialDirectory = start;
                if (dialog.ShowDialog(this) == DialogResult.OK) projectBox.Text = dialog.FileName;
            }
        }

        void BrowseFolder()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Choose the folder to save exports in. Each export gets its own subfolder.";
                dialog.ShowNewFolderButton = true;
                if (Directory.Exists(folderBox.Text)) dialog.SelectedPath = folderBox.Text;
                if (dialog.ShowDialog(this) == DialogResult.OK) folderBox.Text = dialog.SelectedPath;
            }
        }

        static string DroppedProject(DragEventArgs e)
        {
            var files = e.Data == null ? null : e.Data.GetData(DataFormats.FileDrop) as string[];
            return files != null && files.Length == 1 && Program.IsProjectFile(files[0]) ? files[0] : null;
        }

        // Each export goes into <folder>\<project name>_<date>_<time>.
        string NewExportDir()
        {
            string project = projectBox.Text.Trim().Trim('"');
            string folder = folderBox.Text.Trim().Trim('"');
            if (project.Length == 0 || folder.Length == 0) return null;
            try
            {
                string name = SafeName(Path.GetFileNameWithoutExtension(project)) + "_" +
                              DateTime.Now.ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture);
                string root = Path.GetFullPath(folder);
                string dir = Path.Combine(root, name);
                for (int n = 2; Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any(); n++)
                    dir = Path.Combine(root, name + "_" + n);
                return dir;
            }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (IOException) { return null; }
        }

        static string SafeName(string name)
        {
            char[] bad = Path.GetInvalidFileNameChars();
            return new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray());
        }

        void UpdateTarget()
        {
            if (running) return;
            string dir = NewExportDir();
            targetLabel.Text = dir == null ? " " : "Export goes to: " + dir;
        }

        // ------------------------------------------------------------- exporting

        void StartExport()
        {
            if (running) return;
            string project = projectBox.Text.Trim().Trim('"');
            if (!Program.IsProjectFile(project) || !File.Exists(project))
            {
                Warn("Choose a TIA Portal project (.ap18) or project archive (.zap18) first.");
                return;
            }
            string dir = NewExportDir();
            if (dir == null)
            {
                Warn("Choose a valid folder to save the export in.");
                return;
            }
            string exporter = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ExporterExe);
            if (!File.Exists(exporter))
            {
                Warn(ExporterExe + " was not found next to this program:\n" + AppDomain.CurrentDomain.BaseDirectory +
                     "\n\nBuild the TiaPortalExport project, which builds both programs into the same folder.");
                return;
            }

            project = Path.GetFullPath(project);
            string options = (hmiBox.Checked ? "--hmi " : "") + (dataBox.Checked ? "--project-data " : "") + (markdownBox.Checked ? "--markdown " : "") + (htmlBox.Checked ? "--html " : "");
            var info = new ProcessStartInfo(exporter, options + Quote(project) + " " + Quote(dir))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = ConsoleEncoding(),
                StandardErrorEncoding = ConsoleEncoding(),
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
            };

            exportDir = dir;
            settings.ProjectFolder = Path.GetDirectoryName(project);
            settings.OutputFolder = Path.GetDirectoryName(dir);
            settings.Save();

            running = true;
            lastError = null;
            failLines = 0;
            SetInputsEnabled(false);
            openButton.Enabled = false;
            openDocButton.Enabled = false;
            logBox.Clear();
            targetLabel.Text = "Export goes to: " + dir;
            statusLabel.ForeColor = SystemColors.ControlText;
            progress.Visible = true;
            started = DateTime.Now;
            phase = "Starting TIA Portal";
            ShowStatus();
            clock.Start();

            var process = new Process { StartInfo = info };
            var streamsClosed = new CountdownEvent(2);      // output and error both at their end
            process.OutputDataReceived += (s, e) => { if (e.Data != null) Post(() => OnExportLine(e.Data)); else streamsClosed.Signal(); };
            process.ErrorDataReceived += (s, e) => { if (e.Data != null) Post(() => OnExportLine(e.Data)); else streamsClosed.Signal(); };

            try
            {
                process.Start();
            }
            catch (Exception ex)
            {
                Finished(-1, "Could not start " + ExporterExe + ": " + ex.Message);
                return;
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            // Wait in the background until the exporter has ended. Then wait a few seconds at most
            // for its last output lines: a helper that TIA Portal started and that keeps running can
            // hold the output open, and the export must not look unfinished because of that.
            var waiter = new Thread(() =>
            {
                while (!process.WaitForExit(1000)) { }
                streamsClosed.Wait(TimeSpan.FromSeconds(5));
                int code = process.ExitCode;
                process.Dispose();
                Post(() => Finished(code, null));
            });
            waiter.IsBackground = true;
            waiter.Start();
        }

        // The exporter gets its own hidden console and writes in that console's code page,
        // which is the system's OEM code page (e.g. 437 or 850). CultureInfo can't tell:
        // newer regional formats such as English (Finland) have no code page and report 1.
        static Encoding ConsoleEncoding()
        {
            try { return Encoding.GetEncoding((int)GetOEMCP()); }
            catch (ArgumentException) { return Encoding.Default; }
            catch (NotSupportedException) { return Encoding.Default; }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern uint GetOEMCP();

        void Post(Action action)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(action); }
            catch (InvalidOperationException) { /* window is closing */ }
        }

        void OnExportLine(string line)
        {
            Log(line);
            string t = line.Trim();
            if (t.StartsWith("Retrieving archive", StringComparison.Ordinal)) phase = "Unpacking the archive";
            else if (t.StartsWith("Opening ", StringComparison.Ordinal)) phase = "Opening the project";
            else if (t.StartsWith("Blocks: ", StringComparison.Ordinal)) phase = "Exporting blocks";
            else if (t.StartsWith("Exporting hardware", StringComparison.Ordinal)) phase = "Exporting the hardware configuration";
            else if (t.StartsWith("HMI '", StringComparison.Ordinal)) phase = "Exporting the HMI";
            else if (t.StartsWith("Making documents", StringComparison.Ordinal)) phase = "Writing documents";
            else if (t.StartsWith("FAIL ", StringComparison.Ordinal)) failLines++;
            else if (t.StartsWith("ERROR: ", StringComparison.Ordinal)) lastError = t.Substring(7);
            ShowStatus();
        }

        // Exit codes of TiaPortalExport.exe: 0 all exported, 3 some objects failed,
        // 1 wrong arguments, 2 a project could not be opened or exported.
        void Finished(int exitCode, string startError)
        {
            running = false;
            clock.Stop();
            progress.Visible = false;
            SetInputsEnabled(true);
            string time = Elapsed();

            if (exitCode == 0 || exitCode == 3)
            {
                int objects = CountExported(exportDir);
                statusLabel.ForeColor = exitCode == 0 ? Color.ForestGreen : Color.DarkOrange;
                statusLabel.Text = "Done in " + time + ": " + objects + " objects exported" +
                                   (exitCode == 0 ? ", no failures." : ", " + failLines + " failed (see FAIL lines).");
                Log("");
                Log("Saved in " + exportDir);
                SystemSounds.Asterisk.Play();
            }
            else
            {
                string message = startError ?? lastError ?? (ExporterExe + " stopped with exit code " + exitCode + ".");
                if (startError != null) Log("ERROR: " + startError);
                bool docsOnly = lastError != null && lastError.StartsWith("The export worked", StringComparison.Ordinal);
                statusLabel.ForeColor = Color.Firebrick;
                statusLabel.Text = docsOnly ? "Exported in " + time + ", but the documents failed." : "Export failed after " + time + ".";
                SystemSounds.Hand.Play();
                MessageBox.Show(this,
                    docsOnly ? message
                             : "The export failed:\n\n" + message + "\n\nIf the project is open in TIA Portal, close it there and try again.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            openButton.Enabled = exportDir != null && Directory.Exists(exportDir);
            openDocButton.Enabled = File.Exists(DocumentPath());
            UpdateTarget();
        }

        // Written by TiaPortalExport.exe --html into the export folder.
        string DocumentPath()
        {
            return exportDir == null ? "" : Path.Combine(exportDir, "Documentation.html");
        }

        void OpenDocument()
        {
            string path = DocumentPath();
            if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }

        static int CountExported(string dir)
        {
            try
            {
                return File.ReadAllLines(Path.Combine(dir, "index.csv"))
                           .Skip(1).Count(l => l.Contains("\"exported\"") || l.Contains("\"partly exported\""));
            }
            catch (IOException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
        }

        void ShowStatus()
        {
            if (running) statusLabel.Text = phase + "…  " + Elapsed();
        }

        string Elapsed()
        {
            TimeSpan t = DateTime.Now - started;
            return ((int)t.TotalMinutes).ToString(CultureInfo.InvariantCulture) + ":" +
                   t.Seconds.ToString("00", CultureInfo.InvariantCulture);
        }

        void SetInputsEnabled(bool enabled)
        {
            projectBox.ReadOnly = folderBox.ReadOnly = !enabled;
            browseProjectButton.Enabled = browseFolderButton.Enabled = exportButton.Enabled = enabled;
            markdownBox.Enabled = htmlBox.Enabled = hmiBox.Enabled = dataBox.Enabled = enabled;
        }

        void OpenExportFolder()
        {
            if (exportDir != null && Directory.Exists(exportDir))
                Process.Start("explorer.exe", Quote(exportDir));
        }

        void Log(string line)
        {
            logBox.AppendText(line + Environment.NewLine);
        }

        void Warn(string message)
        {
            MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Paths can't contain quotes, but a trailing backslash would escape the closing one.
        static string Quote(string path)
        {
            return "\"" + path.TrimEnd('\\') + "\"";
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (running && e.CloseReason == CloseReason.UserClosing)
            {
                MessageBox.Show(this,
                    "The export is still running. Please wait until it has finished, so TIA Portal can close the project properly.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }
    }

    // The window's remembered folders and options, in %APPDATA%\TiaPortalExport\settings.ini.
    sealed class Settings
    {
        public string ProjectFolder = "";
        public string OutputFolder = "";
        public bool Markdown = true;
        public bool Html = true;
        public bool Hmi = false;
        public bool ProjectData = false;

        static readonly string Documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        public static readonly string DefaultProjectFolder = Path.Combine(Documents, "Automation"); // TIA Portal's default
        public static readonly string DefaultOutputFolder = Path.Combine(Documents, "TiaPortalExport");

        static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TiaPortalExport", "settings.ini"); }
        }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                foreach (string l in File.ReadAllLines(FilePath))
                {
                    int i = l.IndexOf('=');
                    if (i < 0) continue;
                    string key = l.Substring(0, i).Trim(), value = l.Substring(i + 1).Trim();
                    if (key == "ProjectFolder") s.ProjectFolder = value;
                    else if (key == "OutputFolder") s.OutputFolder = value;
                    else if (key == "Markdown") s.Markdown = value != "0";
                    else if (key == "Html") s.Html = value != "0";
                    else if (key == "Hmi") s.Hmi = value == "1";
                    else if (key == "ProjectData") s.ProjectData = value == "1";
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, new[]
                {
                    "ProjectFolder=" + ProjectFolder, "OutputFolder=" + OutputFolder,
                    "Markdown=" + (Markdown ? "1" : "0"), "Html=" + (Html ? "1" : "0"), "Hmi=" + (Hmi ? "1" : "0"), "ProjectData=" + (ProjectData ? "1" : "0")
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
