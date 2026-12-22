using System;
using System.Net;
using System.Net.NetworkInformation;

namespace PiaPortTray.Core
{
    /// <summary>Plain HTTP is not encrypted, so the API key may only travel over it inside this PC.</summary>
    public static class LocalAddress
    {
        /// <summary>True for "localhost", a loopback address, or an address one of this PC's own network adapters has.
        /// A name other than "localhost" is never counted as local: where it leads is not known without asking the network.</summary>
        public static bool IsThisPc(string host)
        {
            string h = (host ?? "").Trim().Trim('[', ']');
            if (h.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
            IPAddress ip;
            if (!IPAddress.TryParse(h, out ip)) return false;
            if (IPAddress.IsLoopback(ip)) return true;
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                    foreach (UnicastIPAddressInformation a in nic.GetIPProperties().UnicastAddresses)
                        if (a.Address.Equals(ip)) return true;
            }
            catch { /* cannot list the adapters: treat as not local */ }
            return false;
        }

        /// <summary>True when sending the API key to this address is allowed: any HTTPS address, or HTTP on this PC.</summary>
        public static bool KeyMayGoTo(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            if (u.Scheme == Uri.UriSchemeHttps) return true;
            return u.Scheme == Uri.UriSchemeHttp && IsThisPc(u.Host);
        }

        public static string Refusal(string url)
        {
            return "The API key is not sent over plain HTTP to another computer (" + url + "). Tick \"Use HTTPS\" in Settings, or use this PC's own address.";
        }
    }
}
