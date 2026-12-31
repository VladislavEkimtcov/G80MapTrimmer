// G80 Map Trimmer for Windows: WPF on the .NET Framework 4.8 that Windows 10 and 11 carry, nothing to install. For developers and tests:
//   --fake-drives <dir>      every folder in it is a card; eject only pretends
//   --config-dir <dir>       settings and backups live here
//   --screenshot-tour <dir>  walk the window, save pictures, quit
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace G80Trim
{
    public static class Program
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string title);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        static Mutex single; static DateTime lastBox = DateTime.MinValue;

        [STAThread]
        public static int Main(string[] args)
        {
            string fake = null, config = null, tour = null;
            for (int i = 0; i + 1 < args.Length; i++) { if (args[i] == "--fake-drives") fake = args[++i]; else if (args[i] == "--config-dir") config = args[++i]; else if (args[i] == "--screenshot-tour") tour = args[++i]; }
            if (fake == null)      // two windows must not write one card
            {
                bool first; single = new Mutex(true, "Local\\G80MapTrimmer", out first);
                if (!first) { IntPtr h = FindWindowW(null, "G80 Map Trimmer"); if (h != IntPtr.Zero) { ShowWindow(h, 9); SetForegroundWindow(h); } return 0; }
            }
            string cfg = config ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "G80 Map Trimmer");
            Settings s = Settings.Load(cfg);
            if (config != null) s.BackupFolder = Path.Combine(cfg, "backups");
            Application app = new Application(); app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            app.DispatcherUnhandledException += delegate (object o, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
            {
                e.Handled = true;
                if (tour != null) { File.WriteAllText(Path.Combine(tour, "error.txt"), e.Exception.ToString()); app.Shutdown(1); return; }
                if ((DateTime.UtcNow - lastBox).TotalSeconds > 5) { lastBox = DateTime.UtcNow; MessageBox.Show("Something went wrong: " + e.Exception.Message, "G80 Map Trimmer"); }
            };
            Func<List<Drive>> list = Drives.List; Action<string> eject = Drives.Eject;
            if (fake != null) { list = delegate { return Drives.ListFake(fake); }; eject = delegate { }; }
            Model m = new Model(s, AutoUpdate.CurrentVersion, list, eject);
            MainWindow w = new MainWindow(m);
            AutoUpdate.StatusChanged += delegate { w.Dispatcher.BeginInvoke(new Action(delegate { Footer(w); })); };
            if (tour == null) AutoUpdate.Start(); else { Directory.CreateDirectory(tour); new Tour(w, tour).Run(); }
            Footer(w);
            app.Exit += delegate { AutoUpdate.ApplyPending(); };
            app.SessionEnding += delegate (object o, SessionEndingCancelEventArgs e) { if (m.Busy) e.Cancel = true; else AutoUpdate.ApplyPending(); };
            return app.Run(w);
        }
        static void Footer(MainWindow w) { string s = AutoUpdate.StatusText; w.SetFooter(s != null && s.StartsWith("Updating on restart") ? s : null); }
    }
}
