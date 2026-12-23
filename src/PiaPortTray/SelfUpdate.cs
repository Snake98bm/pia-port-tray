using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using PiaPortTray.Core;

namespace PiaPortTray
{
    /// <summary>Replaces this exe with a newer release from the project's GitHub page.
    /// Windows lets a running exe be renamed, so: download next to it, check it, rename the running one to
    /// ".old.exe", move the new one into place, start it. The old file is deleted at the next start.</summary>
    public static class SelfUpdate
    {
        public const string UpdatedArg = "--updated";
        const long MaxBytes = 20L * 1024 * 1024;

        static string ExePath { get { return Application.ExecutablePath; } }
        static string OldPath { get { return Path.ChangeExtension(ExePath, ".old.exe"); } }
        static string NewPath { get { return Path.ChangeExtension(ExePath, ".new.exe"); } }

        /// <summary>Downloads and checks the new exe and puts it in place. Throws with a plain reason when anything
        /// is not right; in that case the running program is untouched. Runs on a background thread.</summary>
        public static void DownloadAndSwap(UpdateInfo info, string userAgent)
        {
            if (info == null || info.ExeUrl == null) throw new InvalidOperationException("This release has no PiaPortTray.exe to download.");
            if (!info.ExeUrl.StartsWith(UpdateCheck.DownloadPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The download address is not this project's release page.");

            // No checksum from GitHub, no install: the download could not be checked against anything.
            if (info.Sha256 == null) throw new InvalidOperationException("GitHub gave no checksum for this release, so it is not installed by itself.");

            byte[] data;
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120), MaxResponseContentBufferSize = MaxBytes })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
                data = http.GetByteArrayAsync(info.ExeUrl).GetAwaiter().GetResult();
            }
            if (data.Length < 20 * 1024 || data[0] != (byte)'M' || data[1] != (byte)'Z')
                throw new InvalidOperationException("The downloaded file is not a program.");

            string got;
            using (SHA256 sha = SHA256.Create()) got = Hex(sha.ComputeHash(data));
            if (!string.Equals(got, info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The downloaded file does not match the checksum GitHub gives for it.");

            string fresh = NewPath;
            try
            {
                // Written through to the disk, so a power cut cannot leave a half-written file to be swapped in.
                using (var fs = new FileStream(fresh, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }
            }
            catch (UnauthorizedAccessException)
            {
                throw new InvalidOperationException("Cannot write to " + Path.GetDirectoryName(ExePath) + ". Move the program to a folder you can write to, or update by hand.");
            }

            try
            {
                // It must really be this program, and really the version that was announced.
                AssemblyName name = AssemblyName.GetAssemblyName(fresh);
                Version mine = Assembly.GetExecutingAssembly().GetName().Version;
                Version announced = UpdateCheck.ParseTag(info.Version);
                var theirs = new Version(name.Version.Major, name.Version.Minor, Math.Max(0, name.Version.Build));
                if (!string.Equals(name.Name, "PiaPortTray", StringComparison.Ordinal)) throw new InvalidOperationException("The downloaded file is a different program.");
                if (announced == null || theirs != announced) throw new InvalidOperationException("The downloaded file is version " + theirs + ", not " + info.Version + ".");
                if (theirs <= new Version(mine.Major, mine.Minor, Math.Max(0, mine.Build))) throw new InvalidOperationException("The downloaded file is not newer than this one.");

                string old = OldPath;
                if (File.Exists(old)) File.Delete(old);
                Swap(fresh, ExePath, old);
            }
            catch
            {
                try { if (File.Exists(fresh)) File.Delete(fresh); } catch { }
                throw;
            }
        }

        /// <summary>Puts the new file in the program's place and keeps the running one as "old". Windows does this as
        /// one step (ReplaceFile), so a crash or power cut cannot leave the folder without the program. Only when
        /// Windows refuses that are the two files renamed one after the other, as earlier versions did.</summary>
        static void Swap(string fresh, string exe, string old)
        {
            try { File.Replace(fresh, exe, old, true); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException)
            {
                if (!File.Exists(fresh)) throw;                              // nothing left to put in place
                if (File.Exists(exe) && !File.Exists(old)) File.Move(exe, old); // Windows changed nothing
                if (File.Exists(exe)) throw;                                 // the running one could not be moved aside
                try { File.Move(fresh, exe); }
                catch { File.Move(old, exe); throw; }                        // put the running one back
            }
        }

        /// <summary>Starts the exe that is now in place. The caller then exits.</summary>
        public static void StartNew()
        {
            Process.Start(new ProcessStartInfo(ExePath, UpdatedArg) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(ExePath) });
        }

        /// <summary>At start: removes what an earlier update left behind. The old program may still be closing, so a failure is fine.</summary>
        public static void CleanUp()
        {
            foreach (string p in new[] { OldPath, NewPath })
            {
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
        }

        static string Hex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}
