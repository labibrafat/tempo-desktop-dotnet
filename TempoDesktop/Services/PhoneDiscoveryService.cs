using System.Net.Http;
using System.Net.Sockets;
using TempoDesktop.Helpers;

namespace TempoDesktop.Services;

public class PhoneDiscoveryService
{
    private static readonly string[] HotspotGatewayIps = new[]
    {
        "192.168.43.1",
        "172.20.10.1",
        "192.168.49.1"
    };

    private const string MdnsHostname = "tempo-phone.local";

    public async Task<string?> DiscoverPhoneIpAsync(string storedIp = "", int port = 8765, string authToken = "")
    {
        // 1. Stored IP
        if (!string.IsNullOrWhiteSpace(storedIp))
        {
            if (await CheckSocketOpenAsync(storedIp, port, 400))
            {
                if (await PingTempoServerAsync(storedIp, port, authToken, 1200))
                    return storedIp;
            }
        }

        // 2. mDNS
        try
        {
            if (await CheckSocketOpenAsync(MdnsHostname, port, 600))
            {
                if (await PingTempoServerAsync(MdnsHostname, port, authToken, 1500))
                    return MdnsHostname;
            }
        }
        catch { }

        // 3. Hotspot IPs
        foreach (var ip in HotspotGatewayIps)
        {
            if (ip != storedIp && await CheckSocketOpenAsync(ip, port, 250))
            {
                if (await PingTempoServerAsync(ip, port, authToken, 1200))
                    return ip;
            }
        }

        // 4. Subnet Scan (/24)
        string? subnet = LanHelper.GetSubnetPrefix();
        if (string.IsNullOrEmpty(subnet))
            return null;

        var candidates = new List<string>();
        // 100-200 DHCP range first
        for (int i = 100; i <= 200; i++) candidates.Add($"{subnet}.{i}");
        // 2-99
        for (int i = 2; i <= 99; i++) candidates.Add($"{subnet}.{i}");
        // 201-254
        for (int i = 201; i <= 254; i++) candidates.Add($"{subnet}.{i}");

        candidates.Remove(storedIp);

        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        string? foundIp = null;

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = 40,
            CancellationToken = token
        };

        try
        {
            await Parallel.ForEachAsync(candidates, parallelOptions, async (ip, ct) =>
            {
                if (ct.IsCancellationRequested) return;

                if (await CheckSocketOpenAsync(ip, port, 250))
                {
                    if (await PingTempoServerAsync(ip, port, authToken, 1200))
                    {
                        Interlocked.Exchange(ref foundIp, ip);
                        cts.Cancel();
                    }
                }
            });
        }
        catch (OperationCanceledException) { }

        return foundIp;
    }

    private static async Task<bool> CheckSocketOpenAsync(string host, int port, int timeoutMs = 300)
    {
        try
        {
            using var client = new TcpClient();
            var connectTask = client.ConnectAsync(host, port);
            var completed = await Task.WhenAny(connectTask, Task.Delay(timeoutMs));
            return completed == connectTask && client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> PingTempoServerAsync(string ip, int port, string authToken, int timeoutMs = 1500)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(timeoutMs) };
            string url = $"http://{ip}:{port}/api/ping";
            var request = new HttpRequestMessage(HttpMethod.Get, url);

            if (!string.IsNullOrEmpty(authToken))
            {
                var headers = HmacSigner.SignRequest(authToken, "{}");
                foreach (var h in headers)
                {
                    request.Headers.TryAddWithoutValidation(h.Key, h.Value);
                }
            }

            using var resp = await client.SendAsync(request);
            if (resp.IsSuccessStatusCode || resp.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return true;
            }
        }
        catch { }

        return false;
    }
}
