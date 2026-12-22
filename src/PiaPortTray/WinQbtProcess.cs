using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using PiaPortTray.Core;

namespace PiaPortTray
{
    public sealed class WinQbtProcess : IQbtProcess
    {
        readonly string _configuredPath;
        static string _lastSeenPath; // remembered so a restart still works after qBittorrent has gone

        public WinQbtProcess(string configuredExePath) { _configuredPath = (configuredExePath ?? "").Trim(); }

        static Process[] Find() { return Process.GetProcessesByName("qbittorrent"); }

        public bool IsRunning()
        {
            Process[] ps = Find();
            try { RememberPath(ps); return ps.Length > 0; }
            finally { foreach (Process p in ps) p.Dispose(); }
        }

        public TimeSpan? Uptime()
        {
            Process[] ps = Find();
            try
            {
                RememberPath(ps);
                if (ps.Length == 0) return null;
                try { return DateTime.Now - ps[0].StartTime; } catch { return null; }
            }
            finally { foreach (Process p in ps) p.Dispose(); }
        }

        static void RememberPath(Process[] ps)
        {
            foreach (Process p in ps)
            {
                try { _lastSeenPath = p.MainModule.FileName; return; }
                catch { /* not allowed to look (qBittorrent runs as admin or another user) */ }
            }
        }

        /// <summary>Where qBittorrent is installed: the running copy first, then what its installer wrote in the registry,
        /// then the usual folder. Null when none of them is there.</summary>
        public static string FindExe()
        {
            Process[] ps = Find();
            try { RememberPath(ps); }
            finally { foreach (Process p in ps) p.Dispose(); }
            if (!string.IsNullOrEmpty(_lastSeenPath) && File.Exists(_lastSeenPath)) return _lastSeenPath;

            string[] keys = { @"SOFTWARE\qBittorrent", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\qBittorrent" };
            foreach (Microsoft.Win32.RegistryHive hive in new[] { Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryHive.CurrentUser })
                foreach (Microsoft.Win32.RegistryView view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
                    foreach (string keyName in keys)
                    {
                        try
                        {
                            using (var root = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view))
                            using (var key = root.OpenSubKey(keyName, false))
                            {
                                string dir = key == null ? null : key.GetValue("InstallLocation") as string;
                                if (string.IsNullOrWhiteSpace(dir)) continue;
                                string exe = Path.Combine(dir.Trim().Trim('"'), "qbittorrent.exe");
                                if (File.Exists(exe)) return exe;
                            }
                        }
                        catch { }
                    }

            foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                string def = Path.Combine(Environment.GetFolderPath(f), "qBittorrent", "qbittorrent.exe");
                if (File.Exists(def)) return def;
            }
            return null;
        }

        string ExePath()
        {
            if (_configuredPath.Length > 0 && File.Exists(_configuredPath)) return _configuredPath;
            return FindExe();
        }

        public void Restart(IQbtClient client)
        {
            Process[] ps = Find();
            try
            {
                RememberPath(ps);
                string path = ExePath();
                if (path == null)
                    throw new InvalidOperationException("Cannot restart qBittorrent: its program file was not found. Set the path in Settings.");

                if (ps.Length > 0)
                {
                    // Ask qBittorrent to close by itself first, so it saves its torrent state.
                    if (client != null) { try { client.Shutdown(); } catch { } }
                    if (!WaitAllExited(ps, client != null ? 30000 : 0))
                    {
                        foreach (Process p in ps) { try { if (!p.HasExited) p.Kill(); } catch { } }
                        WaitAllExited(ps, 10000);
                    }
                    Thread.Sleep(3000);
                }
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) });
            }
            finally { foreach (Process p in ps) p.Dispose(); }
        }

        static bool WaitAllExited(Process[] ps, int ms)
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(ms);
            while (true)
            {
                bool all = true;
                foreach (Process p in ps) { try { if (!p.HasExited) all = false; } catch { } }
                if (all) return true;
                if (DateTime.UtcNow >= until) return false;
                Thread.Sleep(250);
            }
        }
    }
}
