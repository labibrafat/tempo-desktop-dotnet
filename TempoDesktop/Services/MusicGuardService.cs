using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TempoDesktop.Services;

public class MusicGuardService
{
    private static readonly HashSet<string> AdultDomainsAndTerms = new(StringComparer.OrdinalIgnoreCase)
    {
        "pornhub", "xvideos", "xnxx", "redtube", "xhamster", "onlyfans", "chaturbate",
        "brazzers", "youporn", "spankbang", "hentai", "rule34", "erome", "tube8",
        "beeg", "porn", "xxx", "nsfw", "erotic", "sex", "camwhores", "fap", "stripchat",
        "eporner", "thumbzilla", "hqporner", "tnaflix", "xmovies", "heavy-r"
    };

    private static readonly HashSet<string> NonMusicTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "podcast", "gameplay", "walkthrough", "speedrun", "tutorial", "webinar",
        "unboxing", "vlog", "asmr", "reaction", "review", "livestream", "news",
        "highlights", "interview", "documentary", "let's play", "lets play",
        "devlog", "trailer", "episode", "ep.", "part 1", "part 2", "full movie"
    };

    private readonly HttpClient _httpClient;
    private readonly ConcurrentDictionary<string, CatalogResult> _catalogCache = new();

    public MusicGuardService(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    }

    public bool IsAdultOrExplicit(string title, string source = "")
    {
        string combined = $"{title} {source}".ToLowerInvariant();
        foreach (var term in AdultDomainsAndTerms)
        {
            if (combined.Contains(term))
                return true;
        }
        return false;
    }

    public bool IsNonMusicVideo(string title)
    {
        string lower = title.ToLowerInvariant();
        foreach (var tag in NonMusicTags)
        {
            string pattern = @"\b" + Regex.Escape(tag) + @"\b";
            if (Regex.IsMatch(lower, pattern, RegexOptions.IgnoreCase))
                return true;
        }
        return false;
    }

    public async Task<CatalogResult> CheckItunesCatalogAsync(string title, string artist = "")
    {
        string cleanT = title.Trim();
        string cleanA = !string.IsNullOrWhiteSpace(artist) &&
                        !artist.Equals("unknown artist", StringComparison.OrdinalIgnoreCase) &&
                        !artist.Equals("youtube", StringComparison.OrdinalIgnoreCase) &&
                        !artist.Equals("chrome", StringComparison.OrdinalIgnoreCase) &&
                        !artist.Equals("edge", StringComparison.OrdinalIgnoreCase)
                        ? artist.Trim() : "";

        string cacheKey = $"{cleanT}|{cleanA}".ToLowerInvariant();
        if (_catalogCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        string query = !string.IsNullOrEmpty(cleanA) ? $"{cleanA} {cleanT}".Trim() : cleanT;
        if (query.Length < 2)
        {
            var empty = new CatalogResult { IsVerified = false };
            _catalogCache[cacheKey] = empty;
            return empty;
        }

        try
        {
            string url = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(query)}&media=music&entity=song&limit=3";
            using var resp = await _httpClient.GetAsync(url);
            if (resp.IsSuccessStatusCode)
            {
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

                        bool tMatch = resTitle.Contains(cleanT, StringComparison.OrdinalIgnoreCase) ||
                                      cleanT.Contains(resTitle, StringComparison.OrdinalIgnoreCase);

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
                            _catalogCache[cacheKey] = result;
                            return result;
                        }
                    }
                }
            }
        }
        catch
        {
            // Network timeout / offline
        }

        var unverified = new CatalogResult { IsVerified = false };
        _catalogCache[cacheKey] = unverified;
        return unverified;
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
