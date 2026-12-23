using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PiaPortTray.Core;

namespace PiaPortTray
{
    public static class VpnAdapter
    {
        /// <summary>The IPv4 address of PIA's adapter when it is up, else null. Which adapter is PIA's is decided by
        /// WinRules.PickVpnAdapter: PIA's own names first, a lone WireGuard tunnel second, never a guess between several.</summary>
        public static string FindAddress()
        {
            var names = new List<string>();
            var descriptions = new List<string>();
            var addresses = new List<string>();
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                string ip = null;
                foreach (UnicastIPAddressInformation a in nic.GetIPProperties().UnicastAddresses)
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork) { ip = a.Address.ToString(); break; }
                if (ip == null) continue;
                names.Add(nic.Name);
                descriptions.Add(nic.Description);
                addresses.Add(ip);
            }
            int i = WinRules.PickVpnAdapter(names, descriptions);
            return i < 0 ? null : addresses[i];
        }
    }
}
