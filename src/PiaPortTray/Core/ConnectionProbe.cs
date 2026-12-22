using System;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PiaPortTray.Core
{
    /// <summary>After a failed request: a few quick, harmless looks at the address to say why it failed.
    /// Nothing secret is sent (no API key).</summary>
    public static class ConnectionProbe
    {
        public enum Answer { Refused, NoConnection, Http, NotHttp, Silent }

        public static string Explain(Uri baseUri, int timeoutMs = 4000)
        {
            try
            {
                bool https = baseUri.Scheme == Uri.UriSchemeHttps;
                string host = baseUri.Host.Trim('[', ']');
                Answer a = Ask(host, baseUri.Port, timeoutMs);
                string hint;
                switch (a)
                {
                    case Answer.Refused:
                        hint = "Nothing is listening on " + host + " port " + baseUri.Port + ". Check the Web UI port, and the address the Web UI is bound to in qBittorrent.";
                        break;
                    case Answer.NoConnection:
                        hint = "The connection to " + host + " port " + baseUri.Port + " got no reply at all, as if a firewall or the VPN's rules dropped it.";
                        break;
                    case Answer.Http:
                        hint = https ? "This port answers plain HTTP, not HTTPS. Untick \"Use HTTPS\" in Settings."
                                     : "qBittorrent answers on this port, but the request itself failed.";
                        break;
                    case Answer.NotHttp:
                        hint = https ? "The port is open and does not speak plain HTTP, so HTTPS looks right, but the secure connection or the answer failed."
                                     : "The port is open but does not answer plain HTTP. Tick \"Use HTTPS\" in Settings.";
                        break;
                    default:
                        hint = "The port is open but sends nothing back.";
                        break;
                }
                IPAddress ip;
                bool loopback = IPAddress.TryParse(host, out ip) && IPAddress.IsLoopback(ip);
                if (!loopback && (a == Answer.Refused || a == Answer.NoConnection))
                {
                    Answer local = Ask("127.0.0.1", baseUri.Port, Math.Min(timeoutMs, 2000));
                    if (local == Answer.Http || local == Answer.NotHttp || local == Answer.Silent)
                        hint += " The same port does answer on 127.0.0.1: set the qBittorrent address to 127.0.0.1 in Settings.";
                }
                return hint;
            }
            catch (Exception ex) { return "(The connection check itself failed: " + ex.Message + ")"; }
        }

        /// <summary>Opens the port and sends one plain HTTP request for the public "app/version" page.</summary>
        public static Answer Ask(string host, int port, int timeoutMs)
        {
            using (var tcp = new TcpClient())
            {
                try
                {
                    var connect = tcp.ConnectAsync(host, port);
                    if (!connect.Wait(timeoutMs)) return Answer.NoConnection;
                }
                catch (AggregateException ex)
                {
                    var se = ex.GetBaseException() as SocketException;
                    return se != null && se.SocketErrorCode == SocketError.ConnectionRefused ? Answer.Refused : Answer.NoConnection;
                }
                try
                {
                    tcp.ReceiveTimeout = timeoutMs;
                    tcp.SendTimeout = timeoutMs;
                    NetworkStream s = tcp.GetStream();
                    byte[] req = Encoding.ASCII.GetBytes("GET /api/v2/app/version HTTP/1.1\r\nHost: " + host + ":" + port + "\r\nConnection: close\r\n\r\n");
                    s.Write(req, 0, req.Length);
                    var buf = new byte[16];
                    int n = s.Read(buf, 0, buf.Length);
                    if (n <= 0) return Answer.NotHttp; // closed on us without a word: a TLS port does this
                    return Encoding.ASCII.GetString(buf, 0, n).StartsWith("HTTP/", StringComparison.Ordinal) ? Answer.Http : Answer.NotHttp;
                }
                catch (System.IO.IOException ex)
                {
                    var se = ex.InnerException as SocketException;
                    return se != null && se.SocketErrorCode == SocketError.TimedOut ? Answer.Silent : Answer.NotHttp;
                }
            }
        }
    }
}
