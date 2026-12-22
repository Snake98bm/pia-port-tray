using System;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PiaPortTray
{
    public static class VpnAdapter
    {
        /// <summary>The IPv4 address of PIA's adapter when it is up (WireGuard "wgpia0" or the OpenVPN adapter), else null.
        /// Same match as the old script: description starts with "WireGuard" or contains "Private Internet".</summary>
        public static string FindAddress()
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                string d = nic.Description ?? "";
                string n = nic.Name ?? "";
                bool match = d.StartsWith("WireGuard", StringComparison.OrdinalIgnoreCase)
                             || d.IndexOf("Private Internet", StringComparison.OrdinalIgnoreCase) >= 0
                             || n.StartsWith("wgpia", StringComparison.OrdinalIgnoreCase);
                if (!match) continue;
                foreach (UnicastIPAddressInformation a in nic.GetIPProperties().UnicastAddresses)
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork)
                        return a.Address.ToString();
            }
            return null;
        }
    }
}
