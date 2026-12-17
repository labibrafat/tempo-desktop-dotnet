using System.IO;
using Windows.Media.Control;
using TempoDesktop.Helpers;
using TempoDesktop.Models;

namespace TempoDesktop.Services;

public class MediaSessionItem
{
    public string AppId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public int PriorityTier { get; set; } // 1 = Dedicated music, 2 = General player, 3 = Browser
    public bool IsPlaying { get; set; }
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public GlobalSystemMediaTransportControlsSession? RawSession { get; set; }
}

public class MediaSessionManager
{
    private readonly ConfigService _configService;
    private readonly TelemetryService? _telemetryService;
    private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;

    private readonly object _lock = new();
    private readonly Dictionary<string, DateTime> _sessionLastActiveMap = new(StringComparer.OrdinalIgnoreCase);

    public event Action<IReadOnlyList<string>>? AvailableSessionsChanged;

    public MediaSessionManager(ConfigService configService, TelemetryService? telemetryService = null)
    {
        _configService = configService;
        _telemetryService = telemetryService;
    }

    public void Initialize(GlobalSystemMediaTransportControlsSessionManager sessionManager)
    {
        _sessionManager = sessionManager;
    }

    public IReadOnlyList<MediaSessionItem> GetAllSessions()
    {
        if (_sessionManager == null) return Array.Empty<MediaSessionItem>();

        var rawList = _sessionManager.GetSessions();
        var items = new List<MediaSessionItem>();

        foreach (var raw in rawList)
        {
            string appId = raw.SourceAppUserModelId ?? "Desktop";
            string displayName = CleanSourceName(appId);
            int tier = DeterminePriorityTier(displayName, appId);

            bool isPlaying = false;
            try
            {
                var playback = raw.GetPlaybackInfo();
                isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            }
            catch { }

            lock (_lock)
            {
                if (isPlaying || !_sessionLastActiveMap.ContainsKey(appId))
                {
                    _sessionLastActiveMap[appId] = DateTime.UtcNow;
                }
            }

            DateTime lastSeen;
            lock (_lock)
            {
                _sessionLastActiveMap.TryGetValue(appId, out lastSeen);
            }

            items.Add(new MediaSessionItem
            {
                AppId = appId,
                DisplayName = displayName,
                PriorityTier = tier,
                IsPlaying = isPlaying,
                LastSeenUtc = lastSeen,
                RawSession = raw
            });
        }

        return items;
    }

    public IReadOnlyList<string> GetAvailableSessionNames()
    {
        var sessions = GetAllSessions();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Auto" };
        foreach (var s in sessions)
        {
            if (!string.IsNullOrEmpty(s.DisplayName))
            {
                names.Add(s.DisplayName);
            }
        }
        var list = names.ToList();
        AvailableSessionsChanged?.Invoke(list);
        return list;
    }

    public GlobalSystemMediaTransportControlsSession? SelectBestSession()
    {
        if (_sessionManager == null) return null;

        var allSessions = GetAllSessions();
        if (allSessions.Count == 0) return null;

        string preferred = _configService.Config.PreferredSession?.Trim() ?? "Auto";

        // 1. User-Selected Override
        if (!string.IsNullOrEmpty(preferred) && !preferred.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            var userMatch = allSessions.FirstOrDefault(s =>
                s.DisplayName.Equals(preferred, StringComparison.OrdinalIgnoreCase) ||
                s.AppId.Contains(preferred, StringComparison.OrdinalIgnoreCase));

            if (userMatch?.RawSession != null)
            {
                _telemetryService?.TrackEvent("SessionSelectedByUser", new { session = preferred });
                return userMatch.RawSession;
            }
        }

        // 2. System Default Foreground Session
        GlobalSystemMediaTransportControlsSession? systemCurrent = null;
        string systemCurrentAppId = "";
        try
        {
            systemCurrent = _sessionManager.GetCurrentSession();
            systemCurrentAppId = systemCurrent?.SourceAppUserModelId ?? "";
        }
        catch { }

        // 3. Smart Priority Filter
        // Filter out browsers if TrackBrowsers is disabled
        var candidates = allSessions.Where(s =>
        {
            if (s.PriorityTier == 3 && !_configService.Config.TrackBrowsers)
                return false;
            return true;
        }).ToList();

        if (candidates.Count == 0) return systemCurrent;

        // Group by priority tier (Tier 1: Dedicated Music Apps like Spotify, Tier 2: Players, Tier 3: Browsers)
        var bestTier = candidates.Min(s => s.PriorityTier);
        var tierCandidates = candidates.Where(s => s.PriorityTier == bestTier).ToList();

        // If Spotify is present and playing (or in tier 1), prioritize it
        var spotifyCandidate = tierCandidates.FirstOrDefault(s =>
            s.DisplayName.Equals("Spotify", StringComparison.OrdinalIgnoreCase) && s.IsPlaying);

        if (spotifyCandidate?.RawSession != null)
        {
            return spotifyCandidate.RawSession;
        }

        // Within tier, prioritize playing sessions
        var playingCandidates = tierCandidates.Where(s => s.IsPlaying).ToList();
        if (playingCandidates.Count > 0)
        {
            // If the system current session is among the playing candidates of top tier, prefer it (last foreground!)
            var matchSystem = playingCandidates.FirstOrDefault(s => s.AppId.Equals(systemCurrentAppId, StringComparison.OrdinalIgnoreCase));
            if (matchSystem?.RawSession != null)
            {
                return matchSystem.RawSession;
            }

            // Otherwise, pick the most recently active session
            var mostRecent = playingCandidates.OrderByDescending(s => s.LastSeenUtc).First();
            return mostRecent.RawSession;
        }

        // If none are currently playing in the top tier, check if systemCurrent is in top tier
        if (systemCurrent != null)
        {
            var matchCurrent = tierCandidates.FirstOrDefault(s => s.AppId.Equals(systemCurrentAppId, StringComparison.OrdinalIgnoreCase));
            if (matchCurrent?.RawSession != null)
            {
                return matchCurrent.RawSession;
            }
        }

        // Fallback to most recent in tier
        return tierCandidates.OrderByDescending(s => s.LastSeenUtc).FirstOrDefault()?.RawSession ?? systemCurrent;
    }

    public static int DeterminePriorityTier(string displayName, string appId)
    {
        string name = displayName.ToLowerInvariant();
        string raw = appId.ToLowerInvariant();

        // Tier 1: Dedicated music streaming/playback applications
        if (name is "spotify" || raw.Contains("spotify") ||
            name is "apple music" || raw.Contains("applemusic") ||
            name is "tidal" || raw.Contains("tidal") ||
            name is "foobar2000" || raw.Contains("foobar") ||
            name is "aimp" || raw.Contains("aimp") ||
            name is "musicbee" || raw.Contains("musicbee"))
        {
            return 1;
        }

        // Tier 3: Web Browsers (where YouTube, casual videos, adult sites, etc. are played)
        if (name is "chrome" || raw.Contains("chrome") ||
            name is "edge" || raw.Contains("edge") ||
            name is "firefox" || raw.Contains("firefox") ||
            name is "brave" || raw.Contains("brave") ||
            name is "opera" || raw.Contains("opera"))
        {
            return 3;
        }

        // Tier 2: General media players (VLC, PotPlayer, MPV, Windows Media Player)
        return 2;
    }

    public static string CleanSourceName(string appId)
    {
        string lower = appId.ToLowerInvariant();
        if (lower.Contains("spotify")) return "Spotify";
        if (lower.Contains("chrome")) return "Chrome";
        if (lower.Contains("firefox")) return "Firefox";
        if (lower.Contains("edge")) return "Edge";
        if (lower.Contains("brave")) return "Brave";
        if (lower.Contains("opera")) return "Opera";
        if (lower.Contains("apple") && lower.Contains("music")) return "Apple Music";
        if (lower.Contains("tidal")) return "Tidal";
        if (lower.Contains("vlc")) return "VLC";
        if (lower.Contains("foobar")) return "Foobar2000";
        if (lower.Contains("aimp")) return "AIMP";
        if (lower.Contains("musicbee")) return "MusicBee";

        string baseName = Path.GetFileNameWithoutExtension(appId);
        return string.IsNullOrEmpty(baseName) ? "Desktop" : char.ToUpper(baseName[0]) + baseName[1..];
    }
}
