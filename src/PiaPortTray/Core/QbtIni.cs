using System;
using System.Globalization;

namespace PiaPortTray.Core
{
    /// <summary>What qBittorrent's own settings file (qBittorrent.ini, [Preferences] section) says about its Web UI.
    /// On Windows qBittorrent keeps its settings in that file, not in the registry.</summary>
    public sealed class QbtIni
    {
        public int? Port;        // WebUI\Port
        public bool? Https;      // WebUI\HTTPS\Enabled
        public string Address;   // WebUI\Address ("*" or empty = every address)
        public bool? Enabled;    // WebUI\Enabled
        public string ApiKey;    // WebUI\APIKey (qBittorrent 5.2+, "qbt_" + 28 characters), null when none or malformed

        public static bool LooksLikeApiKey(string key)
        {
            if (key == null || key.Length != 32 || !key.StartsWith("qbt_", StringComparison.Ordinal)) return false;
            foreach (char c in key) if (!(c == '_' || (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))) return false;
            return true;
        }

        /// <summary>The address when the Web UI is tied to one address, else null.</summary>
        public string SpecificAddress
        {
            get
            {
                string a = (Address ?? "").Trim();
                return a.Length == 0 || a == "*" || a == "0.0.0.0" || a == "::" ? null : a;
            }
        }

        public static QbtIni Parse(string text)
        {
            var r = new QbtIni();
            bool inPrefs = false;
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("[")) { inPrefs = line.Equals("[Preferences]", StringComparison.OrdinalIgnoreCase); continue; }
                if (!inPrefs) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim().Trim('"');
                if (key.Equals(@"WebUI\Port", StringComparison.OrdinalIgnoreCase))
                {
                    int p;
                    if (int.TryParse(val, NumberStyles.None, CultureInfo.InvariantCulture, out p) && p >= 1 && p <= 65535) r.Port = p;
                }
                else if (key.Equals(@"WebUI\HTTPS\Enabled", StringComparison.OrdinalIgnoreCase)) r.Https = val.Equals("true", StringComparison.OrdinalIgnoreCase);
                else if (key.Equals(@"WebUI\Enabled", StringComparison.OrdinalIgnoreCase)) r.Enabled = val.Equals("true", StringComparison.OrdinalIgnoreCase);
                else if (key.Equals(@"WebUI\Address", StringComparison.OrdinalIgnoreCase)) r.Address = val;
                else if (key.Equals(@"WebUI\APIKey", StringComparison.OrdinalIgnoreCase)) r.ApiKey = LooksLikeApiKey(val) ? val : null;
            }
            return r;
        }
    }
}
