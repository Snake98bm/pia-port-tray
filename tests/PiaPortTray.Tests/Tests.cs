using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using PiaPortTray.Core;
using Xunit;

namespace PiaPortTray.Tests
{
    /// <summary>A stand-in for qBittorrent's Web API that checks the API key the way qBittorrent 5.2+ does.</summary>
    sealed class FakeQbt : IDisposable
    {
        public const string Key = "qbt_ABCDEFGHIJKLMNOPQRSTUVWXYZ12";
        public int ListenPort = 1111;
        public int DhtNodes = 250;
        public bool Dht = true;
        public bool IgnoreSetPort;
        public int ShutdownCalls;
        public readonly List<string> Requests = new List<string>();
        public readonly List<string> CookieHeaders = new List<string>();
        public readonly string Url;
        readonly HttpListener _l = new HttpListener();

        public FakeQbt()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Url = "http://127.0.0.1:" + port;
            _l.Prefixes.Add(Url + "/");
            _l.Start();
            new Thread(Loop) { IsBackground = true }.Start();
        }

        void Loop()
        {
            while (_l.IsListening)
            {
                HttpListenerContext c;
                try { c = _l.GetContext(); } catch { return; }
                string path = c.Request.Url.AbsolutePath;
                string body = new StreamReader(c.Request.InputStream).ReadToEnd();
                lock (Requests) { Requests.Add(c.Request.HttpMethod + " " + path); CookieHeaders.Add(c.Request.Headers["Cookie"]); }
                string reply = "";
                int status = 200;
                if (c.Request.Headers["Authorization"] != "Bearer " + Key) status = 403;
                else if (path == "/api/v2/app/preferences") reply = "{\"dht\":" + (Dht ? "true" : "false") + ",\"listen_port\":" + ListenPort + ",\"save_path\":\"C:\\\\Downloads \\u00e9\",\"scan_dirs\":{\"a\":[1,2.5,null]}}";
                else if (path == "/api/v2/transfer/info") reply = "{\"connection_status\":\"connected\",\"dht_nodes\":" + DhtNodes + ",\"dl_info_speed\":0}";
                else if (path == "/api/v2/app/setPreferences" && c.Request.HttpMethod == "POST")
                {
                    string json = Uri.UnescapeDataString(body.Substring("json=".Length));
                    if (!IgnoreSetPort) ListenPort = (int)MiniJson.GetLong(MiniJson.ParseObject(json), "listen_port").Value;
                }
                else if (path == "/api/v2/app/shutdown" && c.Request.HttpMethod == "POST") ShutdownCalls++;
                else status = 404;
                byte[] bytes = Encoding.UTF8.GetBytes(reply);
                c.Response.StatusCode = status;
                c.Response.OutputStream.Write(bytes, 0, bytes.Length);
                c.Response.Close();
            }
        }

        public void Dispose() { _l.Stop(); }
    }

    sealed class FakePia : IPortSource
    {
        public PortReading Reading = new PortReading { Port = 43210 };
        public Exception Throw;
        public PortReading GetForwardedPort() { if (Throw != null) throw Throw; return Reading; }
    }

    sealed class FakeProc : IQbtProcess
    {
        public bool Running = true;
        public TimeSpan? Up = TimeSpan.FromHours(1);
        public int Restarts;
        public bool IsRunning() { return Running; }
        public TimeSpan? Uptime() { return Up; }
        public void Restart(IQbtClient client) { Restarts++; if (client != null) client.Shutdown(); }
    }

    public class SyncTests : IDisposable
    {
        readonly FakeQbt _qbt = new FakeQbt();
        readonly FakePia _pia = new FakePia();
        readonly FakeProc _proc = new FakeProc();
        readonly List<string> _log = new List<string>();
        string _vpn = "127.0.0.1";

        PortSync Make(Action<SyncOptions> change = null, string key = FakeQbt.Key)
        {
            var uri = new Uri(_qbt.Url);
            var o = new SyncOptions { Host = "auto", Port = uri.Port, UseHttps = false, ApiKey = key };
            if (change != null) change(o);
            return new PortSync(o, _pia, () => _vpn, url => new QbtClient(url, o.ApiKey, o.IgnoreCertificateErrors, 5), _proc, _log.Add);
        }

        public void Dispose() { _qbt.Dispose(); }

        [Fact]
        public void Changes_port_when_it_differs_and_sends_no_login_or_cookie()
        {
            CheckResult r = Make().RunOnce();
            Assert.Equal(Level.Ok, r.Level);
            Assert.True(r.PortChanged);
            Assert.Equal(43210, _qbt.ListenPort);
            Assert.Equal(43210, r.QbtPort);
            Assert.Equal(250, r.DhtNodes);
            Assert.DoesNotContain(_qbt.Requests, q => q.Contains("auth/"));
            Assert.All(_qbt.CookieHeaders, c => Assert.Null(c));
        }

        [Fact]
        public void Leaves_port_alone_when_it_already_matches()
        {
            _qbt.ListenPort = 43210;
            CheckResult r = Make().RunOnce();
            Assert.Equal(Level.Ok, r.Level);
            Assert.False(r.PortChanged);
            Assert.DoesNotContain(_qbt.Requests, q => q.Contains("setPreferences"));
        }

        [Fact]
        public void Wrong_api_key_is_reported_and_nothing_restarts()
        {
            CheckResult r = Make(null, "qbt_wrong").RunOnce();
            Assert.Equal(Level.Error, r.Level);
            Assert.Contains("refused the API key", r.Summary);
            Assert.True(r.KeyRefused);
            Assert.Equal(1111, _qbt.ListenPort);
            Assert.Equal(0, _proc.Restarts);
        }

        [Fact]
        public void Missing_api_key_says_so_even_if_qbittorrent_is_not_running()
        {
            _proc.Running = false;
            CheckResult r = Make(null, "").RunOnce();
            Assert.Equal(Level.Error, r.Level);
            Assert.Contains("No API key", r.Summary);
        }

        [Fact]
        public void No_vpn_address_means_nothing_is_touched()
        {
            _vpn = null;
            CheckResult r = Make().RunOnce();
            Assert.Equal(Level.Warn, r.Level);
            Assert.Contains("not connected", r.Summary);
            Assert.Empty(_qbt.Requests);
        }

        [Fact]
        public void Fixed_host_is_used_without_a_vpn_address()
        {
            _vpn = null;
            CheckResult r = Make(o => o.Host = "127.0.0.1").RunOnce();
            Assert.Equal(Level.Ok, r.Level);
            Assert.Equal(43210, _qbt.ListenPort);
        }

        [Fact]
        public void Pia_without_a_port_changes_nothing()
        {
            _pia.Reading = PiaCtl.ParseOutput("Inactive\r\n");
            CheckResult r = Make().RunOnce();
            Assert.Equal(Level.Warn, r.Level);
            Assert.Contains("Inactive", r.Summary);
            Assert.Empty(_qbt.Requests);
        }

        [Fact]
        public void Piactl_failure_is_an_error_not_a_crash()
        {
            _pia.Throw = new FileNotFoundException("The system cannot find the file specified");
            CheckResult r = Make().RunOnce();
            Assert.Equal(Level.Error, r.Level);
            Assert.Contains("piactl", r.Summary);
        }

        [Fact]
        public void Zero_dht_restarts_qbittorrent()
        {
            _qbt.DhtNodes = 0; _qbt.ListenPort = 43210;
            CheckResult r = Make().RunOnce();
            Assert.True(r.Restarted);
            Assert.Equal(1, _proc.Restarts);
            Assert.Equal(1, _qbt.ShutdownCalls);
            Assert.Equal(43210, _qbt.ListenPort);
        }

        [Fact]
        public void Zero_dht_that_restarts_do_not_fix_stops_after_two_and_waits_an_hour()
        {
            _qbt.DhtNodes = 0; _qbt.ListenPort = 43210;
            PortSync s = Make();
            DateTime clock = new DateTime(2026, 12, 23, 8, 0, 0);
            s.Now = () => clock;
            Assert.True(s.RunOnce().Restarted);
            clock = clock.AddMinutes(5);
            Assert.True(s.RunOnce().Restarted);
            for (int i = 0; i < 11; i++)
            {
                clock = clock.AddMinutes(5);
                CheckResult r = s.RunOnce();
                Assert.False(r.Restarted);
                Assert.Equal(Level.Warn, r.Level);
                Assert.Contains("left alone until", r.Summary);
            }
            Assert.Equal(2, _proc.Restarts);
            // an hour after the pause began it tries again, two more at most
            clock = clock.AddMinutes(10);
            Assert.True(s.RunOnce().Restarted);
            clock = clock.AddMinutes(5);
            Assert.True(s.RunOnce().Restarted);
            clock = clock.AddMinutes(5);
            Assert.False(s.RunOnce().Restarted);
            Assert.Equal(4, _proc.Restarts);
        }

        [Fact]
        public void Dht_coming_back_clears_the_restart_count_and_the_pause()
        {
            _qbt.DhtNodes = 0; _qbt.ListenPort = 43210;
            PortSync s = Make();
            DateTime clock = new DateTime(2026, 12, 23, 8, 0, 0);
            s.Now = () => clock;
            Assert.True(s.RunOnce().Restarted);
            _qbt.DhtNodes = 50;
            Assert.Equal(Level.Ok, s.RunOnce().Level);
            _qbt.DhtNodes = 0;
            Assert.True(s.RunOnce().Restarted);
            Assert.True(s.RunOnce().Restarted);
            Assert.False(s.RunOnce().Restarted);   // paused now
            _qbt.DhtNodes = 7;
            Assert.Equal(Level.Ok, s.RunOnce().Level);
            _qbt.DhtNodes = 0;
            Assert.True(s.RunOnce().Restarted);    // the pause ended with DHT coming back
            Assert.Equal(4, _proc.Restarts);
        }

        [Fact]
        public void Zero_dht_is_not_judged_in_the_check_that_changed_the_port()
        {
            _qbt.DhtNodes = 0;                      // port differs, so this check changes it
            PortSync s = Make();
            CheckResult r = s.RunOnce();
            Assert.True(r.PortChanged);
            Assert.False(r.Restarted);
            Assert.Equal(0, _proc.Restarts);
            Assert.True(s.RunOnce().Restarted);     // still 0 at the next check: now it counts
        }

        [Fact]
        public void Zero_dht_does_not_restart_when_dht_is_switched_off_in_qbittorrent()
        {
            _qbt.DhtNodes = 0; _qbt.Dht = false;
            CheckResult r = Make().RunOnce();
            Assert.False(r.Restarted);
            Assert.Equal(Level.Ok, r.Level);
            Assert.Equal(0, _proc.Restarts);
        }

        [Fact]
        public void Zero_dht_does_not_restart_when_the_option_is_off()
        {
            _qbt.DhtNodes = 0;
            CheckResult r = Make(o => o.RestartOnNoDht = false).RunOnce();
            Assert.Equal(0, _proc.Restarts);
            Assert.Equal(Level.Ok, r.Level);
        }

        [Fact]
        public void Zero_dht_waits_while_qbittorrent_has_just_started()
        {
            _qbt.DhtNodes = 0; _qbt.ListenPort = 43210; _proc.Up = TimeSpan.FromSeconds(20);
            PortSync s = Make();
            Assert.False(s.RunOnce().Restarted);
            _proc.Up = TimeSpan.FromMinutes(6);
            Assert.True(s.RunOnce().Restarted);
            Assert.Equal(1, _proc.Restarts);
        }

        [Fact]
        public void Restart_threshold_counts_checks_in_a_row()
        {
            _qbt.DhtNodes = 0; _qbt.ListenPort = 43210;
            PortSync s = Make(o => o.DhtZeroChecksBeforeRestart = 2);
            Assert.False(s.RunOnce().Restarted);
            _qbt.DhtNodes = 9;
            Assert.False(s.RunOnce().Restarted);
            _qbt.DhtNodes = 0;
            Assert.False(s.RunOnce().Restarted);
            Assert.True(s.RunOnce().Restarted);
        }

        [Fact]
        public void Port_that_does_not_stick_is_an_error()
        {
            _qbt.IgnoreSetPort = true;
            CheckResult r = Make().RunOnce();
            Assert.Equal(Level.Error, r.Level);
            Assert.Contains("did not take port", r.Summary);
        }

        [Fact]
        public void Unreachable_qbittorrent_says_not_running_when_the_process_is_gone()
        {
            _qbt.Dispose();
            _proc.Running = false;
            Assert.Equal("qBittorrent is not running.", Make().RunOnce().Summary);
            _proc.Running = true;
            Assert.Contains("Could not reach qBittorrent", Make().RunOnce().Summary);
        }

        [Theory]
        [InlineData("43210\r\n", 43210, null)]
        [InlineData("Inactive", null, "Inactive")]
        [InlineData("Attempting\n", null, "Attempting")]
        [InlineData("", null, "no answer")]
        [InlineData("0", null, "0")]
        [InlineData("70000", null, "70000")]
        [InlineData("-5", null, "-5")]
        public void Piactl_output_is_read_strictly(string output, int? port, string state)
        {
            PortReading r = PiaCtl.ParseOutput(output);
            Assert.Equal(port, r.Port);
            Assert.Equal(state, r.State);
        }

        [Fact]
        public void Json_round_trip_and_bad_input()
        {
            var d = MiniJson.ParseObject(" {\"a\":1,\"b\":[true,false,null,-2.5e1],\"c\":{\"d\":\"x\\\"y\\u0041\\n\"},\"e\":\"\"} ");
            Assert.Equal(1, MiniJson.GetLong(d, "a"));
            Assert.Equal("x\"yA\n", ((Dictionary<string, object>)d["c"])["d"]);
            Assert.Equal(-25.0, ((List<object>)d["b"])[3]);
            var back = MiniJson.ParseObject(MiniJson.Write(new Dictionary<string, object> { { "k", "a\\b\"c\n" }, { "n", 802 }, { "t", true } }));
            Assert.Equal("a\\b\"c\n", back["k"]);
            Assert.Equal(802, MiniJson.GetLong(back, "n"));
            Assert.Equal(true, MiniJson.GetBool(back, "t"));
            Assert.Throws<FormatException>(() => MiniJson.Parse("{\"a\":1"));
            Assert.Throws<FormatException>(() => MiniJson.Parse("{\"a\":1} x"));
            Assert.Throws<FormatException>(() => MiniJson.Parse("<html>"));
        }

        [Fact]
        public void Https_setting_against_a_plain_http_port_falls_back_to_http()
        {
            PortSync sync = Make(o => o.UseHttps = true);
            CheckResult r = sync.RunOnce();
            Assert.Equal(Level.Ok, r.Level);
            Assert.Equal(43210, _qbt.ListenPort);
            Assert.StartsWith("http://", sync.LastGoodUrl);
            Assert.Contains(_log, l => l.Contains("Using http://"));
            // the next check goes straight to the address that worked
            int before = _qbt.Requests.Count;
            sync.RunOnce();
            Assert.Equal(before + 2, _qbt.Requests.Count);
        }

        [Fact]
        public void A_found_http_address_is_not_kept_for_good_the_address_as_set_is_tried_again_every_half_hour()
        {
            PortSync sync = Make(o => o.UseHttps = true);
            DateTime clock = new DateTime(2026, 12, 23, 8, 0, 0);
            sync.Now = () => clock;
            Func<int> fallbacks = () => _log.FindAll(l => l.Contains("Using http://")).Count;
            sync.RunOnce();
            Assert.Equal(1, fallbacks());
            for (int i = 0; i < 5; i++) { clock = clock.AddMinutes(5); sync.RunOnce(); }
            Assert.Equal(1, fallbacks());            // 25 minutes: still straight to the found address
            clock = clock.AddMinutes(6);
            Assert.Equal(Level.Ok, sync.RunOnce().Level);
            Assert.Equal(2, fallbacks());            // 31 minutes: HTTPS was tried first again
            clock = clock.AddMinutes(5);
            sync.RunOnce();
            Assert.Equal(2, fallbacks());
        }

        [Fact]
        public void Self_signed_certificate_is_accepted_only_when_it_is_the_remembered_or_the_configured_one()
        {
            var trusted = new CertPolicy();
            Assert.True(trusted.Decide("aa", true));
            Assert.False(trusted.Decide("aa", false));          // self-signed not allowed at all
            Assert.False(trusted.Changed);

            var p = new CertPolicy { AcceptSelfSigned = true };
            Assert.True(p.Decide("AA11", false));               // the first one seen is taken
            Assert.Equal("aa11", p.Accepted);
            p.Pinned = "aa11"; p.Accepted = null;
            Assert.True(p.Decide("AA11", false));
            Assert.False(p.Decide("bb22", false));              // another program's certificate
            Assert.True(p.Changed);
            Assert.True(p.Decide("aa11", false));
            Assert.False(p.Changed);
            p.ExpectedFromQbt = () => "bb22";                   // qBittorrent's settings now name a new certificate
            Assert.True(p.Decide("bb22", false));
            Assert.Equal("bb22", p.Accepted);
            Assert.False(p.Decide("cc33", false));
            p.ExpectedFromQbt = () => { throw new IOException("gone"); };
            Assert.False(p.Decide("cc33", false));
            Assert.False(p.Decide(null, false));

            byte[] der = { 1, 2, 3, 4, 5 };
            string pem = "junk\n-----BEGIN CERTIFICATE-----\r\n" + Convert.ToBase64String(der) + "\r\n-----END CERTIFICATE-----\n";
            Assert.Equal(CertPolicy.Thumbprint(der), CertPolicy.ThumbprintOfPem(pem));
            Assert.Equal(64, CertPolicy.Thumbprint(der).Length);
            Assert.Null(CertPolicy.ThumbprintOfPem("no certificate here"));
            Assert.Null(CertPolicy.ThumbprintOfPem("-----BEGIN CERTIFICATE-----\n!!!\n-----END CERTIFICATE-----"));
            Assert.Null(CertPolicy.ThumbprintOfPem(null));

            QbtIni ini = QbtIni.Parse("[WebUI]\nHTTPS\\CertificatePath=C:/certs/qbt.crt\nPort=802\n");
            Assert.Equal("C:/certs/qbt.crt", ini.CertPath);
            Assert.Null(QbtIni.Parse("[WebUI]\nPort=802\n").CertPath);
        }

        /// <summary>A one-thread HTTPS server with a certificate made on the spot. Answers every request with the preferences.</summary>
        sealed class TlsQbt : IDisposable
        {
            public readonly string Url;
            public readonly string Thumbprint;
            public int Requests;
            readonly TcpListener _l = new TcpListener(IPAddress.Loopback, 0);
            readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _cert;

            public TlsQbt()
            {
                using (var rsa = System.Security.Cryptography.RSA.Create(2048))
                {
                    var req = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=qbt-test", rsa,
                        System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
                    _cert = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(30));
                }
                Thumbprint = CertPolicy.Thumbprint(_cert.RawData);
                _l.Start();
                Url = "https://127.0.0.1:" + ((IPEndPoint)_l.LocalEndpoint).Port;
                new Thread(Loop) { IsBackground = true }.Start();
            }

            void Loop()
            {
                while (true)
                {
                    TcpClient c;
                    try { c = _l.AcceptTcpClient(); } catch { return; }
                    try
                    {
                        using (c)
                        using (var ssl = new System.Net.Security.SslStream(c.GetStream()))
                        {
                            ssl.AuthenticateAsServer(_cert);
                            var buf = new byte[4096];
                            int n = ssl.Read(buf, 0, buf.Length);
                            if (n <= 0) continue;       // the client left after seeing the certificate: nothing was sent
                            if (Encoding.ASCII.GetString(buf, 0, n).Contains("Authorization: Bearer")) Interlocked.Increment(ref Requests);
                            byte[] body = Encoding.ASCII.GetBytes("{\"listen_port\":43210,\"dht\":true}");
                            byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                            ssl.Write(head); ssl.Write(body); ssl.Flush();
                        }
                    }
                    catch { /* the client turned the certificate away */ }
                }
            }

            public void Dispose() { _l.Stop(); _cert.Dispose(); }
        }

        [Fact]
        public void Api_key_is_not_sent_to_an_https_server_with_another_certificate_than_the_remembered_one()
        {
            using (var real = new TlsQbt())
            using (var other = new TlsQbt())
            {
                // first contact: taken and reported so it can be remembered
                var policy = new CertPolicy { AcceptSelfSigned = true };
                using (var c = new QbtClient(real.Url, FakeQbt.Key, policy, 5))
                    Assert.Equal(43210, MiniJson.GetLong(c.GetPreferences(), "listen_port"));
                Assert.Equal(real.Thumbprint, policy.Accepted);
                Assert.Equal(1, real.Requests);

                // remembered: the same server still works, a different certificate on the port does not get a request
                policy.Pinned = real.Thumbprint;
                using (var c = new QbtClient(real.Url, FakeQbt.Key, policy, 5)) c.GetPreferences();
                using (var c = new QbtClient(other.Url, FakeQbt.Key, policy, 5))
                {
                    QbtException ex = Assert.Throws<QbtException>(() => c.GetPreferences());
                    Assert.Equal(CertPolicy.ChangedMessage, ex.Message);
                    Assert.Null(ex.InnerException);     // final: no fallback to plain HTTP follows
                }
                Assert.Equal(0, other.Requests);

                // self-signed not allowed at all: unreachable, as before
                using (var c = new QbtClient(real.Url, FakeQbt.Key, false, 5))
                    Assert.NotNull(Assert.Throws<QbtException>(() => c.GetPreferences()).InnerException);
            }
        }

        [Fact]
        public void Restart_keeps_the_options_qbittorrent_was_started_with_but_not_a_torrent_it_was_opened_with()
        {
            Assert.Equal("--profile=\"D:\\my profile\" --configuration=vpn",
                WinRules.OptionsToKeep("\"C:\\Program Files\\qBittorrent\\qbittorrent.exe\" --profile=\"D:\\my profile\" \"D:\\new file.torrent\" --configuration=vpn magnet:?xt=urn:btih:abc"));
            Assert.Equal("--no-splash", WinRules.OptionsToKeep("C:\\qbt\\qbittorrent.exe   --no-splash"));
            Assert.Equal("\"--profile=D:\\a b\"", WinRules.OptionsToKeep("qbittorrent.exe \"--profile=D:\\a b\""));
            Assert.Equal("", WinRules.OptionsToKeep("\"C:\\Program Files\\qBittorrent\\qbittorrent.exe\""));
            Assert.Equal("", WinRules.OptionsToKeep(null));
        }

        [Fact]
        public void Sign_in_entry_rules()
        {
            Assert.False(WinRules.StartupSwitchedOff(null));
            Assert.False(WinRules.StartupSwitchedOff(new byte[0]));
            Assert.False(WinRules.StartupSwitchedOff(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));
            Assert.False(WinRules.StartupSwitchedOff(new byte[] { 6, 0, 0, 0 }));
            Assert.True(WinRules.StartupSwitchedOff(new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }));
            Assert.True(WinRules.StartupSwitchedOff(new byte[] { 7 }));
            Assert.Equal("C:\\My Tools\\PiaPortTray.exe", WinRules.PathInRunValue("\"C:\\My Tools\\PiaPortTray.exe\""));
            Assert.Equal("C:\\Tools\\PiaPortTray.exe", WinRules.PathInRunValue("C:\\Tools\\PiaPortTray.exe --x"));
            Assert.Null(WinRules.PathInRunValue(""));
        }

        [Fact]
        public void Pia_adapter_is_never_guessed_between_several_wireguard_tunnels()
        {
            Func<string[], string[], int> pick = (n, d) => WinRules.PickVpnAdapter(n, d);
            // PIA's own name wins, wherever it is in the list
            Assert.Equal(2, pick(new[] { "Ethernet", "work-vpn", "wgpia0" }, new[] { "Intel", "WireGuard Tunnel", "WireGuard Tunnel" }));
            // the OpenVPN adapter
            Assert.Equal(1, pick(new[] { "work-vpn", "Local Area Connection" }, new[] { "WireGuard Tunnel", "Private Internet Access Network Adapter" }));
            // a lone WireGuard tunnel is taken as before
            Assert.Equal(1, pick(new[] { "Ethernet", "tunnel" }, new[] { "Intel", "WireGuard Tunnel" }));
            // two tunnels, neither PIA's by name: no guess
            Assert.Equal(-1, pick(new[] { "work-vpn", "home" }, new[] { "WireGuard Tunnel", "WireGuard Tunnel #2" }));
            Assert.Equal(-1, pick(new[] { "Ethernet" }, new[] { "Intel" }));
            Assert.Equal(-1, pick(new string[0], new string[0]));
        }

        [Fact]
        public void Https_setting_against_a_plain_http_port_says_untick_https_when_auto_find_is_off()
        {
            CheckResult r = Make(o => { o.UseHttps = true; o.AutoFind = false; }).RunOnce();
            Assert.Equal(Level.Error, r.Level);
            Assert.Contains("Untick \"Use HTTPS\"", r.Summary);
            Assert.Equal(1111, _qbt.ListenPort);
        }

        [Fact]
        public void Auto_address_falls_back_to_this_pc_when_the_vpn_address_does_not_answer()
        {
            _vpn = "127.0.0.2"; // nothing listens there
            PortSync sync = Make();
            CheckResult r = sync.RunOnce();
            Assert.Equal(Level.Ok, r.Level);
            Assert.Contains("//127.0.0.1:", sync.LastGoodUrl);
            Assert.Equal(43210, _qbt.ListenPort);
        }

        [Fact]
        public void Fixed_address_is_never_swapped_for_another_one()
        {
            _vpn = null;
            CheckResult r = Make(o => o.Host = "127.0.0.2").RunOnce();
            Assert.Equal(Level.Error, r.Level);
            Assert.Equal(1111, _qbt.ListenPort);
        }

        [Fact]
        public void Wrong_key_is_not_retried_on_other_addresses()
        {
            Make(o => o.UseHttps = false, "qbt_wrong").RunOnce();
            Assert.Single(_qbt.Requests);
        }

        [Fact]
        public void Qbittorrent_ini_is_read()
        {
            QbtIni ini = QbtIni.Parse("[BitTorrent]\r\nSession\\Port=1234\r\nWebUI\\Port=1\r\n[Preferences]\r\nWebUI\\Address=*\r\nWebUI\\Enabled=true\r\nWebUI\\HTTPS\\Enabled=true\r\nWebUI\\Port=802\r\n[RSS]\r\nWebUI\\Port=5\r\n");
            Assert.Equal(802, ini.Port);
            Assert.True(ini.Https);
            Assert.True(ini.Enabled);
            Assert.Null(ini.SpecificAddress);
            Assert.Equal("10.1.2.3", QbtIni.Parse("[Preferences]\nWebUI\\Address=10.1.2.3\nWebUI\\Port=99999\n").SpecificAddress);
            Assert.Null(QbtIni.Parse("[Preferences]\nWebUI\\Port=99999\n").Port);
            Assert.Null(QbtIni.Parse("").Https);
            Assert.Equal(FakeQbt.Key, QbtIni.Parse("[Preferences]\r\nWebUI\\APIKey=" + FakeQbt.Key + "\r\n").ApiKey);
            Assert.Null(QbtIni.Parse("[Preferences]\nWebUI\\APIKey=qbt_short\n").ApiKey);
            Assert.Null(QbtIni.Parse("[Preferences]\nWebUI\\APIKey=abc_ABCDEFGHIJKLMNOPQRSTUVWXYZ12\n").ApiKey);
            Assert.Null(ini.ApiKey);

            // qBittorrent 5.x layout: its own [WebUI] section, which wins over an old [Preferences] entry
            QbtIni v5 = QbtIni.Parse("[Preferences]\r\nWebUI\\Port=8080\r\nGeneral\\Locale=en\r\n[WebUI]\r\nAPIKey=" + FakeQbt.Key
                + "\r\nAddress=*\r\nEnabled=true\r\nHTTPS\\CertificatePath=C:\\x\\webui.crt\r\nHTTPS\\Enabled=true\r\nPort=802\r\nUsername=someone\r\n[Core]\r\nPort=5\r\n");
            Assert.Equal(802, v5.Port);
            Assert.True(v5.Https);
            Assert.True(v5.Enabled);
            Assert.Null(v5.SpecificAddress);
            Assert.Equal(FakeQbt.Key, v5.ApiKey);
            Assert.Equal(802, QbtIni.Parse("[WebUI]\nPort=802\n[Preferences]\nWebUI\\Port=8080\n").Port);
        }

        [Fact]
        public void Closed_port_says_nothing_is_listening()
        {
            _qbt.Dispose();
            string why = Make().RunOnce().Summary;
            Assert.Contains("Nothing is listening", why);
        }

        [Fact]
        public void Open_port_that_says_nothing_is_reported_as_silent()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            try
            {
                int port = ((IPEndPoint)l.LocalEndpoint).Port;
                Assert.Equal(ConnectionProbe.Answer.Silent, ConnectionProbe.Ask("127.0.0.1", port, 500));
            }
            finally { l.Stop(); }
        }

        [Fact]
        public void Update_check_offers_only_newer_full_releases_of_this_project()
        {
            var mine = new Version(1, 0, 7, 0);
            Func<string, string, string> json = (tag, extra) => "{\"tag_name\":\"" + tag + "\",\"html_url\":\"https://github.com/Snake98bm/pia-port-tray/releases/tag/" + tag + "\"" + extra + "}";
            UpdateInfo u = UpdateCheck.NewerThan(mine, json("v1.0.8", ""));
            Assert.Equal("1.0.8", u.Version);
            Assert.Equal("https://github.com/Snake98bm/pia-port-tray/releases/tag/v1.0.8", u.PageUrl);
            Assert.Equal("1.10.0", UpdateCheck.NewerThan(mine, json("1.10", "")).Version);
            Assert.Null(UpdateCheck.NewerThan(mine, json("v1.0.7", "")));
            Assert.Null(UpdateCheck.NewerThan(mine, json("v1.0.6", "")));
            Assert.Null(UpdateCheck.NewerThan(mine, json("v1.1.0-beta.1", "")));
            Assert.Null(UpdateCheck.NewerThan(mine, json("v2.0.0", ",\"prerelease\":true")));
            Assert.Null(UpdateCheck.NewerThan(mine, json("v2.0.0", ",\"draft\":true")));
            Assert.Null(UpdateCheck.NewerThan(mine, json("banana", "")));
            Assert.Null(UpdateCheck.NewerThan(mine, "<html>rate limited</html>"));
            Assert.Null(UpdateCheck.NewerThan(mine, "{\"message\":\"Not Found\"}"));
            // the exe to download: only from this project's releases, with GitHub's checksum when it gives one
            string sum = new string('a', 64);
            UpdateInfo withExe = UpdateCheck.NewerThan(mine, json("v1.0.8", ",\"assets\":[{\"name\":\"PiaPortTray-1.0.8.zip\",\"browser_download_url\":\"https://github.com/Snake98bm/pia-port-tray/releases/download/v1.0.8/PiaPortTray-1.0.8.zip\"},"
                + "{\"name\":\"PiaPortTray.exe\",\"digest\":\"sha256:" + sum + "\",\"browser_download_url\":\"https://github.com/Snake98bm/pia-port-tray/releases/download/v1.0.8/PiaPortTray.exe\"}]"));
            Assert.Equal("https://github.com/Snake98bm/pia-port-tray/releases/download/v1.0.8/PiaPortTray.exe", withExe.ExeUrl);
            Assert.Equal(sum, withExe.Sha256);
            Assert.Null(u.ExeUrl);
            Assert.Null(UpdateCheck.NewerThan(mine, json("v1.0.8", ",\"assets\":[{\"name\":\"PiaPortTray.exe\",\"browser_download_url\":\"https://example.com/PiaPortTray.exe\"}]")).ExeUrl);
            Assert.Null(UpdateCheck.NewerThan(mine, json("v1.0.8", ",\"assets\":[{\"name\":\"PiaPortTray.exe\",\"digest\":\"md5:abc\",\"browser_download_url\":\"https://github.com/Snake98bm/pia-port-tray/releases/download/v1.0.8/PiaPortTray.exe\"}]")).Sha256);
            // a link that is not this project's page is never opened
            Assert.Equal(UpdateCheck.ReleasesPage, UpdateCheck.NewerThan(mine, "{\"tag_name\":\"v9.0.0\",\"html_url\":\"https://example.com/evil\"}").PageUrl);
        }

        [Fact]
        public void Api_key_never_goes_over_plain_http_to_another_computer()
        {
            Assert.True(LocalAddress.KeyMayGoTo("http://127.0.0.1:802"));
            Assert.True(LocalAddress.KeyMayGoTo("http://localhost:802"));
            Assert.True(LocalAddress.KeyMayGoTo("http://[::1]:802"));
            Assert.True(LocalAddress.KeyMayGoTo("https://192.0.2.10:802"));
            Assert.True(LocalAddress.KeyMayGoTo("https://nas.example:802"));
            Assert.False(LocalAddress.KeyMayGoTo("http://192.0.2.10:802"));
            Assert.False(LocalAddress.KeyMayGoTo("http://nas.example:802"));
            Assert.False(LocalAddress.KeyMayGoTo("ftp://127.0.0.1"));
            Assert.False(LocalAddress.KeyMayGoTo("not a url"));

            // one of this PC's own adapter addresses counts as this PC
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                foreach (var a in nic.GetIPProperties().UnicastAddresses)
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork)
                        Assert.True(LocalAddress.IsThisPc(a.Address.ToString()));

            // set by hand to HTTP on another computer: refused at once, nothing is sent
            _vpn = null;
            CheckResult r = Make(o => { o.Host = "192.0.2.10"; o.UseHttps = false; }).RunOnce();
            Assert.Equal(Level.Error, r.Level);
            Assert.Contains("not sent over plain HTTP", r.Summary);
            Assert.Empty(_qbt.Requests);
            Assert.Throws<QbtException>(() => new QbtClient("http://192.0.2.10:802", FakeQbt.Key, true));
        }

        [Fact]
        public void Ipv6_host_gets_brackets()
        {
            Assert.Equal("https://[fe80::1]:802", new SyncOptions().BaseUrl("fe80::1"));
            Assert.Equal("https://10.5.6.7:802", new SyncOptions().BaseUrl("10.5.6.7"));
        }
    }
}
