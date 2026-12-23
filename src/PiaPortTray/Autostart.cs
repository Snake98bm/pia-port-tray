using System;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;
using PiaPortTray.Core;

namespace PiaPortTray
{
    /// <summary>"Start when I sign in to Windows": one value under the current user's Run key. No admin rights needed.
    /// Task Manager's Startup tab can switch that entry off without removing it; that switch is honoured here.</summary>
    public static class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        const string ValueName = "PiaPortTray";

        static string Command { get { return "\"" + Application.ExecutablePath + "\""; } }

        static string Saved()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                return key == null ? null : key.GetValue(ValueName) as string;
        }

        static bool SwitchedOffInTaskManager()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ApprovedKey, false))
                return WinRules.StartupSwitchedOff(key == null ? null : key.GetValue(ValueName) as byte[]);
        }

        /// <summary>True when Windows will really start the program at sign-in: the entry is there and Task Manager has not switched it off.</summary>
        public static bool IsEnabled()
        {
            try { return !string.IsNullOrEmpty(Saved()) && !SwitchedOffInTaskManager(); }
            catch { return false; }
        }

        /// <summary>True when the entry names a program file that is no longer there, so the program was moved.
        /// An entry for another copy that still exists is left alone: starting a second copy must not take it over.</summary>
        public static bool PointsAtMissingFile()
        {
            try
            {
                string v = Saved();
                if (string.IsNullOrEmpty(v) || string.Equals(v, Command, StringComparison.OrdinalIgnoreCase)) return false;
                string path = WinRules.PathInRunValue(v);
                return string.IsNullOrEmpty(path) || !File.Exists(path);
            }
            catch { return false; }
        }

        /// <summary>Points the existing entry at this copy. Task Manager's on/off switch is not touched.</summary>
        public static void Repoint()
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                key.SetValue(ValueName, Command, RegistryValueKind.String);
        }

        /// <summary>The user's own choice. Switching on also clears an "off" set in Task Manager, or the tick would do nothing.</summary>
        public static void Set(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
                else key.DeleteValue(ValueName, false);
            }
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                    if (key != null) key.DeleteValue(ValueName, false);
            }
            catch { /* the entry itself is set; Task Manager's switch could not be cleared */ }
        }
    }
}
