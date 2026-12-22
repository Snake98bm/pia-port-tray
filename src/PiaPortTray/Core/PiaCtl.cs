using System;
using System.Diagnostics;
using System.Globalization;

namespace PiaPortTray.Core
{
    public sealed class PortReading
    {
        public int? Port;       // set when PIA gave a port
        public string State;    // PIA's own word when there is no port: Inactive, Attempting, Failed, Unavailable...
    }

    public interface IPortSource { PortReading GetForwardedPort(); }

    /// <summary>Reads the forwarded port from the PIA desktop app with "piactl get portforward".</summary>
    public sealed class PiaCtl : IPortSource
    {
        public const string DefaultPath = @"C:\Program Files\Private Internet Access\piactl.exe";
        readonly string _path;

        public PiaCtl(string path) { _path = string.IsNullOrWhiteSpace(path) ? DefaultPath : path.Trim(); }

        public PortReading GetForwardedPort()
        {
            var psi = new ProcessStartInfo(_path, "get portforward")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var p = Process.Start(psi))
            {
                // piactl prints one short line, so reading it all before waiting cannot block on a full pipe
                var errTask = p.StandardError.ReadToEndAsync();
                var outTask = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(20000))
                {
                    try { p.Kill(); } catch { }
                    throw new TimeoutException("piactl did not answer within 20 seconds.");
                }
                string output = outTask.GetAwaiter().GetResult();
                string err = errTask.GetAwaiter().GetResult();
                return ParseOutput(string.IsNullOrWhiteSpace(output) ? err : output);
            }
        }

        public static PortReading ParseOutput(string output)
        {
            string text = (output ?? "").Trim();
            int port;
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port >= 1 && port <= 65535)
                return new PortReading { Port = port };
            if (text.Length > 80) text = text.Substring(0, 80);
            return new PortReading { State = text.Length == 0 ? "no answer" : text };
        }
    }
}
