using System;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PiaPortTray
{
    /// <summary>"Start when I sign in to Windows": one value under the current user's Run key. No admin rights needed.</summary>
    public static class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "PiaPortTray";

        static string Command { get { return "\"" + Application.ExecutablePath + "\""; } }

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    string v = key == null ? null : key.GetValue(ValueName) as string;
                    return !string.IsNullOrEmpty(v);
                }
            }
            catch { return false; }
        }

        /// <summary>True when the saved entry points at another copy of the exe (the program was moved).</summary>
        public static bool PointsElsewhere()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    string v = key == null ? null : key.GetValue(ValueName) as string;
                    return !string.IsNullOrEmpty(v) && !string.Equals(v, Command, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }

        public static void Set(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
                else key.DeleteValue(ValueName, false);
            }
        }
    }
}
