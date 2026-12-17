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
    private const int PairingCallbackPort = 8766;
    private readonly ConfigService _configService;
    private TcpListener? _tcpListener;
    private CancellationTokenSource? _listenerCts;
    private CancellationTokenSource? _probeCts;
    private bool _isListening;

    public string CurrentToken { get; private set; } = "";
    public event Action<string>? PairingSucceeded;

    public PairingService(ConfigService configService)
    {
        _configService = configService;
        GenerateNewToken();
    }

    public void GenerateNewToken()
    {
        byte[] bytes = new byte[32];
        RandomNumberGenerator.Fill(bytes);
        CurrentToken = Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public void PrepareForPairing()
    {
        StopPairingListener();
        GenerateNewToken();
        _configService.Update(c =>
        {
            c.Paired = false;
            c.AuthToken = "";
        });
        StartPairingListener();
    }

    public string GetQrPayload()
    {
        string lanIp = LanHelper.GetLanIp();
        var payload = new
        {
            token = CurrentToken,
            ip = lanIp,
            port = PairingCallbackPort,
            device_name = _configService.Config.DesktopName,
            v = 2
        };
        return JsonSerializer.Serialize(payload);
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
            Token = CurrentToken,
            DesktopIp = lanIp,
            DesktopPort = PairingCallbackPort,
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
            _tcpListener = new TcpListener(IPAddress.Any, PairingCallbackPort);
            _tcpListener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _tcpListener.Start();
            _ = RunTcpListenerLoopAsync(_tcpListener, _listenerCts.Token);
            Console.WriteLine($"[Pairing] Native TcpListener started on port {PairingCallbackPort}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Pairing] Callback listener failed to start: {ex.Message}");
        }

        // Start active probe loop across local subnet
        _probeCts = new CancellationTokenSource();
        _ = RunActiveProbeLoopAsync(_probeCts.Token);
    }

    private async Task RunTcpListenerLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (_isListening && !ct.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(ct);
                _ = ProcessTcpClientAsync(client);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                if (!_isListening) break;
                Console.WriteLine($"[Pairing] Accept client error: {ex.Message}");
            }
        }
    }

    private async Task ProcessTcpClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var stream = client.GetStream();
                stream.ReadTimeout = 5000;
                stream.WriteTimeout = 5000;

                // Read HTTP request header bytes
                byte[] headerBuffer = new byte[8192];
                int totalBytesRead = 0;
                int headerEndIndex = -1;

                while (totalBytesRead < headerBuffer.Length)
                {
                    int n = await stream.ReadAsync(headerBuffer.AsMemory(totalBytesRead, headerBuffer.Length - totalBytesRead));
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

                if (headerEndIndex < 0) return;

                string headerText = Encoding.ASCII.GetString(headerBuffer, 0, headerEndIndex);
                string[] headerLines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                if (headerLines.Length == 0) return;

                string requestLine = headerLines[0];
                string[] parts = requestLine.Split(' ');
                if (parts.Length < 2) return;
                string method = parts[0].ToUpperInvariant();
                string path = parts[1];

                int contentLength = 0;
                for (int i = 1; i < headerLines.Length; i++)
                {
                    if (headerLines[i].StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    {
                        int.TryParse(headerLines[i]["Content-Length:".Length..].Trim(), out contentLength);
                    }
                }

                if (method == "OPTIONS")
                {
                    byte[] opt = Encoding.UTF8.GetBytes(
                        "HTTP/1.1 200 OK\r\n" +
                        "Access-Control-Allow-Origin: *\r\n" +
                        "Access-Control-Allow-Methods: POST, GET, OPTIONS\r\n" +
                        "Access-Control-Allow-Headers: *\r\n" +
                        "Connection: close\r\n" +
                        "Content-Length: 0\r\n\r\n");
                    await stream.WriteAsync(opt);
                    await stream.FlushAsync();
                    return;
                }

                // Read exact body bytes
                byte[] bodyBytes = new byte[contentLength];
                int bodyBytesAlreadyRead = totalBytesRead - headerEndIndex;
                if (bodyBytesAlreadyRead > 0)
                {
                    int toCopy = Math.Min(bodyBytesAlreadyRead, contentLength);
                    Array.Copy(headerBuffer, headerEndIndex, bodyBytes, 0, toCopy);
                }

                int currentBodyBytes = Math.Min(bodyBytesAlreadyRead, contentLength);
                while (currentBodyBytes < contentLength)
                {
                    int n = await stream.ReadAsync(bodyBytes.AsMemory(currentBodyBytes, contentLength - currentBodyBytes));
                    if (n <= 0) break;
                    currentBodyBytes += n;
                }

                string body = Encoding.UTF8.GetString(bodyBytes, 0, currentBodyBytes);

                if (path.StartsWith("/api/pair/confirm", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("/api/pair", StringComparison.OrdinalIgnoreCase))
                {
                    string remoteIp = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString();
                    string phoneIp = remoteIp;
                    int phonePort = 8765;
                    string deviceName = "Android Phone";

                    if (!string.IsNullOrEmpty(body))
                    {
                        try
                        {
                            using var doc = JsonDocument.Parse(body);
                            if (doc.RootElement.TryGetProperty("phone_ip", out var pip))
                            {
                                string? pipStr = pip.GetString();
                                if (!string.IsNullOrWhiteSpace(pipStr) && pipStr != "127.0.0.1")
                                {
                                    phoneIp = pipStr.Trim();
                                }
                            }
                            if (doc.RootElement.TryGetProperty("phone_port", out var pp))
                            {
                                phonePort = pp.GetInt32();
                            }
                            if (doc.RootElement.TryGetProperty("device_name", out var dn))
                            {
                                deviceName = dn.GetString() ?? "Android Phone";
                            }
                        }
                        catch { }
                    }

                    _configService.Update(c =>
                    {
                        c.Paired = true;
                        c.PhoneIp = phoneIp;
                        c.PhonePort = phonePort;
                        c.AuthToken = CurrentToken;
                        c.PhoneDeviceName = deviceName;
                    });

                    string responseJson = "{\"ok\":true,\"device_name\":\"Windows PC\"}";
                    byte[] respBody = Encoding.UTF8.GetBytes(responseJson);

                    string respHeaders =
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: application/json; charset=utf-8\r\n" +
                        "Access-Control-Allow-Origin: *\r\n" +
                        "Access-Control-Allow-Methods: POST, GET, OPTIONS\r\n" +
                        "Access-Control-Allow-Headers: *\r\n" +
                        "Connection: close\r\n" +
                        $"Content-Length: {respBody.Length}\r\n\r\n";

                    byte[] respHead = Encoding.UTF8.GetBytes(respHeaders);
                    await stream.WriteAsync(respHead);
                    await stream.WriteAsync(respBody);
                    await stream.FlushAsync();

                    Console.WriteLine($"[Pairing] Paired successfully with {deviceName} ({phoneIp}:{phonePort}) via TcpListener!");
                    StopPairingListener();
                    PairingSucceeded?.Invoke(deviceName);
                    return;
                }

                // Default 404
                byte[] notFound = Encoding.UTF8.GetBytes("HTTP/1.1 404 Not Found\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
                await stream.WriteAsync(notFound);
                await stream.FlushAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Pairing] Error handling TCP client: {ex.Message}");
            }
        }
    }

    public async Task<bool> ProbePhonePairedAsync()
    {
        if (_configService.Config.IsPaired && _configService.Config.AuthToken == CurrentToken) return true;

        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(_configService.Config.PhoneIp))
            candidates.Add(_configService.Config.PhoneIp.Trim());

        string? subnet = LanHelper.GetSubnetPrefix();
        if (!string.IsNullOrEmpty(subnet))
        {
            for (int i = 2; i <= 254; i++)
            {
                candidates.Add($"{subnet}.{i}");
            }
        }

        using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(700) };
        using var cts = new CancellationTokenSource();
        bool found = false;

        try
        {
            await Parallel.ForEachAsync(candidates, new ParallelOptions { MaxDegreeOfParallelism = 40, CancellationToken = cts.Token }, async (ip, ct) =>
            {
                if (found || ct.IsCancellationRequested) return;

                try
                {
                    string url = $"http://{ip}:8765/api/ping";
                    var req = new HttpRequestMessage(HttpMethod.Get, url);
                    var headers = HmacSigner.SignRequest(CurrentToken, "{}");
                    foreach (var h in headers)
                    {
                        if (h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                        req.Headers.TryAddWithoutValidation(h.Key, h.Value);
                    }

                    using var resp = await client.SendAsync(req, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                        if (doc.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean())
                        {
                            found = true;
                            cts.Cancel();

                            string deviceName = doc.RootElement.TryGetProperty("device_name", out var dn) ? dn.GetString() ?? "Android Phone" : "Android Phone";

                            _configService.Update(c =>
                            {
                                c.Paired = true;
                                c.PhoneIp = ip;
                                c.PhonePort = 8765;
                                c.AuthToken = CurrentToken;
                                c.PhoneDeviceName = deviceName;
                            });

                            Console.WriteLine($"[Pairing] Actively verified pairing with {deviceName} ({ip}:8765)!");
                            StopPairingListener();
                            PairingSucceeded?.Invoke(deviceName);
                        }
                    }
                }
                catch { }
            });
        }
        catch (OperationCanceledException) { }

        return found;
    }

    private async Task RunActiveProbeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !(_configService.Config.IsPaired && _configService.Config.AuthToken == CurrentToken))
        {
            try
            {
                await Task.Delay(1500, ct);
                if (await ProbePhonePairedAsync())
                {
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch { }
        }
    }

    public void StopPairingListener()
    {
        _isListening = false;
        _probeCts?.Cancel();
        _probeCts = null;
        _listenerCts?.Cancel();
        _listenerCts = null;

        if (_tcpListener != null)
        {
            try
            {
                _tcpListener.Stop();
            }
            catch { }
            _tcpListener = null;
        }
    }

    public void Dispose()
    {
        StopPairingListener();
    }
}
