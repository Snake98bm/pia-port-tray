using System;
using System.Collections.Generic;
using System.Text;

namespace PiaPortTray.Core
{
    /// <summary>Small decisions about Windows things, kept free of Windows calls so they can be tested anywhere.</summary>
    public static class WinRules
    {
        /// <summary>Task Manager's Startup tab keeps its on/off switch as a small binary value
        /// (Explorer\StartupApproved\Run). An odd first byte means the entry was switched off there.</summary>
        public static bool StartupSwitchedOff(byte[] approved)
        {
            return approved != null && approved.Length > 0 && (approved[0] & 1) == 1;
        }

        /// <summary>The program path inside a Run-key value such as "C:\dir\app.exe" --flag.</summary>
        public static string PathInRunValue(string value)
        {
            List<string> t = Tokens(value);
            return t.Count == 0 ? null : t[0].Trim('"');
        }

        /// <summary>From a running program's command line: the options to give it again when it is restarted.
        /// The program itself (first part) is dropped, and so is anything that is not an option, such as a
        /// torrent file or magnet link it was opened with, which must not be added a second time.</summary>
        public static string OptionsToKeep(string commandLine)
        {
            List<string> t = Tokens(commandLine);
            var sb = new StringBuilder();
            for (int i = 1; i < t.Count; i++)
            {
                if (!t[i].TrimStart('"').StartsWith("-", StringComparison.Ordinal)) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(t[i]);
            }
            return sb.ToString();
        }

        /// <summary>Splits at spaces that are outside double quotes. Each part keeps its quotes.</summary>
        static List<string> Tokens(string s)
        {
            var list = new List<string>();
            if (s == null) return list;
            var cur = new StringBuilder();
            bool quoted = false;
            foreach (char c in s)
            {
                if (c == '"') quoted = !quoted;
                if (!quoted && char.IsWhiteSpace(c))
                {
                    if (cur.Length > 0) { list.Add(cur.ToString()); cur.Length = 0; }
                    continue;
                }
                cur.Append(c);
            }
            if (cur.Length > 0) list.Add(cur.ToString());
            return list;
        }

        /// <summary>Which of the network adapters that are up is PIA's. Its own names win: the WireGuard adapter is
        /// called "wgpia...", the OpenVPN one says "Private Internet Access". An adapter that only says "WireGuard"
        /// is taken when it is the only one of its kind; with several such tunnels and none of them PIA's by name
        /// the answer is -1, because guessing could pick another VPN.</summary>
        public static int PickVpnAdapter(IList<string> names, IList<string> descriptions)
        {
            int generic = -1, generics = 0;
            for (int i = 0; i < names.Count; i++)
                if ((names[i] ?? "").StartsWith("wgpia", StringComparison.OrdinalIgnoreCase)) return i;
            for (int i = 0; i < names.Count; i++)
            {
                string d = descriptions[i] ?? "";
                if (d.IndexOf("Private Internet", StringComparison.OrdinalIgnoreCase) >= 0) return i;
                if (d.StartsWith("WireGuard", StringComparison.OrdinalIgnoreCase)) { generics++; if (generic < 0) generic = i; }
            }
            return generics == 1 ? generic : -1;
        }
    }
}
