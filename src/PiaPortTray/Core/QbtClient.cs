using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;

namespace PiaPortTray.Core
{
    public class QbtException : Exception
    {
        public bool KeyRefused;
        public QbtException(string message, Exception inner = null) : base(message, inner) { }
    }

    public interface IQbtClient
    {
        Dictionary<string, object> GetPreferences();
        Dictionary<string, object> GetTransferInfo();
        void SetListenPort(int port);
        void Shutdown();
    }

    /// <summary>qBittorrent Web API client that signs in with an API key
    /// (qBittorrent 5.2 or newer: "Authorization: Bearer qbt_..."). No user name, password or cookies.</summary>
    public sealed class QbtClient : IQbtClient, IDisposable
    {
        readonly HttpClient _http;
        readonly string _base;
        readonly CertPolicy _cert;

        /// <summary>Without a remembered certificate: with ignoreCertificateErrors any certificate is accepted.</summary>
        public QbtClient(string baseUrl, string apiKey, bool ignoreCertificateErrors, int timeoutSeconds = 15)
            : this(baseUrl, apiKey, new CertPolicy { AcceptSelfSigned = ignoreCertificateErrors }, timeoutSeconds) { }

        public QbtClient(string baseUrl, string apiKey, CertPolicy cert, int timeoutSeconds = 15)
        {
            _cert = cert ?? new CertPolicy();
            if (string.IsNullOrWhiteSpace(apiKey)) throw new QbtException("No API key is set. Open Settings and paste the key from qBittorrent (Options > WebUI > API Key).");
            // Last line of defence: whatever asked for this client, the key never leaves this PC unencrypted.
            if (!LocalAddress.KeyMayGoTo(baseUrl)) throw new QbtException(LocalAddress.Refusal(baseUrl));
            _base = baseUrl.TrimEnd('/') + "/api/v2/";
            var handler = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false };
            CertPolicy policy = _cert;
            handler.ServerCertificateCustomValidationCallback = (m, c, ch, e) =>
                policy.Decide(c == null ? null : CertPolicy.Thumbprint(c.GetRawCertData()), e == System.Net.Security.SslPolicyErrors.None);
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }

        public Dictionary<string, object> GetPreferences() { return MiniJson.ParseObject(Send(HttpMethod.Get, "app/preferences", null)); }

        public Dictionary<string, object> GetTransferInfo() { return MiniJson.ParseObject(Send(HttpMethod.Get, "transfer/info", null)); }

        public void SetListenPort(int port)
        {
            string json = "{\"listen_port\":" + port.ToString(CultureInfo.InvariantCulture) + "}";
            Send(HttpMethod.Post, "app/setPreferences", "json=" + Uri.EscapeDataString(json));
        }

        public void Shutdown() { Send(HttpMethod.Post, "app/shutdown", ""); }

        string Send(HttpMethod method, string path, string form)
        {
            _cert.Changed = false;
            try
            {
                using (var req = new HttpRequestMessage(method, _base + path))
                {
                    if (form != null) req.Content = new StringContent(form, Encoding.UTF8, "application/x-www-form-urlencoded");
                    using (var resp = _http.SendAsync(req).GetAwaiter().GetResult())
                    {
                        string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
                            throw new QbtException("qBittorrent refused the API key (HTTP " + (int)resp.StatusCode + "). Check the key in Settings. API keys need qBittorrent 5.2 or newer.") { KeyRefused = true };
                        if (!resp.IsSuccessStatusCode)
                            throw new QbtException("qBittorrent answered HTTP " + (int)resp.StatusCode + " for " + path + ".");
                        return body;
                    }
                }
            }
            catch (QbtException) { throw; }
            catch (Exception ex)
            {
                // A certificate that is not the remembered one: final, never a reason to try plain HTTP instead.
                if (_cert.Changed) throw new QbtException(CertPolicy.ChangedMessage);
                Exception inner = ex;
                while (inner.InnerException != null) inner = inner.InnerException;
                string why = ex is OperationCanceledException ? "no answer in time" : inner.Message;
                throw new QbtException("Could not reach qBittorrent at " + _base + " (" + why + ").", ex);
            }
        }

        public void Dispose() { _http.Dispose(); }
    }
}
