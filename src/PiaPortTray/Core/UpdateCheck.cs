using System;
using System.Collections.Generic;

namespace PiaPortTray.Core
{
    public sealed class UpdateInfo
    {
        public string Version;   // "1.0.7"
        public string PageUrl;   // the release page on GitHub
    }

    /// <summary>Reads GitHub's "latest release" answer and decides whether it is newer than this program.</summary>
    public static class UpdateCheck
    {
        public const string RepoPage = "https://github.com/Snake98bm/pia-port-tray";
        public const string ReleasesPage = RepoPage + "/releases/latest";
        public const string LatestApi = "https://api.github.com/repos/Snake98bm/pia-port-tray/releases/latest";

        /// <summary>The newer release, or null when the answer names none (same, older, a pre-release or unreadable).</summary>
        public static UpdateInfo NewerThan(Version current, string latestReleaseJson)
        {
            Dictionary<string, object> d;
            try { d = MiniJson.ParseObject(latestReleaseJson); }
            catch (FormatException) { return null; }
            if (MiniJson.GetBool(d, "draft") == true || MiniJson.GetBool(d, "prerelease") == true) return null;
            Version latest = ParseTag(MiniJson.GetString(d, "tag_name"));
            if (latest == null || latest <= Normalize(current)) return null;
            string url = MiniJson.GetString(d, "html_url");
            // Only ever open a page of this project, whatever the answer says.
            if (url == null || !url.StartsWith(RepoPage + "/", StringComparison.OrdinalIgnoreCase)) url = ReleasesPage;
            return new UpdateInfo { Version = latest.ToString(3), PageUrl = url };
        }

        public static Version ParseTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;
            string t = tag.Trim();
            if (t.StartsWith("v", StringComparison.OrdinalIgnoreCase)) t = t.Substring(1);
            if (t.IndexOf('-') >= 0) return null; // 1.2.0-beta.1 is not offered
            Version v;
            return Version.TryParse(t, out v) ? Normalize(v) : null;
        }

        static Version Normalize(Version v) { return new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build)); }
    }
}
