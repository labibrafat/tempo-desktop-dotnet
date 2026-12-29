using DiscordRPC;
using TempoDesktop.Models;

namespace TempoDesktop.Services;

public class DiscordRpcService : IDisposable
{
    private const string ClientId = "1306859345209360404";
    private readonly ConfigService _configService;
    private DiscordRpcClient? _client;
    private bool _initialized;

    private string? _lastTitle;
    private string? _lastArtist;
    private bool _lastIsPlaying;
    private DateTime _lastPresenceUpdateUtc = DateTime.MinValue;

    public DiscordRpcService(ConfigService configService)
    {
        _configService = configService;
    }

    public void Initialize()
    {
        if (_initialized || !_configService.Config.DiscordRpcEnabled)
            return;

        try
        {
            _client = new DiscordRpcClient(ClientId);
            _client.Initialize();
            _initialized = true;
            Console.WriteLine("[DiscordRPC] Discord client initialized");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DiscordRPC] Failed to initialize: {ex.Message}");
        }
    }

    public void UpdatePresence(NowPlayingInfo? info)
    {
        if (!_configService.Config.DiscordRpcEnabled)
        {
            if (_initialized)
            {
                ClearAndDisposeClient();
            }
            return;
        }

        if (!_initialized)
        {
            Initialize();
        }

        if (_client == null || !_client.IsInitialized || info == null || string.IsNullOrWhiteSpace(info.Title))
        {
            if (_lastTitle != null)
            {
                Clear();
            }
            return;
        }

        // Throttle updates: only push when track/play state changes or every 15s
        bool stateChanged = !string.Equals(_lastTitle, info.Title, StringComparison.Ordinal) ||
                            !string.Equals(_lastArtist, info.Artist, StringComparison.Ordinal) ||
                            _lastIsPlaying != info.IsPlaying;

        if (!stateChanged && (DateTime.UtcNow - _lastPresenceUpdateUtc).TotalSeconds < 15.0)
            return;

        try
        {
            string stateText = !string.IsNullOrWhiteSpace(info.Artist) ? $"by {info.Artist}" : "Unknown Artist";
            if (stateText.Length > 128) stateText = stateText[..125] + "...";

            string detailsText = info.Title;
            if (detailsText.Length > 128) detailsText = detailsText[..125] + "...";

            var presence = new RichPresence
            {
                Details = detailsText,
                State = stateText,
                Assets = new Assets
                {
                    LargeImageKey = "tempo_logo",
                    LargeImageText = !string.IsNullOrEmpty(info.Album) ? info.Album : $"Tempo Music Tracker ({info.Source})",
                    SmallImageKey = info.IsPlaying ? "playing" : "paused",
                    SmallImageText = info.IsPlaying ? "Playing" : "Paused"
                }
            };

            if (info.IsPlaying && info.DurationMs > 0)
            {
                long elapsedSec = Math.Max(0, info.DisplayPositionMs / 1000);
                var now = DateTime.UtcNow;
                var start = now.AddSeconds(-elapsedSec);
                var end = start.AddMilliseconds(info.DurationMs);

                presence.Timestamps = new Timestamps
                {
                    Start = start,
                    End = end
                };
            }

            _client.SetPresence(presence);
            _lastTitle = info.Title;
            _lastArtist = info.Artist;
            _lastIsPlaying = info.IsPlaying;
            _lastPresenceUpdateUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DiscordRPC] Error updating presence: {ex.Message}");
        }
    }

    public void Clear()
    {
        try
        {
            _client?.ClearPresence();
        }
        catch { }

        _lastTitle = null;
        _lastArtist = null;
        _lastIsPlaying = false;
        _lastPresenceUpdateUtc = DateTime.MinValue;
    }

    private void ClearAndDisposeClient()
    {
        Clear();
        try { _client?.Dispose(); } catch { }
        _client = null;
        _initialized = false;
    }

    public void Dispose()
    {
        ClearAndDisposeClient();
    }
}
