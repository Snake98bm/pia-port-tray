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
        public string CertPath;  // WebUI\HTTPS\CertificatePath, the certificate file qBittorrent serves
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

        /// <summary>qBittorrent 5.x keeps these in a [WebUI] section ("Port=802"); older versions kept them in
        /// [Preferences] as "WebUI\Port=802". Both are read, and the [WebUI] section wins when a value is in both.</summary>
        public static QbtIni Parse(string text)
        {
            var r = new QbtIni();
            var fromNew = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string section = "";
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("[", StringComparison.Ordinal))
                {
                    section = line.Trim('[', ']').Trim();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim().Trim('"');

                bool isNew = section.Equals("WebUI", StringComparison.OrdinalIgnoreCase);
                string name;
                if (isNew) name = key;
                else if (section.Equals("Preferences", StringComparison.OrdinalIgnoreCase) && key.StartsWith(@"WebUI\", StringComparison.OrdinalIgnoreCase)) name = key.Substring(6);
                else continue;
                if (!isNew && fromNew.Contains(name)) continue;
                if (isNew) fromNew.Add(name);

                if (name.Equals("Port", StringComparison.OrdinalIgnoreCase))
                {
                    int p;
                    r.Port = int.TryParse(val, NumberStyles.None, CultureInfo.InvariantCulture, out p) && p >= 1 && p <= 65535 ? (int?)p : null;
                }
                else if (name.Equals(@"HTTPS\Enabled", StringComparison.OrdinalIgnoreCase)) r.Https = val.Equals("true", StringComparison.OrdinalIgnoreCase);
                else if (name.Equals("Enabled", StringComparison.OrdinalIgnoreCase)) r.Enabled = val.Equals("true", StringComparison.OrdinalIgnoreCase);
                else if (name.Equals("Address", StringComparison.OrdinalIgnoreCase)) r.Address = val;
                else if (name.Equals(@"HTTPS\CertificatePath", StringComparison.OrdinalIgnoreCase)) r.CertPath = val.Length == 0 ? null : val.Replace(@"\\", @"\");
                else if (name.Equals("APIKey", StringComparison.OrdinalIgnoreCase)) r.ApiKey = LooksLikeApiKey(val) ? val : null;
            }
            return r;
        }
    }
}
