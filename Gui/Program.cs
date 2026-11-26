// TiaPortalExportGui: a window for TiaPortalExport.exe. Choose a TIA Portal project and a
// folder, click Export. The export itself is done by TiaPortalExport.exe, which this
// program runs without a console window and whose output it shows.
//
//   TiaPortalExportGui.exe              open the window
//   TiaPortalExportGui.exe <project>    open it with the project already chosen
//                                       (also what happens when a project is dropped on the icon)

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TiaPortalExport.Gui
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch (EntryPointNotFoundException) { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // An unexpected error shows a plain message instead of the .NET crash dialog.
            Application.ThreadException += (s, e) =>
                MessageBox.Show("Something went wrong:\n\n" + e.Exception.Message,
                                "TIA Portal Export", MessageBoxButtons.OK, MessageBoxIcon.Error);

            string project = args.Length == 1 && IsProjectFile(args[0]) ? Path.GetFullPath(args[0]) : null;
            Application.Run(new ExportWindow(project));
            return 0;
        }

        public static bool IsProjectFile(string path)
        {
            string ext;
            try { ext = Path.GetExtension(path.Trim().Trim('"')).ToLowerInvariant(); }
            catch (ArgumentException) { return false; }
            return ext == ".ap18" || ext == ".zap18";
        }

        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();
    }
}
