using System;
using System.Security.Cryptography;
using System.Text;

namespace PiaPortTray.Core
{
    /// <summary>Decides whether qBittorrent's HTTPS certificate is accepted. A certificate Windows trusts always is.
    /// With "accept a self-signed certificate" on, one that Windows does not trust is accepted only when it is the
    /// one remembered from before, or the one qBittorrent's own settings point at. The very first one seen is
    /// remembered. So another program answering on the port with a certificate of its own does not get the API key.</summary>
    public sealed class CertPolicy
    {
        public bool AcceptSelfSigned;
        /// <summary>SHA-256 of the certificate accepted before (lower-case hex), empty when none yet.</summary>
        public string Pinned = "";
        /// <summary>SHA-256 of the certificate file named in qBittorrent's settings, or null. Asked only when needed.</summary>
        public Func<string> ExpectedFromQbt;

        /// <summary>The untrusted certificate that was accepted last: the caller remembers it as the new Pinned.</summary>
        public volatile string Accepted;
        /// <summary>True after a certificate was turned away because it is not the remembered one.</summary>
        public volatile bool Changed;

        public const string ChangedMessage = "qBittorrent's HTTPS certificate is not the one accepted before, so the API key was not sent. " +
            "If you changed the certificate, open Settings, press Test and then Save.";

        public bool Decide(string thumbprint, bool trustedByWindows)
        {
            Changed = false;
            if (trustedByWindows) return true;
            if (!AcceptSelfSigned || string.IsNullOrEmpty(thumbprint)) return false;
            string pinned = Pinned ?? "";
            bool ok = pinned.Length == 0 || string.Equals(pinned, thumbprint, StringComparison.OrdinalIgnoreCase);
            if (!ok)
            {
                string expected = null;
                try { expected = ExpectedFromQbt == null ? null : ExpectedFromQbt(); } catch { }
                ok = expected != null && string.Equals(expected, thumbprint, StringComparison.OrdinalIgnoreCase);
            }
            if (ok) Accepted = thumbprint.ToLowerInvariant();
            else Changed = true;
            return ok;
        }

        public static string Thumbprint(byte[] der)
        {
            using (SHA256 sha = SHA256.Create())
            {
                var sb = new StringBuilder(64);
                foreach (byte b in sha.ComputeHash(der)) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>The thumbprint of the first certificate in a PEM file's text, or null when there is none.</summary>
        public static string ThumbprintOfPem(string text)
        {
            const string begin = "-----BEGIN CERTIFICATE-----", end = "-----END CERTIFICATE-----";
            if (text == null) return null;
            int a = text.IndexOf(begin, StringComparison.Ordinal);
            if (a < 0) return null;
            a += begin.Length;
            int b = text.IndexOf(end, a, StringComparison.Ordinal);
            if (b < 0) return null;
            try { return Thumbprint(Convert.FromBase64String(text.Substring(a, b - a).Replace("\r", "").Replace("\n", "").Replace(" ", "").Replace("\t", ""))); }
            catch (FormatException) { return null; }
        }
    }
}
