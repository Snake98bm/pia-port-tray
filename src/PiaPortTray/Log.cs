using System;
using System.IO;

namespace PiaPortTray
{
    public static class Log
    {
        static readonly object Gate = new object();
        const long MaxBytes = 1024 * 1024;

        public static string FilePath { get { return Path.Combine(AppSettings.Folder, "log.txt"); } }

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(AppSettings.Folder);
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        string old = Path.Combine(AppSettings.Folder, "log.1.txt");
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine);
                }
            }
            catch { /* a log that cannot be written must not stop the program */ }
        }
    }
}
