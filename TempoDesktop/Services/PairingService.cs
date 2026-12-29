using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using QRCoder;
using TempoDesktop.Helpers;
using TempoDesktop.Models;

namespace TempoDesktop.Services;

public class PairingService : IDisposable
{
    private const int DefaultPairingCallbackPort = 8766;
    private const int MaxHeaderBytes = 8192;
    private const int MaxBodyBytes = 16384;
    private const long MaxTimestampDriftSeconds = 120;
    private const int MaxSeenNonces = 500;
    private const int MaxConcurrentConnections = 8;
    private const int RateLimitMaxRequests = 20;
    private const long RateLimitWindowSeconds = 60;
    private const int MaxTrackedRateLimitIps = 50;

    private static readonly HttpClient ProbeHttpClient = new() { Timeout = TimeSpan.FromMilliseconds(700) };

    private readonly ConfigService _configService;
    private readonly int _callbackPort;
    private readonly ConcurrentDictionary<string, long> _seenNonces = new();
    private readonly SemaphoreSlim _connectionSlots = new(MaxConcurrentConnections, MaxConcurrentConnections);
    private readonly ConcurrentDictionary<string, Queue<long>> _rateLimitWindows = new(StringComparer.Ordinal);

    private TcpListener? _tcpListener;
    private CancellationTokenSource? _listenerCts;
    private CancellationTokenSource? _probeCts;
    private ECDiffieHellman? _ecdhKeyPair;
    private bool _isListening;
    private int _pairingCompleted;

    public string CurrentToken { get; private set; } = "";
    public string CurrentPublicKeyBase64Url { get; private set; } = "";
    public bool UseLegacyV2 { get; private set; }
    public int CallbackPort => _callbackPort;

    public event Action<string>? PairingSucceeded;

    public PairingService(ConfigService configService, int callbackPort = DefaultPairingCallbackPort)
    {
        _configService = configService;
        _callbackPort = callbackPort;
        PrepareSessionMaterial(useLegacyV2: false);
    }

    private void PrepareSessionMaterial(bool useLegacyV2)
    {
        _ecdhKeyPair?.Dispose();
        _ecdhKeyPair = null;
        CurrentPublicKeyBase64Url = "";
        CurrentToken = "";
        UseLegacyV2 = useLegacyV2;
        Interlocked.Exchange(ref _pairingCompleted, 0);
        _seenNonces.Clear();
        _rateLimitWindows.Clear();

        if (useLegacyV2)
        {
            byte[] bytes = new byte[32];
            RandomNumberGenerator.Fill(bytes);
            CurrentToken = Convert.ToHexString(bytes).ToLowerInvariant();
        }
        else
        {
            _ecdhKeyPair = EcdhHelper.GenerateKeyPair();
            CurrentPublicKeyBase64Url = EcdhHelper.ExportPublicKeySec1Base64Url(_ecdhKeyPair);
        }
    }

    public void GenerateNewToken()
    {
        PrepareSessionMaterial(useLegacyV2: UseLegacyV2);
    }

    /// <summary>
    /// Prepares a fresh pairing session and starts listening WITHOUT wiping an existing
    /// paired session in config.json until pairing actually succeeds.
    /// </summary>
    public void PrepareForPairing(bool useLegacyV2 = false)
    {
        StopPairingListener();
        PrepareSessionMaterial(useLegacyV2);
        StartPairingListener();
    }

    public string GetQrPayload()
    {
        string lanIp = LanHelper.GetLanIp();
        if (UseLegacyV2)
        {
            return JsonSerializer.Serialize(new
            {
                token = CurrentToken,
                ip = lanIp,
                port = _callbackPort,
                device_name = _configService.Config.DesktopName,
                v = 2
            });
        }

        return JsonSerializer.Serialize(new
        {
            pub_key = CurrentPublicKeyBase64Url,
            ip = lanIp,
            port = _callbackPort,
            device_name = _configService.Config.DesktopName,
            v = 3
        });
    }

    public BitmapSource GenerateQrCodeBitmap()
    {
        string payload = GetQrPayload();
        using var qrGenerator = new QRCodeGenerator();
        using var qrData = qrGenerator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        using var pngByteQr = new PngByteQRCode(qrData);
        byte[] qrBytes = pngByteQr.GetGraphic(20);

        var bitmap = new BitmapImage();
        using var stream = new MemoryStream(qrBytes);
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    public PairingInfo GetPairingInfo()
    {
        string lanIp = LanHelper.GetLanIp();
        return new PairingInfo
        {
            Token = UseLegacyV2 ? CurrentToken : CurrentPublicKeyBase64Url,
            DesktopIp = lanIp,
            DesktopPort = _callbackPort,
            QrPayload = GetQrPayload(),
            Paired = _configService.Config.IsPaired,
            DetectedPhoneIp = _configService.Config.PhoneIp
        };
    }

    public void StartPairingListener()
    {
        if (_isListening) return;
        _isListening = true;

        try
        {
            _listenerCts = new CancellationTokenSource();
            _tcpListener = new TcpListener(IPAddress.Any, _callbackPort);
            _tcpListener.ExclusiveAddressUse = true;
            _tcpListener.Start();
            _ = RunTcpListenerLoopAsync(_tcpListener, _listenerCts.Token);
            Console.WriteLine($"[Pairing] TcpListener started on port {_callbackPort} ({(UseLegacyV2 ? "v2 compat" : "v3 ECDH")})");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Pairing] Callback listener failed to start: {ex.Message}");
        }

        // Only run the active subnet probe in legacy v2 mode; v3 ECDH requires the phone's pub_key in callback
        if (UseLegacyV2 && !string.IsNullOrEmpty(CurrentToken))
        {
            _probeCts = new CancellationTokenSource();
            _ = RunActiveProbeLoopAsync(_probeCts.Token);
        }
    }

    private async Task RunTcpListenerLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (_isListening && !ct.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(ct);
                if (!_connectionSlots.Wait(0))
                {
                    try { client.Close(); } catch { }
                    client.Dispose();
                    continue;
                }
                _ = ProcessTcpClientWithSlotAsync(client);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                if (!_isListening) break;
                Console.WriteLine($"[Pairing] Accept client error: {ex.Message}");
            }
        }
    }

    private async Task ProcessTcpClientWithSlotAsync(TcpClient client)
    {
        try
        {
            await ProcessTcpClientAsync(client);
        }
        finally
        {
            try { _connectionSlots.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private bool IsRateLimited(string remoteIp)
    {
        long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long cutoff = nowSec - RateLimitWindowSeconds;

        if (_rateLimitWindows.Count >= MaxTrackedRateLimitIps && !_rateLimitWindows.ContainsKey(remoteIp))
        {
            foreach (var kv in _rateLimitWindows)
            {
                lock (kv.Value)
                {
                    while (kv.Value.Count > 0 && kv.Value.Peek() <= cutoff)
                        kv.Value.Dequeue();
                    if (kv.Value.Count == 0)
                        _rateLimitWindows.TryRemove(kv.Key, out _);
                }
            }

            if (_rateLimitWindows.Count >= MaxTrackedRateLimitIps)
                return true;
        }

        var queue = _rateLimitWindows.GetOrAdd(remoteIp, _ => new Queue<long>());
        lock (queue)
        {
            while (queue.Count > 0 && queue.Peek() <= cutoff)
                queue.Dequeue();

            if (queue.Count >= RateLimitMaxRequests)
                return true;

            queue.Enqueue(nowSec);
            return false;
        }
    }

    internal async Task ProcessTcpClientAsync(TcpClient client)
    {
        using (client)
        {
            using var ioCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var ct = ioCts.Token;

            try
            {
                string remoteIp = "";
                if (client.Client.RemoteEndPoint is IPEndPoint ep)
                {
                    var addr = ep.Address.IsIPv4MappedToIPv6 ? ep.Address.MapToIPv4() : ep.Address;
                    remoteIp = addr.ToString();
                }

                // Reject non-LAN callers
                if (!LanHelper.IsLocalOrPrivateIpv4(remoteIp))
                {
                    Console.WriteLine($"[Pairing] Rejecting non-local pairing callback from {remoteIp}");
                    return;
                }

                using var stream = client.GetStream();

                // Read HTTP headers with strict cap & timeout
                byte[] headerBuffer = new byte[MaxHeaderBytes];
                int totalBytesRead = 0;
                int headerEndIndex = -1;

                while (totalBytesRead < headerBuffer.Length)
                {
                    int n = await stream.ReadAsync(headerBuffer.AsMemory(totalBytesRead, headerBuffer.Length - totalBytesRead), ct);
                    if (n <= 0) break;
                    totalBytesRead += n;

                    for (int i = 0; i <= totalBytesRead - 4; i++)
                    {
                        if (headerBuffer[i] == '\r' && headerBuffer[i + 1] == '\n' &&
                            headerBuffer[i + 2] == '\r' && headerBuffer[i + 3] == '\n')
                        {
                            headerEndIndex = i + 4;
                            break;
                        }
                    }
                    if (headerEndIndex >= 0) break;
                }

                if (headerEndIndex < 0)
                {
                    await SendJsonResponseAsync(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"invalid_request\"}", ct);
                    return;
                }

                string headerText = Encoding.ASCII.GetString(headerBuffer, 0, headerEndIndex);
                string[] headerLines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                if (headerLines.Length == 0)
                {
                    await SendJsonResponseAsync(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"empty_request\"}", ct);
                    return;
                }

                string[] requestParts = headerLines[0].Split(' ');
                if (requestParts.Length < 2)
                {
                    await SendJsonResponseAsync(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"malformed_request_line\"}", ct);
                    return;
                }

                string method = requestParts[0].ToUpperInvariant();
                string path = requestParts[1].Split('?')[0];

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < headerLines.Length; i++)
                {
                    int colon = headerLines[i].IndexOf(':');
                    if (colon <= 0) continue;
                    string key = headerLines[i][..colon].Trim();
                    string val = headerLines[i][(colon + 1)..].Trim();
                    headers[key] = val;
                }

                if (IsRateLimited(remoteIp))
                {
                    await SendJsonResponseAsync(stream, 429, "Too Many Requests", "{\"ok\":false,\"error\":\"rate_limited\"}", ct);
                    return;
                }

                if (method == "OPTIONS")
                {
                    // No wildcard CORS headers
                    byte[] resp = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 204 No Content\r\n" +
                        "Connection: close\r\n" +
                        "Content-Length: 0\r\n\r\n");
                    await stream.WriteAsync(resp, ct);
                    await stream.FlushAsync(ct);
                    return;
                }

                if (method != "POST" ||
                    !(path.Equals("/api/pair/confirm", StringComparison.OrdinalIgnoreCase) ||
                      path.Equals("/api/pair", StringComparison.OrdinalIgnoreCase)))
                {
                    await SendJsonResponseAsync(stream, 404, "Not Found", "{\"ok\":false,\"error\":\"not_found\"}", ct);
                    return;
                }

                if (!headers.TryGetValue("Content-Length", out string? clStr) ||
                    !int.TryParse(clStr, out int contentLength) ||
                    contentLength <= 0)
                {
                    await SendJsonResponseAsync(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"invalid_content_length\"}", ct);
                    return;
                }

                if (contentLength > MaxBodyBytes)
                {
                    await SendJsonResponseAsync(stream, 413, "Payload Too Large", "{\"ok\":false,\"error\":\"payload_too_large\"}", ct);
                    return;
                }

                byte[] bodyBytes = new byte[contentLength];
                int bodyAlreadyRead = totalBytesRead - headerEndIndex;
                if (bodyAlreadyRead > 0)
                {
                    int toCopy = Math.Min(bodyAlreadyRead, contentLength);
                    Buffer.BlockCopy(headerBuffer, headerEndIndex, bodyBytes, 0, toCopy);
                }

                int currentBodyBytes = Math.Min(bodyAlreadyRead, contentLength);
                while (currentBodyBytes < contentLength)
                {
                    int n = await stream.ReadAsync(bodyBytes.AsMemory(currentBodyBytes, contentLength - currentBodyBytes), ct);
                    if (n <= 0) break;
                    currentBodyBytes += n;
                }

                if (currentBodyBytes != contentLength)
                {
                    await SendJsonResponseAsync(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"incomplete_body\"}", ct);
                    return;
                }

                string body = Encoding.UTF8.GetString(bodyBytes);

                string phoneIp = remoteIp;
                int phonePort = 8765;
                string deviceName = "Android Phone";
                string? phonePubKeyStr = null;

                try
                {
                    using var doc = JsonDocument.Parse(body);
                    var root = doc.RootElement;

                    if (root.TryGetProperty("phone_ip", out var pip) && pip.ValueKind == JsonValueKind.String)
                    {
                        string? pipStr = pip.GetString()?.Trim();
                        if (LanHelper.IsSafeSyncTarget(pipStr, 8765) && pipStr != "127.0.0.1")
                        {
                            phoneIp = pipStr!;
                        }
                    }

                    if (root.TryGetProperty("phone_port", out var pp) && pp.TryGetInt32(out int parsedPort))
                    {
                        if (parsedPort is < 1 or > 65535)
                        {
                            await SendJsonResponseAsync(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"invalid_port\"}", ct);
                            return;
                        }
                        phonePort = parsedPort;
                    }

                    if (root.TryGetProperty("device_name", out var dn) && dn.ValueKind == JsonValueKind.String)
                    {
                        string? dnStr = dn.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(dnStr))
                        {
                            deviceName = dnStr.Length > 100 ? dnStr[..100] : dnStr;
                        }
                    }

                    if (root.TryGetProperty("phone_pub_key", out var pk) && pk.ValueKind == JsonValueKind.String)
                    {
                        phonePubKeyStr = pk.GetString()?.Trim();
                    }
                }
                catch
                {
                    await SendJsonResponseAsync(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"invalid_json\"}", ct);
                    return;
                }

                // Determine expected auth token
                string expectedToken;
                if (UseLegacyV2)
                {
                    expectedToken = CurrentToken;
                }
                else
                {
                    if (_ecdhKeyPair == null || string.IsNullOrEmpty(phonePubKeyStr))
                    {
                        await SendJsonResponseAsync(stream, 401, "Unauthorized", "{\"ok\":false,\"error\":\"missing_public_key\"}", ct);
                        return;
                    }

                    using var remotePubKey = EcdhHelper.ImportPublicKeySec1Base64Url(phonePubKeyStr);
                    if (remotePubKey == null)
                    {
                        await SendJsonResponseAsync(stream, 401, "Unauthorized", "{\"ok\":false,\"error\":\"invalid_public_key\"}", ct);
                        return;
                    }

                    expectedToken = EcdhHelper.DeriveAuthToken(_ecdhKeyPair, remotePubKey);
                }

                // Authenticate Bearer token + timestamp + nonce + HMAC-SHA256 signature
                if (!AuthenticateCallback(headers, body, expectedToken))
                {
                    Console.WriteLine($"[Pairing] Rejected unauthenticated pairing callback from {remoteIp}");
                    await SendJsonResponseAsync(stream, 401, "Unauthorized", "{\"ok\":false,\"error\":\"unauthorized\"}", ct);
                    return;
                }

                if (Interlocked.CompareExchange(ref _pairingCompleted, 1, 0) != 0)
                {
                    await SendJsonResponseAsync(stream, 409, "Conflict", "{\"ok\":false,\"error\":\"already_paired\"}", ct);
                    return;
                }

                CurrentToken = expectedToken;

                _configService.Update(c =>
                {
                    c.Paired = true;
                    c.PhoneIp = phoneIp;
                    c.PhonePort = phonePort;
                    c.AuthToken = expectedToken;
                    c.PhoneDeviceName = deviceName;
                });

                string responseJson = JsonSerializer.Serialize(new
                {
                    ok = true,
                    device_name = _configService.Config.DesktopName
                });
                await SendJsonResponseAsync(stream, 200, "OK", responseJson, ct);

                Console.WriteLine($"[Pairing] Authenticated pairing succeeded with {deviceName} ({phoneIp}:{phonePort}) via {(UseLegacyV2 ? "v2" : "v3 ECDH")}!");
                StopPairingListener();
                PairingSucceeded?.Invoke(deviceName);
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("[Pairing] Client connection timed out.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Pairing] Error handling TCP client: {ex.Message}");
            }
        }
    }

    private bool AuthenticateCallback(Dictionary<string, string> headers, string body, string expectedToken)
    {
        if (string.IsNullOrEmpty(expectedToken))
            return false;

        if (!headers.TryGetValue("Authorization", out string? authHeader) ||
            !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return false;

        string providedToken = authHeader["Bearer ".Length..].Trim();
        if (!HmacSigner.ConstantTimeEquals(expectedToken, providedToken))
            return false;

        if (!headers.TryGetValue("X-Tempo-Signature", out string? signature) ||
            string.IsNullOrWhiteSpace(signature))
            return false;

        if (!headers.TryGetValue("X-Tempo-Timestamp", out string? timestampStr) ||
            !long.TryParse(timestampStr, out long timestamp))
            return false;

        long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (Math.Abs(nowSec - timestamp) > MaxTimestampDriftSeconds)
            return false;

        if (!headers.TryGetValue("X-Tempo-Nonce", out string? nonce) ||
            string.IsNullOrWhiteSpace(nonce) ||
            nonce.Length > 64)
            return false;

        string trimmedNonce = nonce.Trim();
        if (_seenNonces.ContainsKey(trimmedNonce))
            return false;

        // Verify HMAC signature BEFORE recording the nonce so unauthenticated probes cannot pollute _seenNonces
        string signedMessage = $"{body}\n{timestampStr.Trim()}\n{trimmedNonce}";
        if (!HmacSigner.VerifySignature(expectedToken, signedMessage, signature))
            return false;

        if (_seenNonces.Count >= MaxSeenNonces)
        {
            long cutoff = nowSec - MaxTimestampDriftSeconds;
            foreach (var kv in _seenNonces)
            {
                if (kv.Value < cutoff)
                    _seenNonces.TryRemove(kv.Key, out _);
            }

            if (_seenNonces.Count >= MaxSeenNonces)
                return false;
        }

        return _seenNonces.TryAdd(trimmedNonce, nowSec);
    }

    private static async Task SendJsonResponseAsync(NetworkStream stream, int statusCode, string reason, string json, CancellationToken ct)
    {
        byte[] respBody = Encoding.UTF8.GetBytes(json);
        string respHeaders =
            $"HTTP/1.1 {statusCode} {reason}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            "X-Content-Type-Options: nosniff\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n" +
            $"Content-Length: {respBody.Length}\r\n\r\n";

        byte[] respHead = Encoding.ASCII.GetBytes(respHeaders);
        await stream.WriteAsync(respHead, ct);
        await stream.WriteAsync(respBody, ct);
        await stream.FlushAsync(ct);
    }

    public async Task<bool> ProbePhonePairedAsync()
    {
        if (!UseLegacyV2 || string.IsNullOrEmpty(CurrentToken)) return false;
        if (Volatile.Read(ref _pairingCompleted) == 1 || (_configService.Config.IsPaired && HmacSigner.ConstantTimeEquals(_configService.Config.AuthToken, CurrentToken)))
            return true;

        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(_configService.Config.PhoneIp) && LanHelper.IsLocalOrPrivateIpv4(_configService.Config.PhoneIp))
            candidates.Add(_configService.Config.PhoneIp.Trim());

        string? subnet = LanHelper.GetSubnetPrefix();
        if (!string.IsNullOrEmpty(subnet))
        {
            for (int i = 2; i <= 254; i++)
            {
                candidates.Add($"{subnet}.{i}");
            }
        }

        using var cts = new CancellationTokenSource();
        int foundFlag = 0;

        try
        {
            await Parallel.ForEachAsync(candidates, new ParallelOptions { MaxDegreeOfParallelism = 40, CancellationToken = cts.Token }, async (ip, ct) =>
            {
                if (Volatile.Read(ref foundFlag) == 1 || ct.IsCancellationRequested) return;

                try
                {
                    string url = $"http://{ip}:8765/api/ping";
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    var headers = HmacSigner.SignRequest(CurrentToken, "{}");
                    foreach (var h in headers)
                    {
                        if (h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                        req.Headers.TryAddWithoutValidation(h.Key, h.Value);
                    }

                    using var resp = await ProbeHttpClient.SendAsync(req, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                        if (doc.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean())
                        {
                            if (Interlocked.CompareExchange(ref _pairingCompleted, 1, 0) == 0)
                            {
                                Interlocked.Exchange(ref foundFlag, 1);
                                cts.Cancel();

                                string deviceName = doc.RootElement.TryGetProperty("device_name", out var dn)
                                    ? dn.GetString() ?? "Android Phone"
                                    : "Android Phone";

                                _configService.Update(c =>
                                {
                                    c.Paired = true;
                                    c.PhoneIp = ip;
                                    c.PhonePort = 8765;
                                    c.AuthToken = CurrentToken;
                                    c.PhoneDeviceName = deviceName;
                                });

                                Console.WriteLine($"[Pairing] Actively verified v2 pairing with {deviceName} ({ip}:8765)!");
                                StopPairingListener();
                                PairingSucceeded?.Invoke(deviceName);
                            }
                        }
                    }
                }
                catch { }
            });
        }
        catch (OperationCanceledException) { }

        return Volatile.Read(ref foundFlag) == 1;
    }

    private async Task RunActiveProbeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && Volatile.Read(ref _pairingCompleted) == 0 && UseLegacyV2)
        {
            try
            {
                await Task.Delay(1500, ct);
                if (await ProbePhonePairedAsync())
                {
                    break;
                }
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    public void StopPairingListener()
    {
        _isListening = false;
        _probeCts?.Cancel();
        _probeCts?.Dispose();
        _probeCts = null;

        _listenerCts?.Cancel();
        _listenerCts?.Dispose();
        _listenerCts = null;

        if (_tcpListener != null)
        {
            try { _tcpListener.Stop(); } catch { }
            _tcpListener = null;
        }
    }

    public void Dispose()
    {
        StopPairingListener();
        _ecdhKeyPair?.Dispose();
        _ecdhKeyPair = null;
        _connectionSlots.Dispose();
    }
}
