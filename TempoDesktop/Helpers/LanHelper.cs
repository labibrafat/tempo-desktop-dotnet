using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TempoDesktop.Helpers;

public static class LanHelper
{
    private static readonly string[] VirtualKeywords =
    {
        "virtual", "vmware", "vbox", "virtualbox", "hyper-v", "vethernet",
        "wsl", "docker", "tailscale", "zerotier", "wireguard", "tun", "tap",
        "nordlynx", "proton", "hamachi", "radmin", "bluetooth"
    };

    public static string GetLanIp()
    {
        // Prefer an active, non-virtual Ethernet/Wi-Fi IPv4 interface with a private RFC1918 address
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .Where(n => n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet)
                .Where(n => !IsVirtualInterface(n))
                .OrderByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 1 : 0)
                .ToList();

            foreach (var iface in interfaces)
            {
                var props = iface.GetIPProperties();
                bool hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                if (!hasGateway) continue;

                foreach (var unicast in props.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivateRfc1918(unicast.Address))
                    {
                        return unicast.Address.ToString();
                    }
                }
            }
        }
        catch { }

        // Fallback: UDP routing probe
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0);
            socket.Connect("8.8.8.8", 65530);
            if (socket.LocalEndPoint is IPEndPoint endPoint && !IPAddress.IsLoopback(endPoint.Address))
            {
                return endPoint.Address.ToString();
            }
        }
        catch { }

        return "127.0.0.1";
    }

    public static string? GetSubnetPrefix()
    {
        try
        {
            string lanIp = GetLanIp();
            if (lanIp == "127.0.0.1") return null;
            var parts = lanIp.Split('.');
            if (parts.Length == 4)
            {
                return $"{parts[0]}.{parts[1]}.{parts[2]}";
            }
        }
        catch { }
        return null;
    }

    public static bool IsLocalOrPrivateIpv4(string? ipStr)
    {
        if (string.IsNullOrWhiteSpace(ipStr))
            return false;

        if (!IPAddress.TryParse(ipStr.Trim(), out var ip))
            return false;

        // Unwrap IPv4-mapped IPv6 addresses (e.g. ::ffff:192.168.1.50)
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        if (ip.AddressFamily != AddressFamily.InterNetwork)
            return false;

        byte[] b = ip.GetAddressBytes();
        if (b[0] == 127) return true;                            // 127.0.0.0/8 loopback
        if (b[0] == 169 && b[1] == 254) return true;             // 169.254.0.0/16 link-local
        return IsPrivateRfc1918(ip);
    }

    public static bool IsSafeSyncTarget(string? ipStr, int port)
    {
        if (port is < 1 or > 65535)
            return false;

        if (string.IsNullOrWhiteSpace(ipStr))
            return false;

        if (!IPAddress.TryParse(ipStr.Trim(), out var ip))
            return false;

        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        if (ip.AddressFamily != AddressFamily.InterNetwork)
            return false;

        byte[] b = ip.GetAddressBytes();
        // Explicitly block cloud instance metadata IP
        if (b[0] == 169 && b[1] == 254 && b[2] == 169 && b[3] == 254)
            return false;

        if (b[0] == 127) return true;                            // 127.0.0.0/8 loopback
        if (b[0] == 169 && b[1] == 254) return true;             // 169.254.0.0/16 link-local
        return IsPrivateRfc1918(ip);
    }

    private static bool IsPrivateRfc1918(IPAddress ip)
    {
        byte[] b = ip.GetAddressBytes();
        if (b[0] == 10) return true;                             // 10.0.0.0/8
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true; // 172.16.0.0/12
        if (b[0] == 192 && b[1] == 168) return true;             // 192.168.0.0/16
        return false;
    }

    private static bool IsVirtualInterface(NetworkInterface iface)
    {
        string combined = $"{iface.Name} {iface.Description}".ToLowerInvariant();
        return VirtualKeywords.Any(k => combined.Contains(k, StringComparison.Ordinal));
    }
}
