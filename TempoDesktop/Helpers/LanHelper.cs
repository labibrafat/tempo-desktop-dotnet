using System.Net.Sockets;

namespace TempoDesktop.Helpers;

public static class LanHelper
{
    public static string GetLanIp()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0);
            socket.Connect("8.8.8.8", 65530);
            if (socket.LocalEndPoint is System.Net.IPEndPoint endPoint)
            {
                return endPoint.Address.ToString();
            }
        }
        catch
        {
            // fallback
        }
        return "127.0.0.1";
    }

    public static string? GetSubnetPrefix()
    {
        try
        {
            string lanIp = GetLanIp();
            var parts = lanIp.Split('.');
            if (parts.Length == 4)
            {
                return $"{parts[0]}.{parts[1]}.{parts[2]}";
            }
        }
        catch
        {
        }
        return null;
    }
}
