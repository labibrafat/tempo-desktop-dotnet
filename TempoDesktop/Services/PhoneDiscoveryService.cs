using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using TempoDesktop.Helpers;

namespace TempoDesktop.Services;

public class PhoneDiscoveryService
{
    private static readonly string[] HotspotGatewayIps =
    {
        "192.168.43.1",
        "172.20.10.1",
        "192.168.49.1"
    };

    private const string MdnsHostname = "tempo-phone.local";
    private static readonly HttpClient SharedHttpClient = new() { Timeout = TimeSpan.FromMilliseconds(1500) };

    public async Task<string?> DiscoverPhoneIpAsync(string storedIp = "", int port = 8765, string authToken = "")
    {
        if (port is < 1 or > 65535)
            return null;

        // 1. Stored IP
        if (!string.IsNullOrWhiteSpace(storedIp) && LanHelper.IsSafeSyncTarget(storedIp, port))
        {
            if (await CheckSocketOpenAsync(storedIp, port, 400) &&
                await PingTempoServerAsync(storedIp, port, authToken))
            {
                return storedIp;
            }
        }

        // 2. mDNS (resolve to IPv4 so we persist a numeric address)
        try
        {
            if (await CheckSocketOpenAsync(MdnsHostname, port, 600))
            {
                string resolved = await ResolveIpv4OrOriginalAsync(MdnsHostname);
                if (LanHelper.IsSafeSyncTarget(resolved, port) &&
                    await PingTempoServerAsync(resolved, port, authToken))
                {
                    return resolved;
                }
            }
        }
        catch { }

        // 3. Hotspot gateway IPs
        foreach (var ip in HotspotGatewayIps)
        {
            if (ip != storedIp && await CheckSocketOpenAsync(ip, port, 250) &&
                await PingTempoServerAsync(ip, port, authToken))
            {
                return ip;
            }
        }

        // 4. Subnet Scan (/24)
        string? subnet = LanHelper.GetSubnetPrefix();
        if (string.IsNullOrEmpty(subnet))
            return null;

        var candidates = new List<string>(253);
        for (int i = 100; i <= 200; i++) candidates.Add($"{subnet}.{i}");
        for (int i = 2; i <= 99; i++) candidates.Add($"{subnet}.{i}");
        for (int i = 201; i <= 254; i++) candidates.Add($"{subnet}.{i}");
        candidates.Remove(storedIp);

        using var cts = new CancellationTokenSource();
        string? foundIp = null;

        try
        {
            await Parallel.ForEachAsync(
                candidates,
                new ParallelOptions { MaxDegreeOfParallelism = 40, CancellationToken = cts.Token },
                async (ip, ct) =>
                {
                    if (ct.IsCancellationRequested) return;

                    if (await CheckSocketOpenAsync(ip, port, 250, ct) &&
                        await PingTempoServerAsync(ip, port, authToken, ct))
                    {
                        if (Interlocked.CompareExchange(ref foundIp, ip, null) == null)
                        {
                            cts.Cancel();
                        }
                    }
                });
        }
        catch (OperationCanceledException) { }

        return foundIp;
    }

    private static async Task<string> ResolveIpv4OrOriginalAsync(string host)
    {
        try
        {
            var addrs = await Dns.GetHostAddressesAsync(host);
            var ipv4 = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (ipv4 != null) return ipv4.ToString();
        }
        catch { }
        return host;
    }

    private static async Task<bool> CheckSocketOpenAsync(string host, int port, int timeoutMs = 300, CancellationToken outerCt = default)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
            cts.CancelAfter(timeoutMs);
            await client.ConnectAsync(host, port, cts.Token);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> PingTempoServerAsync(string ip, int port, string authToken, CancellationToken outerCt = default)
    {
        if (!LanHelper.IsSafeSyncTarget(ip, port))
            return false;

        try
        {
            string url = $"http://{ip}:{port}/api/ping";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);

            if (!string.IsNullOrEmpty(authToken))
            {
                var headers = HmacSigner.SignRequest(authToken, "{}");
                foreach (var h in headers)
                {
                    if (h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                    request.Headers.TryAddWithoutValidation(h.Key, h.Value);
                }
            }

            using var resp = await SharedHttpClient.SendAsync(request, outerCt);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(outerCt), cancellationToken: outerCt);
                return doc.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean();
            }

            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                // Verify it's actually Tempo's JSON error response, not some unrelated HTTP server
                string body = await resp.Content.ReadAsStringAsync(outerCt);
                return body.Contains("\"error\"", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { }

        return false;
    }
}
