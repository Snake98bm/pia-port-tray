using System;
using System.Collections.Generic;

namespace PiaPortTray.Core
{
    public sealed class Connected
    {
        public IQbtClient Client;
        public Dictionary<string, object> Preferences;
        public string Url;
        public bool Https;
    }

    /// <summary>Opens qBittorrent's Web API. Tries the address as set; when that cannot be reached and
    /// "find it automatically" is on, looks at each candidate address to see whether it speaks HTTP or HTTPS and uses what answers.</summary>
    public static class QbtConnector
    {
        public static Connected Connect(SyncOptions o, IList<string> hosts, Func<string, IQbtClient> clientFor, string tryFirstUrl, Action<string> log)
        {
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string primary = o.BaseUrl(hosts[0], o.UseHttps);
            QbtException first = null;
            string blocked = null;

            foreach (string url in new[] { tryFirstUrl, primary })
            {
                if (string.IsNullOrEmpty(url) || !tried.Add(url)) continue;
                Connected c = Try(url, clientFor, ref first);
                if (c != null) return c;
            }

            if (o.AutoFind)
            {
                foreach (string host in hosts)
                {
                    ConnectionProbe.Answer a = ConnectionProbe.Ask(host, o.Port, 3000);
                    if (a == ConnectionProbe.Answer.Refused || a == ConnectionProbe.Answer.NoConnection) continue;
                    bool https = a == ConnectionProbe.Answer.Http ? false : a == ConnectionProbe.Answer.NotHttp ? true : o.UseHttps;
                    string url = o.BaseUrl(host, https);
                    // Never fall back to plain HTTP for an address that is not this PC: the key would travel unencrypted.
                    if (!LocalAddress.KeyMayGoTo(url)) { blocked = url; continue; }
                    if (!tried.Add(url)) continue;
                    Connected c = Try(url, clientFor, ref first);
                    if (c != null)
                    {
                        if (log != null) log("Could not connect at " + primary + ". Using " + url + " instead.");
                        return c;
                    }
                }
            }
            if (blocked != null)
                throw new QbtException(first.Message + " It answers plain HTTP, but that is not used here: " + LocalAddress.Refusal(blocked), first.InnerException);
            throw new QbtException(first.Message + " " + ConnectionProbe.Explain(new Uri(primary)), first.InnerException);
        }

        static Connected Try(string url, Func<string, IQbtClient> clientFor, ref QbtException first)
        {
            IQbtClient client = clientFor(url);
            try
            {
                Dictionary<string, object> prefs = client.GetPreferences();
                return new Connected { Client = client, Preferences = prefs, Url = url, Https = url.StartsWith("https:", StringComparison.OrdinalIgnoreCase) };
            }
            catch (Exception ex)
            {
                var d = client as IDisposable;
                if (d != null) d.Dispose();
                var q = ex as QbtException;
                // Only "could not reach it" is worth another address. A refused key or a bad answer is final.
                if (q == null || q.InnerException == null) throw;
                if (first == null) first = q;
                return null;
            }
        }
    }
}
