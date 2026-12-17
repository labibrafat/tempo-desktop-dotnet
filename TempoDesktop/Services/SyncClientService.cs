using System.Net.Http;
using System.Text;
using System.Text.Json;
using TempoDesktop.Helpers;
using TempoDesktop.Models;

namespace TempoDesktop.Services;

public class SyncClientService
{
    private readonly ConfigService _configService;
    private readonly DatabaseService _databaseService;
    private readonly PhoneDiscoveryService _discoveryService;
    private readonly HttpClient _httpClient;

    private DateTime _rateLimitedUntil = DateTime.MinValue;

    public string LastStatus { get; private set; } = "Ready";
    public DateTime? LastSyncTime { get; private set; }
    public int CachedBatteryLevel { get; private set; } = -1;

    public event Action<string>? StatusChanged;

    public SyncClientService(
        ConfigService configService,
        DatabaseService databaseService,
        PhoneDiscoveryService discoveryService,
        HttpClient? httpClient = null)
    {
        _configService = configService;
        _databaseService = databaseService;
        _discoveryService = discoveryService;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    }

    public async Task<int> GetBatteryInfoAsync()
    {
        var cfg = _configService.Config;
        if (string.IsNullOrEmpty(cfg.PhoneIp) || string.IsNullOrEmpty(cfg.AuthToken))
            return -1;

        try
        {
            string url = $"http://{cfg.PhoneIp}:{cfg.PhonePort}/api/battery";
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            var headers = HmacSigner.SignRequest(cfg.AuthToken, "{}");
            foreach (var h in headers) req.Headers.TryAddWithoutValidation(h.Key, h.Value);

            using var resp = await _httpClient.SendAsync(req);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync());
                if (doc.RootElement.TryGetProperty("level", out var lvl))
                {
                    CachedBatteryLevel = lvl.GetInt32();
                    return CachedBatteryLevel;
                }
            }
        }
        catch { }

        return CachedBatteryLevel;
    }

    public async Task<bool> CheckPhoneAliveAsync()
    {
        var cfg = _configService.Config;
        if (string.IsNullOrEmpty(cfg.PhoneIp) || string.IsNullOrEmpty(cfg.AuthToken))
            return false;

        try
        {
            string url = $"http://{cfg.PhoneIp}:{cfg.PhonePort}/api/ping";
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            var headers = HmacSigner.SignRequest(cfg.AuthToken, "{}");
            foreach (var h in headers) req.Headers.TryAddWithoutValidation(h.Key, h.Value);

            using var resp = await _httpClient.SendAsync(req);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync());
                return doc.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean();
            }
        }
        catch { }

        return false;
    }

    public async Task<(int SyncedCount, string StatusMessage)> SyncBatchAsync(int maxBatch = 50)
    {
        var cfg = _configService.Config;
        if (!cfg.IsPaired)
        {
            UpdateStatus("Not paired");
            return (0, LastStatus);
        }

        if (DateTime.UtcNow < _rateLimitedUntil)
        {
            int waitSec = (int)(_rateLimitedUntil - DateTime.UtcNow).TotalSeconds;
            UpdateStatus($"Rate limited (wait {waitSec}s)");
            return (0, LastStatus);
        }

        var pending = _databaseService.GetPending(maxBatch);
        if (pending.Count == 0)
        {
            UpdateStatus("Queue empty");
            return (0, LastStatus);
        }

        string ip = cfg.PhoneIp;
        int port = cfg.PhonePort;
        string token = cfg.AuthToken;

        // Verify reachability or auto-discover
        if (!await CheckPhoneAliveAsync())
        {
            if (cfg.AutoDiscover)
            {
                UpdateStatus("Searching for phone...");
                string? foundIp = await _discoveryService.DiscoverPhoneIpAsync(ip, port, token);
                if (!string.IsNullOrEmpty(foundIp))
                {
                    if (foundIp != ip)
                    {
                        Console.WriteLine($"[Sync] Phone IP changed: {ip} -> {foundIp}");
                        _configService.Update(c => c.PhoneIp = foundIp);
                        ip = foundIp;
                    }
                }
                else
                {
                    UpdateStatus("Phone unreachable (sleeping/offline)");
                    return (0, LastStatus);
                }
            }
            else
            {
                UpdateStatus("Phone unreachable");
                return (0, LastStatus);
            }
        }

        // Prepare play items
        var playIds = pending.Select(p => p.Id).ToList();
        var playItems = pending.Select(p => new
        {
            title = p.Title,
            artist = p.Artist,
            album = p.Album ?? "",
            timestamp_utc = p.TimestampUtc,
            duration_ms = p.DurationMs,
            listened_ms = p.ListenedMs > 0 ? p.ListenedMs : p.DurationMs,
            source_app = string.IsNullOrWhiteSpace(p.SourceApp) ? "Desktop" : p.SourceApp
        }).ToList();

        string payloadStr = HmacSigner.BuildPlaysPayload(cfg.DesktopName, playItems);
        var headers = HmacSigner.SignRequest(token, payloadStr);

        try
        {
            string url = $"http://{ip}:{port}/api/plays";
            var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payloadStr, Encoding.UTF8, "application/json")
            };
            foreach (var h in headers)
            {
                if (h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                req.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }

            using var resp = await _httpClient.SendAsync(req);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync());
                var root = doc.RootElement;
                bool ok = root.TryGetProperty("ok", out var okProp) && okProp.GetBoolean();

                if (ok)
                {
                    // Handle token rotation
                    if (root.TryGetProperty("next_token", out var nextTok))
                    {
                        string nextTokStr = nextTok.GetString() ?? "";
                        if (!string.IsNullOrEmpty(nextTokStr) && nextTokStr != token)
                        {
                            Console.WriteLine("[Sync] Auth token rotated by phone");
                            _configService.Update(c => c.AuthToken = nextTokStr);
                        }
                    }

                    int accepted = root.TryGetProperty("accepted", out var acc) ? acc.GetInt32() : playIds.Count;
                    int duplicates = root.TryGetProperty("duplicates", out var dup) ? dup.GetInt32() : 0;

                    _databaseService.MarkSynced(playIds);
                    LastSyncTime = DateTime.UtcNow;
                    UpdateStatus($"Synced {accepted} plays ({duplicates} dupes)");
                    Console.WriteLine($"[Sync] Success: {LastStatus}");
                    return (playIds.Count, LastStatus);
                }
                else
                {
                    string err = root.TryGetProperty("error", out var errProp) ? errProp.GetString() ?? "unknown_error" : "unknown_error";
                    _databaseService.MarkFailed(playIds, err);
                    UpdateStatus($"Phone rejected: {err}");
                    return (0, LastStatus);
                }
            }
            else if (resp.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                _rateLimitedUntil = DateTime.UtcNow.AddSeconds(60);
                UpdateStatus("Rate limited by phone (cooldown 60s)");
                return (0, LastStatus);
            }
            else if (resp.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable)
            {
                UpdateStatus("Phone battery critical (503)");
                return (0, LastStatus);
            }
            else if (resp.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                UpdateStatus("Auth error (401/403) - Re-pairing may be required");
                return (0, LastStatus);
            }
            else
            {
                _databaseService.MarkFailed(playIds, $"HTTP {(int)resp.StatusCode}");
                UpdateStatus($"HTTP Error {(int)resp.StatusCode}");
                return (0, LastStatus);
            }
        }
        catch (TaskCanceledException)
        {
            UpdateStatus("Connection timed out");
            return (0, LastStatus);
        }
        catch (Exception ex)
        {
            UpdateStatus($"Sync error: {ex.Message}");
            return (0, LastStatus);
        }
    }

    private void UpdateStatus(string status)
    {
        LastStatus = status;
        StatusChanged?.Invoke(status);
    }
}
