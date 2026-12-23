using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using PiaPortTray.Core;

namespace PiaPortTray
{
    /// <summary>Settings saved in %AppData%\PiaPortTray\settings.json.
    /// The API key is encrypted by Windows for this user account (DPAPI), never saved as plain text.</summary>
    public sealed class AppSettings
    {
        public string Host = "auto";
        public int Port = 802;
        public bool UseHttps = true;
        public bool IgnoreCertificateErrors = true;
        public string ApiKey = "";
        public string PiactlPath = PiaCtl.DefaultPath;
        public string QbtExePath = "";
        public int CheckSeconds = 300;
        public bool RestartOnNoDht = true;
        public bool NotifyOnChange = true;
        public bool AutoFind = true;
        public bool ReadQbtOnStart = true;
        public bool CheckForUpdates = true;
        public bool AutoInstallUpdates = true;
        public string CertPin = "";   // SHA-256 of the self-signed certificate accepted for qBittorrent, empty = none yet

        public static string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PiaPortTray"); }
        }
        public static string FilePath { get { return Path.Combine(Folder, "settings.json"); } }

        public SyncOptions ToSyncOptions()
        {
            return new SyncOptions
            {
                Host = Host, Port = Port, UseHttps = UseHttps, IgnoreCertificateErrors = IgnoreCertificateErrors,
                ApiKey = ApiKey, RestartOnNoDht = RestartOnNoDht, AutoFind = AutoFind
            };
        }

        public static AppSettings Load()
        {
            var s = new AppSettings();
            try
            {
                if (!File.Exists(FilePath))
                {
                    // First run: start from what qBittorrent's own settings say about its Web UI.
                    QbtIni ini = QbtIniFile.Read();
                    if (ini != null)
                    {
                        if (ini.Port.HasValue) s.Port = ini.Port.Value;
                        if (ini.Https.HasValue) s.UseHttps = ini.Https.Value;
                        if (ini.ApiKey != null) s.ApiKey = ini.ApiKey;
                    }
                    return s;
                }
                Dictionary<string, object> d = MiniJson.ParseObject(File.ReadAllText(FilePath));
                s.Host = MiniJson.GetString(d, "host") ?? s.Host;
                s.Port = Clamp((int)(MiniJson.GetLong(d, "port") ?? s.Port), 1, 65535);
                s.UseHttps = MiniJson.GetBool(d, "useHttps") ?? s.UseHttps;
                s.IgnoreCertificateErrors = MiniJson.GetBool(d, "ignoreCertificateErrors") ?? s.IgnoreCertificateErrors;
                s.PiactlPath = MiniJson.GetString(d, "piactlPath") ?? s.PiactlPath;
                s.QbtExePath = MiniJson.GetString(d, "qbtExePath") ?? s.QbtExePath;
                s.CheckSeconds = Clamp((int)(MiniJson.GetLong(d, "checkSeconds") ?? s.CheckSeconds), 30, 86400);
                s.RestartOnNoDht = MiniJson.GetBool(d, "restartOnNoDht") ?? s.RestartOnNoDht;
                s.NotifyOnChange = MiniJson.GetBool(d, "notifyOnChange") ?? s.NotifyOnChange;
                s.AutoFind = MiniJson.GetBool(d, "autoFind") ?? s.AutoFind;
                s.ReadQbtOnStart = MiniJson.GetBool(d, "readQbtOnStart") ?? s.ReadQbtOnStart;
                s.CheckForUpdates = MiniJson.GetBool(d, "checkForUpdates") ?? s.CheckForUpdates;
                s.AutoInstallUpdates = MiniJson.GetBool(d, "autoInstallUpdates") ?? s.AutoInstallUpdates;
                s.CertPin = MiniJson.GetString(d, "certPin") ?? "";
                s.ApiKey = Unprotect(MiniJson.GetString(d, "apiKeyProtected"));
            }
            catch (Exception ex)
            {
                Log.Write("Could not read settings: " + ex.Message);
            }
            return s;
        }

        /// <summary>Takes the Web UI port, HTTP or HTTPS, address, API key and program location from qBittorrent's own
        /// settings on this PC. Returns the names of what changed (never the key itself). Values qBittorrent does not
        /// state are left as they are.</summary>
        public List<string> ApplyFromQbt()
        {
            var changed = new List<string>();
            QbtIni ini = QbtIniFile.Read();
            if (ini != null)
            {
                if (ini.Port.HasValue && ini.Port.Value != Port) { changed.Add("Web UI port " + Port + " to " + ini.Port.Value); Port = ini.Port.Value; }
                if (ini.Https.HasValue && ini.Https.Value != UseHttps) { changed.Add(ini.Https.Value ? "HTTP to HTTPS" : "HTTPS to HTTP"); UseHttps = ini.Https.Value; }
                string bound = ini.SpecificAddress;
                if (bound != null && !string.Equals(bound, Host, StringComparison.OrdinalIgnoreCase)) { changed.Add("address " + Host + " to " + bound); Host = bound; }
                if (ini.ApiKey != null && ini.ApiKey != ApiKey) { changed.Add("API key"); ApiKey = ini.ApiKey; }
            }
            string exe = WinQbtProcess.FindExe();
            if (exe != null && !string.Equals(exe, QbtExePath, StringComparison.OrdinalIgnoreCase)) { changed.Add("program location to " + exe); QbtExePath = exe; }
            return changed;
        }

        public void Save()
        {
            Directory.CreateDirectory(Folder);
            var d = new Dictionary<string, object>
            {
                { "host", Host }, { "port", Port }, { "useHttps", UseHttps },
                { "ignoreCertificateErrors", IgnoreCertificateErrors },
                { "apiKeyProtected", Protect(ApiKey) },
                { "piactlPath", PiactlPath }, { "qbtExePath", QbtExePath },
                { "checkSeconds", CheckSeconds }, { "restartOnNoDht", RestartOnNoDht },
                { "notifyOnChange", NotifyOnChange }, { "autoFind", AutoFind }, { "readQbtOnStart", ReadQbtOnStart }, { "checkForUpdates", CheckForUpdates }, { "autoInstallUpdates", AutoInstallUpdates },
                { "certPin", CertPin ?? "" }
            };
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, MiniJson.Write(d));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
            else File.Move(tmp, FilePath);
        }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

        static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));
        }

        static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), null, DataProtectionScope.CurrentUser)); }
            catch { return ""; } // saved by another user or PC: the key has to be pasted again
        }
    }
}
