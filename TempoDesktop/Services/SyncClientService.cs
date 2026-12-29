using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using TempoDesktop.Helpers;

namespace TempoDesktop.Services;

public class SyncClientService : IDisposable
{
    private const int MaxFieldLength = 500;
    private const int MaxBatchesPerSync = 5;
    private const int MaxForwardTokenRecoverySteps = 3;
    public const long AutoSyncSettleMs = 40_000L;

    private readonly ConfigService _configService;
    private readonly DatabaseService _databaseService;
    private readonly PhoneDiscoveryService _discoveryService;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private volatile bool _disposed;

    private DateTime _backoffUntilUtc = DateTime.MinValue;

    public string LastStatus { get; private set; } = "Ready";
    public DateTime? LastSyncTime { get; private set; }
    public int CachedBatteryLevel { get; private set; } = -1;
    public bool CachedBatteryCritical { get; private set; }
    public bool CachedBatteryLow { get; private set; }
    public bool IsSyncing { get; private set; }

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
        _ownsHttpClient = httpClient == null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    }

    public async Task<(int Level, bool IsCritical, bool IsLow)> GetBatteryInfoAsync()
    {
        var cfg = _configService.GetSnapshot();
        if (!cfg.IsPaired || !LanHelper.IsSafeSyncTarget(cfg.PhoneIp, cfg.PhonePort))
            return (-1, false, false);

        try
        {
            string url = $"http://{cfg.PhoneIp}:{cfg.PhonePort}/api/battery";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            var headers = HmacSigner.SignRequest(cfg.AuthToken, "{}");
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
                if (root.TryGetProperty("level", out var lvl))
                    CachedBatteryLevel = lvl.GetInt32();
                if (root.TryGetProperty("critical", out var crit))
                    CachedBatteryCritical = crit.GetBoolean();
                if (root.TryGetProperty("low", out var low))
                    CachedBatteryLow = low.GetBoolean();
            }
        }
        catch { }

        return (CachedBatteryLevel, CachedBatteryCritical, CachedBatteryLow);
    }

    public async Task<bool> CheckPhoneAliveAsync(string? overrideIp = null, int? overridePort = null, string? overrideToken = null)
    {
        var cfg = _configService.GetSnapshot();
        string ip = overrideIp ?? cfg.PhoneIp;
        int port = overridePort ?? cfg.PhonePort;
        string token = overrideToken ?? cfg.AuthToken;

        if (!LanHelper.IsSafeSyncTarget(ip, port) || string.IsNullOrEmpty(token))
            return false;

        try
        {
            string url = $"http://{ip}:{port}/api/ping";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            var headers = HmacSigner.SignRequest(token, "{}");
            foreach (var h in headers)
            {
                if (h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                req.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }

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

    public async Task<(int SyncedCount, string StatusMessage)> SyncBatchAsync(int maxBatch = 50, bool ignoreBackoff = false, bool bypassSettleWindow = false)
    {
        if (_disposed)
            return (0, LastStatus);

        bool lockAcquired;
        try
        {
            lockAcquired = await _syncLock.WaitAsync(0);
        }
        catch (ObjectDisposedException)
        {
            return (0, LastStatus);
        }

        if (!lockAcquired)
        {
            return (0, LastStatus);
        }

        IsSyncing = true;
        try
        {
            var cfg = _configService.GetSnapshot();
            if (!cfg.IsPaired)
            {
                UpdateStatus("Not paired");
                return (0, LastStatus);
            }

            if (!ignoreBackoff && DateTime.UtcNow < _backoffUntilUtc)
            {
                int waitSec = Math.Max(1, (int)(_backoffUntilUtc - DateTime.UtcNow).TotalSeconds);
                UpdateStatus($"Waiting ({waitSec}s cooldown)");
                return (0, LastStatus);
            }

            long minAgeMs = bypassSettleWindow ? 0 : AutoSyncSettleMs;
            int totalSynced = 0;
            for (int batchIdx = 0; batchIdx < MaxBatchesPerSync; batchIdx++)
            {
                var pending = _databaseService.GetPending(maxBatch, minAgeMs);
                if (pending.Count == 0)
                {
                    if (batchIdx == 0 && totalSynced == 0)
                    {
                        var (totalPending, _, _) = _databaseService.GetQueueCounts();
                        if (totalPending > 0 && !bypassSettleWindow)
                            UpdateStatus($"Queued ({totalPending} settling to prevent duplicates)");
                        else
                            UpdateStatus("Up to date");
                    }
                    break;
                }

                var (synced, shouldContinue) = await SendSingleBatchAsync(pending);
                totalSynced += synced;

                if (!shouldContinue || pending.Count < maxBatch)
                    break;
            }

            return (totalSynced, LastStatus);
        }
        finally
        {
            IsSyncing = false;
            try { _syncLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task<(int Synced, bool ShouldContinue)> SendSingleBatchAsync(List<Models.PlayEntry> pending)
    {
        var cfg = _configService.GetSnapshot();
        string ip = cfg.PhoneIp;
        int port = cfg.PhonePort;
        string token = cfg.AuthToken;

        var playIds = pending.Select(p => p.Id).ToList();
        var playItems = pending.Select(p => new
        {
            title = Truncate(p.Title, MaxFieldLength),
            artist = Truncate(p.Artist, MaxFieldLength),
            album = Truncate(p.Album ?? "", MaxFieldLength),
            timestamp_utc = p.TimestampUtc,
            duration_ms = Math.Max(0, p.DurationMs),
            listened_ms = p.ListenedMs > 0 ? p.ListenedMs : Math.Max(0, p.DurationMs),
            source_app = Truncate(string.IsNullOrWhiteSpace(p.SourceApp) ? "Desktop" : p.SourceApp, MaxFieldLength)
        }).ToList();

        string payloadStr = HmacSigner.BuildPlaysPayload(Truncate(cfg.DesktopName, MaxFieldLength), playItems);

        // POST directly without redundant pre-flight ping; discover IP only if unreachable
        var (result, statusMsg, discoveredIp) = await TryPostPlaysAsync(ip, port, token, payloadStr, playIds);

        if (result == PostOutcome.Unreachable && cfg.AutoDiscover)
        {
            UpdateStatus("Searching for phone...");
            string? foundIp = await _discoveryService.DiscoverPhoneIpAsync(ip, port, token);
            if (!string.IsNullOrEmpty(foundIp))
            {
                if (foundIp != ip)
                {
                    Console.WriteLine($"[Sync] Phone IP updated: {ip} -> {foundIp}");
                    _configService.Update(c => c.PhoneIp = foundIp);
                }
                (result, statusMsg, _) = await TryPostPlaysAsync(foundIp, port, token, payloadStr, playIds);
            }
            else
            {
                UpdateStatus("Phone unreachable (sleeping/offline)");
                return (0, false);
            }
        }
        else if (result == PostOutcome.Unauthorized)
        {
            // Self-heal if previous sync(s) rotated the token on Android but HTTP responses were lost
            string targetIp = discoveredIp ?? ip;
            string candidate = token;
            for (int step = 1; step <= MaxForwardTokenRecoverySteps; step++)
            {
                candidate = HmacSigner.RotateToken(candidate);
                if (await CheckPhoneAliveAsync(targetIp, port, candidate))
                {
                    Console.WriteLine($"[Sync] Recovered desynced rotated auth token (+{step} step{(step > 1 ? "s" : "")})!");
                    _configService.Update(c => c.AuthToken = candidate);
                    (result, statusMsg, _) = await TryPostPlaysAsync(targetIp, port, candidate, payloadStr, playIds);
                    break;
                }
            }
        }

        UpdateStatus(statusMsg);
        return result == PostOutcome.Success ? (playIds.Count, true) : (0, false);
    }

    private enum PostOutcome { Success, Unreachable, Unauthorized, Backoff, Error }

    private async Task<(PostOutcome Outcome, string Message, string? Ip)> TryPostPlaysAsync(
        string ip, int port, string token, string payloadStr, List<long> playIds)
    {
        if (string.IsNullOrWhiteSpace(ip))
            return (PostOutcome.Unreachable, "No phone IP configured", null);

        if (!LanHelper.IsSafeSyncTarget(ip, port))
            return (PostOutcome.Error, "Blocked unsafe phone IP/port", null);

        try
        {
            string url = $"http://{ip}:{port}/api/plays";
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payloadStr, Encoding.UTF8, "application/json")
            };

            var headers = HmacSigner.SignRequest(token, payloadStr);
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
                    if (root.TryGetProperty("next_token", out var nextTok))
                    {
                        string nextTokStr = nextTok.GetString() ?? "";
                        if (!string.IsNullOrEmpty(nextTokStr) && nextTokStr != token)
                        {
                            _configService.Update(c => c.AuthToken = nextTokStr);
                        }
                    }

                    int accepted = root.TryGetProperty("accepted", out var acc) ? acc.GetInt32() : playIds.Count;
                    int duplicates = root.TryGetProperty("duplicates", out var dup) ? dup.GetInt32() : 0;

                    _databaseService.MarkSynced(playIds);
                    LastSyncTime = DateTime.UtcNow;
                    string msg = duplicates > 0
                        ? $"Synced {accepted} plays ({duplicates} dupes)"
                        : $"Synced {accepted} plays";
                    Console.WriteLine($"[Sync] {msg}");
                    return (PostOutcome.Success, msg, ip);
                }

                string err = root.TryGetProperty("error", out var errProp) ? errProp.GetString() ?? "unknown_error" : "unknown_error";
                if (err is "battery_critical" or "low_storage")
                {
                    _backoffUntilUtc = DateTime.UtcNow.AddSeconds(60);
                    return (PostOutcome.Backoff, $"Phone paused sync ({err})", ip);
                }

                _databaseService.MarkFailed(playIds, err);
                return (PostOutcome.Error, $"Phone rejected: {err}", ip);
            }

            if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                _backoffUntilUtc = DateTime.UtcNow.AddSeconds(60);
                return (PostOutcome.Backoff, "Rate limited by phone (60s cooldown)", ip);
            }

            if (resp.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                _backoffUntilUtc = DateTime.UtcNow.AddSeconds(60);
                return (PostOutcome.Backoff, "Phone battery critical (<= 20%)", ip);
            }

            if ((int)resp.StatusCode >= 500 && (int)resp.StatusCode <= 599)
            {
                _backoffUntilUtc = DateTime.UtcNow.AddSeconds(60);
                return (PostOutcome.Backoff, $"Phone server error HTTP {(int)resp.StatusCode} (60s cooldown)", ip);
            }

            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return (PostOutcome.Unauthorized, "Auth error — re-pairing may be required", ip);
            }

            _databaseService.MarkFailed(playIds, $"HTTP {(int)resp.StatusCode}");
            return (PostOutcome.Error, $"HTTP error {(int)resp.StatusCode}", ip);
        }
        catch (TaskCanceledException)
        {
            return (PostOutcome.Unreachable, "Connection timed out", ip);
        }
        catch (HttpRequestException)
        {
            return (PostOutcome.Unreachable, "Phone unreachable", ip);
        }
        catch (Exception ex)
        {
            return (PostOutcome.Error, $"Sync error: {ex.Message}", ip);
        }
    }

    private static string Truncate(string value, int maxLen)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Length <= maxLen ? value : value[..maxLen];
    }

    private void UpdateStatus(string status)
    {
        LastStatus = status;
        StatusChanged?.Invoke(status);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _syncLock.Dispose();
        if (_ownsHttpClient)
            _httpClient.Dispose();
    }
}
