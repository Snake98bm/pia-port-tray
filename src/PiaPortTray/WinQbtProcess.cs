using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using PiaPortTray.Core;

namespace PiaPortTray
{
    /// <summary>qBittorrent was asked to close (or could not be asked) and is still open; nothing was force-closed.</summary>
    public sealed class QbtStillOpenException : Exception
    {
        public readonly bool Asked;
        public QbtStillOpenException(bool asked) : base("qBittorrent did not close.") { Asked = asked; }
    }

    public sealed class WinQbtProcess : IQbtProcess
    {
        readonly string _configuredPath;
        static string _lastSeenPath; // remembered so a restart still works after qBittorrent has gone
        static string _lastSeenOptions = ""; // the options it was started with (--profile=... and the like)

        /// <summary>The command line of a running program, as Windows knows it, or null.</summary>
        static string CommandLineOf(int pid)
        {
            try
            {
                using (var search = new System.Management.ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE ProcessId = " + pid))
                using (System.Management.ManagementObjectCollection found = search.Get())
                    foreach (System.Management.ManagementBaseObject o in found)
                        using (o) return o["CommandLine"] as string;
            }
            catch { /* not allowed to look, or WMI is not available */ }
            return null;
        }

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

        /// <summary>The automatic restart: asks qBittorrent to close, and force-closes it when it has not after 30 seconds.</summary>
        public void Restart(IQbtClient client) { Restart(client, true); }

        /// <summary>With force off qBittorrent is never force-closed: when it is still open after being asked
        /// (60 seconds), or cannot be asked, QbtStillOpenException is thrown and nothing else is done.</summary>
        public void Restart(IQbtClient client, bool force)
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
                    string line = CommandLineOf(ps[0].Id);
                    if (line != null) _lastSeenOptions = WinRules.OptionsToKeep(line);
                    bool asked = false;
                    if (client != null) { try { client.Shutdown(); asked = true; } catch { } }
                    if (!WaitAllExited(ps, asked ? (force ? 30000 : 60000) : 0))
                    {
                        if (!force) throw new QbtStillOpenException(asked);
                        foreach (Process p in ps) { try { if (!p.HasExited) p.Kill(); } catch { } }
                        WaitAllExited(ps, 10000);
                    }
                    Thread.Sleep(3000);
                }
                // Started with the options it had, so a special profile or configuration is kept.
                Process.Start(new ProcessStartInfo(path, _lastSeenOptions) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) });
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
