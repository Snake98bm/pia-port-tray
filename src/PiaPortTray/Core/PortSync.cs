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

        public string BaseUrl(string host)
        {
            string h = host.Contains(":") && !host.StartsWith("[") ? "[" + host + "]" : host; // IPv6
            return (UseHttps ? "https://" : "http://") + h + ":" + Port;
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
        int _dhtZeroInARow;

        public PortSync(SyncOptions options, IPortSource pia, Func<string> vpnAddress, Func<string, IQbtClient> clientFor, IQbtProcess proc, Action<string> log)
        {
            _o = options; _pia = pia; _vpnAddress = vpnAddress; _clientFor = clientFor; _proc = proc; _log = log ?? (s => { });
        }

        public CheckResult RunOnce()
        {
            var r = new CheckResult();
            try { Run(r); }
            catch (QbtException ex)
            {
                r.Level = Level.Error;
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

        void Run(CheckResult r)
        {
            bool auto = string.IsNullOrWhiteSpace(_o.Host) || _o.Host.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase);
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

            IQbtClient client = _clientFor(_o.BaseUrl(host));
            try
            {
                Dictionary<string, object> prefs = client.GetPreferences();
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
