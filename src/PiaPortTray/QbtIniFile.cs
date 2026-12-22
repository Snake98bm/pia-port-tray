using System;
using System.IO;
using PiaPortTray.Core;

namespace PiaPortTray
{
    public static class QbtIniFile
    {
        public static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "qBittorrent", "qBittorrent.ini"); }
        }

        /// <summary>qBittorrent's own Web UI settings, or null when its settings file is not there or cannot be read.</summary>
        public static QbtIni Read()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                // qBittorrent may be writing the file: open it without locking anyone out.
                using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs))
                    return QbtIni.Parse(sr.ReadToEnd());
            }
            catch { return null; }
        }

        public static string BoundAddress()
        {
            QbtIni ini = Read();
            return ini == null ? null : ini.SpecificAddress;
        }
    }
}
