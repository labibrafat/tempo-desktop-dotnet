using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using TempoDesktop.Helpers;
using TempoDesktop.Models;

namespace TempoDesktop.Services;

public class PhoneWebSocketService : IDisposable
{
    private readonly ConfigService _configService;
    private ClientWebSocket? _webSocket;
    private CancellationTokenSource? _cts;
    private bool _authenticated;
    private bool _running;

    public bool IsConnected => _webSocket?.State == WebSocketState.Open && _authenticated;

    public PhoneWebSocketService(ConfigService configService)
    {
        _configService = configService;
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _cts = new CancellationTokenSource();
        _ = SupervisorLoopAsync(_cts.Token);
    }

    private async Task SupervisorLoopAsync(CancellationToken ct)
    {
        while (_running && !ct.IsCancellationRequested)
        {
            var cfg = _configService.Config;
            if (!cfg.IsPaired || string.IsNullOrEmpty(cfg.PhoneIp))
            {
                await Task.Delay(5000, ct);
                continue;
            }

            try
            {
                using (_webSocket = new ClientWebSocket())
                {
                    var uri = new Uri($"ws://{cfg.PhoneIp}:{cfg.PhonePort}/ws");
                    using var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, connectCts.Token);

                    await _webSocket.ConnectAsync(uri, linked.Token);
                    Console.WriteLine($"[PhoneWS] Connected to {uri}, authenticating...");

                    // Send Auth
                    var authPayload = new { type = "auth", device_id = cfg.DesktopName };
                    string rawJson = JsonSerializer.Serialize(authPayload);
                    var (sig, ts) = HmacSigner.SignWebSocketPayload(cfg.AuthToken, rawJson);

                    var authMsg = new
                    {
                        type = "auth",
                        token = cfg.AuthToken,
                        device_id = cfg.DesktopName,
                        sig = sig,
                        ts = ts
                    };

                    byte[] sendBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(authMsg));
                    await _webSocket.SendAsync(sendBytes, WebSocketMessageType.Text, true, ct);

                    // Receive loop & heartbeat
                    using var pingCts = new CancellationTokenSource();
                    _ = HeartbeatLoopAsync(_webSocket, cfg.AuthToken, pingCts.Token);

                    var buffer = new byte[4096];
                    while (_webSocket.State == WebSocketState.Open && !ct.IsCancellationRequested)
                    {
                        var result = await _webSocket.ReceiveAsync(buffer, ct);
                        if (result.MessageType == WebSocketMessageType.Close) break;

                        string msgStr = Encoding.UTF8.GetString(buffer, 0, result.Count);
                        using var doc = JsonDocument.Parse(msgStr);
                        if (doc.RootElement.TryGetProperty("type", out var typeProp))
                        {
                            string msgType = typeProp.GetString() ?? "";
                            if (msgType == "auth_ok")
                            {
                                _authenticated = true;
                                Console.WriteLine("[PhoneWS] WebSocket authenticated successfully with phone");
                            }
                            else if (msgType == "auth_error")
                            {
                                Console.WriteLine("[PhoneWS] WebSocket auth rejected by phone");
                                break;
                            }
                        }
                    }

                    pingCts.Cancel();
                }
            }
            catch (Exception)
            {
                // Reconnect after delay
            }
            finally
            {
                _authenticated = false;
            }

            await Task.Delay(10000, ct);
        }
    }

    private async Task HeartbeatLoopAsync(ClientWebSocket ws, string token, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            try
            {
                await Task.Delay(25000, ct);
                if (_authenticated && ws.State == WebSocketState.Open)
                {
                    long tsNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    var pingObj = new { type = "ping", ts = tsNow };
                    string raw = JsonSerializer.Serialize(pingObj);
                    var (sig, ts) = HmacSigner.SignWebSocketPayload(token, raw);

                    var signedMsg = new
                    {
                        payload = pingObj,
                        sig = sig,
                        ts = ts
                    };

                    byte[] sendBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(signedMsg));
                    await ws.SendAsync(sendBytes, WebSocketMessageType.Text, true, ct);
                }
            }
            catch { break; }
        }
    }

    public async Task SendNowPlayingAsync(NowPlayingInfo? info)
    {
        if (!_authenticated || _webSocket == null || _webSocket.State != WebSocketState.Open)
            return;

        string token = _configService.Config.AuthToken;
        if (string.IsNullOrEmpty(token)) return;

        try
        {
            var dataObj = info != null ? new
            {
                title = info.Title,
                artist = info.Artist,
                album = info.Album,
                isPlaying = info.IsPlaying,
                durationMs = info.DurationMs,
                listenedMs = info.ListenedMs,
                sourceApp = info.Source
            } : new
            {
                title = "",
                artist = "",
                album = "",
                isPlaying = false,
                durationMs = 0L,
                listenedMs = 0L,
                sourceApp = "Desktop"
            };

            var payload = new { type = "now_playing", data = dataObj };
            string rawJson = JsonSerializer.Serialize(payload);
            var (sig, ts) = HmacSigner.SignWebSocketPayload(token, rawJson);

            var signedMsg = new { payload = payload, sig = sig, ts = ts };
            byte[] sendBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(signedMsg));
            await _webSocket.SendAsync(sendBytes, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch { }
    }

    public void Dispose()
    {
        _running = false;
        _cts?.Cancel();
        _cts?.Dispose();
        _webSocket?.Dispose();
    }
}
