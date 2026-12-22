using System;
using System.Collections.Generic;

namespace PiaPortTray.Core
{
    public enum Level { Ok, Warn, Error }

    public sealed class CheckResult
    {
        public Level Level;
        public string Summary = "";
        public int? PiaPort;
        public int? QbtPort;
        public long? DhtNodes;
        public bool PortChanged;
        public bool Restarted;
        public bool KeyRefused;
        public DateTime When = DateTime.Now;
    }

    /// <summary>The parts of Windows the check needs, kept behind an interface so the logic can be tested.</summary>
    public interface IQbtProcess
    {
        bool IsRunning();
        TimeSpan? Uptime();
        /// <summary>Stops qBittorrent (asks it to close first when a client is given, then forces it) and starts it again.</summary>
        void Restart(IQbtClient client);
    }

    public sealed class SyncOptions
    {
        public string Host = "auto";          // "auto" = the PIA adapter's own address
        public int Port = 802;
        public bool UseHttps = true;
        public bool IgnoreCertificateErrors = true;
        public string ApiKey = "";
        public bool RestartOnNoDht = true;
        public int DhtZeroChecksBeforeRestart = 1;
        public int DhtGraceSeconds = 180;     // no DHT restart this soon after qBittorrent started
        public bool AutoFind = true;          // when the address as set fails: try HTTP/HTTPS and the other local addresses

        public bool HostIsAuto { get { return string.IsNullOrWhiteSpace(Host) || Host.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase); } }

        public string BaseUrl(string host) { return BaseUrl(host, UseHttps); }

        public string BaseUrl(string host, bool https)
        {
            string h = host.Contains(":") && !host.StartsWith("[") ? "[" + host + "]" : host; // IPv6
            return (https ? "https://" : "http://") + h + ":" + Port;
        }
    }

    /// <summary>One check: read PIA's forwarded port, make qBittorrent listen on it, restart qBittorrent when DHT is dead.</summary>
    public sealed class PortSync
    {
        readonly SyncOptions _o;
        readonly IPortSource _pia;
        readonly Func<string> _vpnAddress;
        readonly Func<string, IQbtClient> _clientFor;
        readonly IQbtProcess _proc;
        readonly Action<string> _log;
        readonly Func<string> _boundAddress;
        int _dhtZeroInARow;

        /// <summary>The address that worked last time (may differ from the settings when it was found automatically).</summary>
        public string LastGoodUrl { get; private set; }

        public PortSync(SyncOptions options, IPortSource pia, Func<string> vpnAddress, Func<string, IQbtClient> clientFor, IQbtProcess proc, Action<string> log, Func<string> boundAddress = null)
        {
            _boundAddress = boundAddress;
            _o = options; _pia = pia; _vpnAddress = vpnAddress; _clientFor = clientFor; _proc = proc; _log = log ?? (s => { });
        }

        public CheckResult RunOnce()
        {
            var r = new CheckResult();
            try { Run(r); }
            catch (QbtException ex)
            {
                r.Level = Level.Error;
                r.KeyRefused = ex.KeyRefused;
                r.Summary = ex.InnerException != null && !_proc.IsRunning() ? "qBittorrent is not running." : ex.Message;
            }
            catch (Exception ex)
            {
                r.Level = Level.Error;
                r.Summary = ex.Message;
            }
            _log(r.Summary);
            return r;
        }

        /// <summary>Addresses to try, best first. With "auto": the VPN adapter's address, then the one address
        /// qBittorrent's Web UI is tied to (when its settings name one), then this PC itself.</summary>
        public static List<string> Hosts(SyncOptions o, string host, Func<string> boundAddress)
        {
            var hosts = new List<string> { host };
            if (!o.HostIsAuto) return hosts;
            string bound = null;
            try { bound = boundAddress == null ? null : boundAddress(); } catch { }
            foreach (string h in new[] { bound, "127.0.0.1" })
                if (!string.IsNullOrWhiteSpace(h) && !hosts.Contains(h.Trim())) hosts.Add(h.Trim());
            return hosts;
        }

        void Run(CheckResult r)
        {
            bool auto = _o.HostIsAuto;
            string host = auto ? _vpnAddress() : _o.Host.Trim();
            if (string.IsNullOrEmpty(host))
            {
                r.Level = Level.Warn;
                r.Summary = "PIA is not connected (no VPN adapter address).";
                return;
            }

            PortReading reading;
            try { reading = _pia.GetForwardedPort(); }
            catch (Exception ex)
            {
                r.Level = Level.Error;
                r.Summary = "Could not run piactl: " + ex.Message;
                return;
            }
            if (reading.Port == null)
            {
                r.Level = Level.Warn;
                r.Summary = "PIA has no forwarded port (" + reading.State + ").";
                return;
            }
            int piaPort = reading.Port.Value;
            r.PiaPort = piaPort;

            List<string> hosts = Hosts(_o, host, _boundAddress);
            // An address found earlier is only tried first while it is still one of this PC's candidates (the VPN address changes).
            string remembered = LastGoodUrl;
            try { if (remembered != null && !hosts.Contains(new Uri(remembered).Host.Trim('[', ']'))) remembered = null; } catch { remembered = null; }
            Connected conn = QbtConnector.Connect(_o, hosts, _clientFor, remembered, _log);
            LastGoodUrl = conn.Url;
            IQbtClient client = conn.Client;
            try
            {
                Dictionary<string, object> prefs = conn.Preferences;
                long? current = MiniJson.GetLong(prefs, "listen_port");
                r.QbtPort = (int?)current;
                if (current != piaPort)
                {
                    client.SetListenPort(piaPort);
                    long? now = MiniJson.GetLong(client.GetPreferences(), "listen_port");
                    r.QbtPort = (int?)now;
                    if (now != piaPort)
                        throw new QbtException("qBittorrent did not take port " + piaPort + " (it still says " + now + ").");
                    r.PortChanged = true;
                    _log("qBittorrent port changed from " + current + " to " + piaPort + ".");
                }

                r.DhtNodes = MiniJson.GetLong(client.GetTransferInfo(), "dht_nodes");
                bool dhtOn = MiniJson.GetBool(prefs, "dht") != false;
                if (_o.RestartOnNoDht && dhtOn && r.DhtNodes != null && r.DhtNodes < 1)
                {
                    _dhtZeroInARow++;
                    TimeSpan? up = _proc.Uptime();
                    bool settled = up == null || up.Value.TotalSeconds >= _o.DhtGraceSeconds;
                    if (settled && _dhtZeroInARow >= Math.Max(1, _o.DhtZeroChecksBeforeRestart))
                    {
                        _log("DHT nodes: 0. Restarting qBittorrent.");
                        _proc.Restart(client);
                        _dhtZeroInARow = 0;
                        r.Restarted = true;
                        r.Level = Level.Warn;
                        r.Summary = "qBittorrent restarted because it had 0 DHT nodes. Port " + piaPort + ".";
                        return;
                    }
                    r.Level = Level.Warn;
                    r.Summary = "Port " + piaPort + ". DHT nodes: 0" + (settled ? "." : " (qBittorrent just started, waiting).");
                    return;
                }
                _dhtZeroInARow = 0;

                r.Level = Level.Ok;
                r.Summary = (r.PortChanged ? "qBittorrent port updated to " : "Port ") + piaPort + (r.PortChanged ? "." : " is already set.")
                            + (r.DhtNodes != null ? " DHT nodes: " + r.DhtNodes + "." : "");
            }
            finally
            {
                var d = client as IDisposable;
                if (d != null) d.Dispose();
            }
        }
    }
}
