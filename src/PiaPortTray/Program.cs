using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace PiaPortTray
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool afterUpdate = args.Contains(SelfUpdate.UpdatedArg, StringComparer.OrdinalIgnoreCase);
            using (var mutex = new Mutex(false, @"Local\PiaPortTray-single-instance"))
            {
                // Started by the old copy after an update: give that copy a moment to close.
                bool mine;
                try { mine = mutex.WaitOne(afterUpdate ? 20000 : 0); }
                catch (AbandonedMutexException) { mine = true; }
                if (!mine)
                {
                    if (!afterUpdate)
                        MessageBox.Show("PIA Port Tray is already running. Look for its icon in the tray, next to the clock.",
                            "PIA Port Tray", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.ThreadException += (s, e) => Log.Write("Unexpected error: " + e.Exception);
                    AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("Unexpected error: " + e.ExceptionObject);
                    SelfUpdate.CleanUp();
                    Application.Run(new TrayApp(afterUpdate));
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }
}
