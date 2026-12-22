using System;
using System.Threading;
using System.Windows.Forms;

namespace PiaPortTray
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool first;
            using (var mutex = new Mutex(true, @"Local\PiaPortTray-single-instance", out first))
            {
                if (!first)
                {
                    MessageBox.Show("PIA Port Tray is already running. Look for its icon in the tray, next to the clock.",
                        "PIA Port Tray", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => Log.Write("Unexpected error: " + e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("Unexpected error: " + e.ExceptionObject);
                Application.Run(new TrayApp());
                GC.KeepAlive(mutex);
            }
        }
    }
}
