using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Weave.Core.Net;

public static class NetworkInfo
{
    /// <summary>
    /// IPv4 addresses a phone can reach: private LAN ranges first (adapters with a gateway first),
    /// then Tailscale CGNAT (100.64.0.0/10). Skips VPN fake-IP ranges (198.18.0.0/15), link-local
    /// and Hyper-V/WSL virtual switches.
    /// </summary>
    public static IReadOnlyList<string> GetReachableAddresses()
    {
        var result = new List<(int Rank, string Ip)>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            if (ni.Name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase)) continue;

            var props = ni.GetIPProperties();
            bool hasGateway = props.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));

            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var rank = Rank(ua.Address, hasGateway);
                if (rank >= 0) result.Add((rank, ua.Address.ToString()));
            }
        }
        return result.OrderBy(r => r.Rank).Select(r => r.Ip).Distinct().ToList();
    }

    internal static int Rank(IPAddress ip, bool hasGateway)
    {
        var b = ip.GetAddressBytes();
        bool isPrivate = b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
        bool isCgnat = b[0] == 100 && b[1] is >= 64 and <= 127;
        if (isPrivate) return hasGateway ? 0 : 1;
        if (isCgnat) return 2;
        return -1; // public, link-local, 198.18/15 fake-IP, etc.
    }
}
