using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TempoDesktop.Services;

public class MusicGuardService : IDisposable
{
    private const int MaxCacheEntries = 500;

    private static readonly string[] AdultDomainSubstrings =
    {
        "pornhub", "xvideos", "xnxx", "redtube", "xhamster", "onlyfans", "chaturbate",
        "brazzers", "youporn", "spankbang", "rule34", "erome", "tube8", "beeg",
        "eporner", "thumbzilla", "hqporner", "tnaflix", "xmovies", "heavy-r", "camwhores"
    };

    private static readonly Regex ExplicitTermRegex = new(
        @"\b(?:porn|xxx|nsfw|hentai|erotic|fap|stripchat)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex NonMusicTagRegex = new(
        @"\b(?:podcast|gameplay|walkthrough|speedrun|tutorial|webinar|unboxing|vlog|asmr|reaction|review|livestream|news|highlights|interview|documentary|let'?s\s+play|devlog|trailer|episode|ep\.|part\s+\d+|full\s+movie)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex VideoExtensionRegex = new(
        @"\.(?:mp4|mkv|avi|mov|wmv|webm|flv|m4v|ts|mpg|mpeg)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex VideoReleaseTagRegex = new(
        @"(?:\bS\d{1,2}E\d{1,2}\b|\b(?:1080p|720p|2160p|bluray|bdrip|web-dl|webrip|hdrip|dvdrip|x264|x265|hevc|remux)\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> BlockedPlatformTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "facebook", "instagram", "tiktok", "reddit", "twitter", "x", "youtube",
        "twitch", "netflix", "prime video", "disney+", "hulu", "discord",
        "whatsapp", "telegram", "messenger", "zoom", "google meet", "microsoft teams",
        "reels", "shorts", "home", "watch", "video", "feed", "notifications",
        "explore", "stories", "messages", "inbox", "new tab", "google"
    };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ConcurrentDictionary<string, CatalogResult> _catalogCache = new();

    public MusicGuardService(HttpClient? httpClient = null)
    {
        _ownsHttpClient = httpClient == null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _httpClient.Dispose();
    }

    public bool IsBlockedPlatformTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return true;
        string trimmed = title.Trim();
        return BlockedPlatformTitles.Contains(trimmed);
    }

    public bool IsAdultOrExplicit(string title, string source = "")
    {
        string combined = $"{title} {source}".ToLowerInvariant();
        foreach (var domain in AdultDomainSubstrings)
        {
            if (combined.Contains(domain, StringComparison.Ordinal))
                return true;
        }
        return ExplicitTermRegex.IsMatch(combined);
    }

    public bool IsNonMusicVideo(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        return NonMusicTagRegex.IsMatch(title);
    }

    public bool IsLocalVideoFile(string? rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle)) return false;
        string trimmed = rawTitle.Trim();
        return VideoExtensionRegex.IsMatch(trimmed) || VideoReleaseTagRegex.IsMatch(trimmed);
    }

    public async Task<CatalogResult> CheckItunesCatalogAsync(string title, string artist = "")
    {
        string cleanT = title.Trim();
        if (cleanT.Length < 2 || IsBlockedPlatformTitle(cleanT))
        {
            return new CatalogResult { IsVerified = false };
        }

        string cleanA = !string.IsNullOrWhiteSpace(artist) &&
                        !artist.Equals("unknown artist", StringComparison.OrdinalIgnoreCase) &&
                        !artist.Equals("youtube", StringComparison.OrdinalIgnoreCase) &&
                        !artist.Equals("chrome", StringComparison.OrdinalIgnoreCase) &&
                        !artist.Equals("edge", StringComparison.OrdinalIgnoreCase) &&
                        !artist.Equals("firefox", StringComparison.OrdinalIgnoreCase) &&
                        !artist.Equals("brave", StringComparison.OrdinalIgnoreCase) &&
                        !artist.Equals("opera", StringComparison.OrdinalIgnoreCase)
                        ? artist.Trim() : "";

        // Without an artist, reject short/single generic words (prevents "Facebook" -> "Facebook Story")
        if (string.IsNullOrEmpty(cleanA) && cleanT.Length < 6)
        {
            return new CatalogResult { IsVerified = false };
        }

        string cacheKey = $"{cleanT}|{cleanA}".ToLowerInvariant();
        if (_catalogCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        string query = !string.IsNullOrEmpty(cleanA) ? $"{cleanA} {cleanT}".Trim() : cleanT;

        try
        {
            string url = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(query)}&media=music&entity=song&limit=5";
            using var resp = await _httpClient.GetAsync(url);
            if (!resp.IsSuccessStatusCode)
            {
                // Transient HTTP failure — do NOT cache!
                return new CatalogResult { IsVerified = false };
            }

            using var stream = await resp.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);
            if (doc.RootElement.TryGetProperty("results", out var results) && results.GetArrayLength() > 0)
            {
                foreach (var item in results.EnumerateArray())
                {
                    string resTitle = item.TryGetProperty("trackName", out var tn) ? tn.GetString() ?? "" : "";
                    string resArtist = item.TryGetProperty("artistName", out var an) ? an.GetString() ?? "" : "";
                    string resAlbum = item.TryGetProperty("collectionName", out var cn) ? cn.GetString() ?? "" : "";
                    string resArt = item.TryGetProperty("artworkUrl100", out var aw) ? (aw.GetString() ?? "").Replace("100x100bb", "600x600bb") : "";

                    bool tMatch = IsStrongTitleMatch(cleanT, resTitle, requireExact: string.IsNullOrEmpty(cleanA));
                    bool aMatch = string.IsNullOrEmpty(cleanA) ||
                                  resArtist.Contains(cleanA, StringComparison.OrdinalIgnoreCase) ||
                                  cleanA.Contains(resArtist, StringComparison.OrdinalIgnoreCase);

                    if (tMatch && aMatch)
                    {
                        var result = new CatalogResult
                        {
                            IsVerified = true,
                            VerifiedTitle = resTitle,
                            VerifiedArtist = resArtist,
                            VerifiedAlbum = resAlbum,
                            ArtworkUrl = resArt
                        };
                        CacheResult(cacheKey, result);
                        return result;
                    }
                }
            }

            var unverified = new CatalogResult { IsVerified = false };
            CacheResult(cacheKey, unverified);
            return unverified;
        }
        catch
        {
            // Network timeout / offline — do NOT cache transient failures!
            return new CatalogResult { IsVerified = false };
        }
    }

    private void CacheResult(string key, CatalogResult result)
    {
        if (_catalogCache.Count >= MaxCacheEntries)
        {
            _catalogCache.Clear();
        }
        _catalogCache[key] = result;
    }

    internal static bool IsStrongTitleMatch(string queryTitle, string candidateTitle, bool requireExact)
    {
        if (string.IsNullOrWhiteSpace(queryTitle) || string.IsNullOrWhiteSpace(candidateTitle))
            return false;

        string q = queryTitle.Trim();
        string c = candidateTitle.Trim();

        if (string.Equals(q, c, StringComparison.OrdinalIgnoreCase))
            return true;

        if (requireExact)
            return false;

        if (c.Contains(q, StringComparison.OrdinalIgnoreCase) || q.Contains(c, StringComparison.OrdinalIgnoreCase))
        {
            double ratio = (double)Math.Min(q.Length, c.Length) / Math.Max(q.Length, c.Length);
            return ratio >= 0.70;
        }

        return false;
    }
}

public class CatalogResult
{
    public bool IsVerified { get; set; }
    public string? VerifiedTitle { get; set; }
    public string? VerifiedArtist { get; set; }
    public string? VerifiedAlbum { get; set; }
    public string? ArtworkUrl { get; set; }
}
