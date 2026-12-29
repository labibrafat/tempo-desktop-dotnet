using System.IO;
using Windows.Media.Control;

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

    public static bool IsPrivateBrowsingSession(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return false;
        string lower = appId.ToLowerInvariant();
        return lower.Contains("privatebrowsing") ||
               lower.Contains("inprivate") ||
               lower.Contains("incognito");
    }

    public IReadOnlyList<MediaSessionItem> GetAllSessions()
    {
        if (_sessionManager == null) return Array.Empty<MediaSessionItem>();

        var rawList = _sessionManager.GetSessions();
        var items = new List<MediaSessionItem>();

        foreach (var raw in rawList)
        {
            string appId = raw.SourceAppUserModelId ?? "Desktop";

            // Never track private/incognito browsing sessions
            if (IsPrivateBrowsingSession(appId))
                continue;

            string displayName = CleanSourceName(appId);
            int tier = DeterminePriorityTier(displayName, appId);

            bool isPlaying = false;
            try
            {
                var playback = raw.GetPlaybackInfo();
                isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            }
            catch { }

            DateTime lastSeen;
            lock (_lock)
            {
                if (isPlaying || !_sessionLastActiveMap.ContainsKey(appId))
                {
                    _sessionLastActiveMap[appId] = DateTime.UtcNow;
                }
                lastSeen = _sessionLastActiveMap[appId];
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

        GlobalSystemMediaTransportControlsSession? systemCurrent = null;
        string systemCurrentAppId = "";
        try
        {
            systemCurrent = _sessionManager.GetCurrentSession();
            if (systemCurrent != null && !IsPrivateBrowsingSession(systemCurrent.SourceAppUserModelId ?? ""))
            {
                systemCurrentAppId = systemCurrent.SourceAppUserModelId ?? "";
            }
            else
            {
                systemCurrent = null;
            }
        }
        catch { }

        return SelectBestFromItems(allSessions, preferred, _configService.Config.TrackBrowsers, systemCurrentAppId)?.RawSession;
    }

    internal static MediaSessionItem? SelectBestFromItems(
        IReadOnlyList<MediaSessionItem> allSessions,
        string preferred,
        bool trackBrowsers,
        string systemCurrentAppId)
    {
        if (allSessions.Count == 0) return null;

        // 1. User-Selected Override
        if (!string.IsNullOrEmpty(preferred) && !preferred.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            var userMatch = allSessions.FirstOrDefault(s =>
                s.DisplayName.Equals(preferred, StringComparison.OrdinalIgnoreCase) ||
                s.AppId.Contains(preferred, StringComparison.OrdinalIgnoreCase));

            if (userMatch != null)
            {
                return userMatch;
            }
        }

        // 2. Filter out browsers if TrackBrowsers is disabled
        var candidates = allSessions
            .Where(s => s.PriorityTier != 3 || trackBrowsers)
            .ToList();

        if (candidates.Count == 0) return null;

        // 3. Separate currently PLAYING candidates first!
        //    This ensures paused Spotify never blocks an actively playing browser/player,
        //    while playing Spotify ALWAYS beats playing YouTube/browser.
        var playing = candidates.Where(s => s.IsPlaying).ToList();
        if (playing.Count > 0)
        {
            int bestPlayingTier = playing.Min(s => s.PriorityTier);
            var topPlaying = playing.Where(s => s.PriorityTier == bestPlayingTier).ToList();

            var spotifyPlaying = topPlaying.FirstOrDefault(s =>
                s.DisplayName.Equals("Spotify", StringComparison.OrdinalIgnoreCase));
            if (spotifyPlaying != null) return spotifyPlaying;

            var systemPlaying = topPlaying.FirstOrDefault(s =>
                s.AppId.Equals(systemCurrentAppId, StringComparison.OrdinalIgnoreCase));
            if (systemPlaying != null) return systemPlaying;

            return topPlaying.OrderByDescending(s => s.LastSeenUtc).First();
        }

        // 4. Nothing currently playing — fall back by lowest tier, then system current, then most recent
        int bestTier = candidates.Min(s => s.PriorityTier);
        var tierCandidates = candidates.Where(s => s.PriorityTier == bestTier).ToList();

        var systemMatch = tierCandidates.FirstOrDefault(s =>
            s.AppId.Equals(systemCurrentAppId, StringComparison.OrdinalIgnoreCase));
        if (systemMatch != null) return systemMatch;

        return tierCandidates.OrderByDescending(s => s.LastSeenUtc).FirstOrDefault();
    }

    public static int DeterminePriorityTier(string displayName, string appId)
    {
        string name = displayName.ToLowerInvariant();
        string raw = appId.ToLowerInvariant();

        // Tier 1: Dedicated music streaming/playback applications
        if (name is "spotify" or "apple music" or "tidal" or "foobar2000" or "aimp" or "musicbee"
                or "mornye" or "cider" or "youtube music" or "qobuz" or "deezer" or "plexamp"
                or "dopamine" or "winamp" or "roon" or "itunes" or "mediamonkey"
                or "strawberry" or "clementine" or "harmonoid" or "feishin" or "wacup" or "jriver" ||
            raw.Contains("spotify") || raw.Contains("applemusic") || raw.Contains("tidal") ||
            raw.Contains("foobar") || raw.Contains("aimp") || raw.Contains("musicbee") ||
            raw.Contains("com.zarz.mornye") || raw.Contains("cider") || raw.Contains("qobuz") ||
            raw.Contains("deezer") || raw.Contains("plexamp") || raw.Contains("dopamine") ||
            raw.Contains("winamp") || raw.Contains("roon") || raw.Contains("itunes") ||
            raw.Contains("mediamonkey") || raw.Contains("strawberry") || raw.Contains("clementine") ||
            raw.Contains("harmonoid") || raw.Contains("feishin") || raw.Contains("wacup") ||
            raw.Contains("jriver"))
        {
            return 1;
        }

        // Tier 3: Web Browsers (where YouTube, casual videos, etc. are played)
        if (name is "chrome" or "edge" or "firefox" or "brave" or "opera"
                or "zen browser" or "floorp" or "vivaldi" or "arc" or "waterfox" or "librewolf" ||
            raw.Contains("chrome") || raw.Contains("msedge") || raw.Contains("edge") ||
            raw.Contains("firefox") || raw.Contains("308046b0af4a39cb") || raw.Contains("e7cf176e110c211b") ||
            raw.Contains("brave") || raw.Contains("opera") || raw.Contains("zen") ||
            raw.Contains("floorp") || raw.Contains("vivaldi") || raw.Contains("waterfox") ||
            raw.Contains("librewolf"))
        {
            return 3;
        }

        // Tier 2: General media players (VLC, PotPlayer, MPV, Windows Media Player)
        return 2;
    }

    public static string CleanSourceName(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return "Desktop";

        string lower = appId.ToLowerInvariant();

        // Dedicated music apps
        if (lower.Contains("spotify")) return "Spotify";
        if (lower.Contains("com.zarz.mornye") || lower.Contains("mornye")) return "Mornye";
        if (lower.Contains("apple") && lower.Contains("music")) return "Apple Music";
        if (lower.Contains("youtube") && lower.Contains("music")) return "YouTube Music";
        if (lower.Contains("tidal")) return "Tidal";
        if (lower.Contains("foobar")) return "Foobar2000";
        if (lower.Contains("aimp")) return "AIMP";
        if (lower.Contains("musicbee")) return "MusicBee";
        if (lower.Contains("cider")) return "Cider";
        if (lower.Contains("qobuz")) return "Qobuz";
        if (lower.Contains("deezer")) return "Deezer";
        if (lower.Contains("plexamp")) return "Plexamp";
        if (lower.Contains("dopamine")) return "Dopamine";
        if (lower.Contains("winamp")) return "Winamp";
        if (lower.Contains("roon")) return "Roon";
        if (lower.Contains("itunes")) return "iTunes";
        if (lower.Contains("mediamonkey")) return "MediaMonkey";
        if (lower.Contains("strawberry")) return "Strawberry";
        if (lower.Contains("clementine")) return "Clementine";
        if (lower.Contains("harmonoid")) return "Harmonoid";
        if (lower.Contains("feishin")) return "Feishin";
        if (lower.Contains("wacup")) return "WACUP";
        if (lower.Contains("jriver")) return "JRiver";

        // Browsers (including Windows hash-based AUMIDs for Firefox)
        if (lower.Contains("308046b0af4a39cb") || lower.Contains("e7cf176e110c211b") ||
            lower.Contains("firefox") || lower.Contains("mozilla"))
            return "Firefox";
        if (lower.Contains("chrome")) return "Chrome";
        if (lower.Contains("msedge") || lower.Contains("edge")) return "Edge";
        if (lower.Contains("brave")) return "Brave";
        if (lower.Contains("opera")) return "Opera";
        if (lower.Contains("zen")) return "Zen Browser";
        if (lower.Contains("floorp")) return "Floorp";
        if (lower.Contains("vivaldi")) return "Vivaldi";
        if (lower.Contains("waterfox")) return "Waterfox";
        if (lower.Contains("librewolf")) return "LibreWolf";
        if (lower.Contains(".arc") || lower.EndsWith("arc.exe")) return "Arc";

        // General dual audio+video local media players
        if (lower.Contains("microsoft.zunemusic") || lower.Contains("windows.mediaplayer") || lower.Contains("wmplayer"))
            return "Media Player";
        if (lower.Contains("screenbox")) return "Screenbox";
        if (lower.Contains("vlc")) return "VLC";
        if (lower.Contains("mpv")) return "MPV";
        if (lower.Contains("potplayer")) return "PotPlayer";
        if (lower.Contains("mpc-hc") || lower.Contains("mpc-be")) return "MPC-HC";

        // Reverse-DNS AUMIDs like "com.zarz.mornye" (no path separator, not ending in .exe)
        string beforeBang = appId.Split('!')[0];
        if (!beforeBang.Contains('\\') && !beforeBang.Contains('/') &&
            beforeBang.Contains('.') && !beforeBang.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            string lastSegment = beforeBang[(beforeBang.LastIndexOf('.') + 1)..].Trim();
            if (!string.IsNullOrEmpty(lastSegment))
                return ToTitleCaseWord(lastSegment);
        }

        string baseName = Path.GetFileNameWithoutExtension(beforeBang);
        return string.IsNullOrEmpty(baseName) ? "Desktop" : ToTitleCaseWord(baseName);
    }

    private static string ToTitleCaseWord(string word)
    {
        if (string.IsNullOrEmpty(word)) return word;
        return word.Length == 1
            ? word.ToUpperInvariant()
            : char.ToUpperInvariant(word[0]) + word[1..];
    }
}
