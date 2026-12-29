using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using TempoDesktop.Models;

namespace TempoDesktop.Services;

public class LyricsService : IDisposable
{
    private const int MaxCacheEntries = 100;

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ConcurrentDictionary<string, LyricsResult> _lyricsCache = new();
    private static readonly Regex LrcTimeRegex = new(@"^\[(\d+):(\d+(?:\.\d+)?)\](.*)$", RegexOptions.Compiled);

    public LyricsService(HttpClient? httpClient = null)
    {
        _ownsHttpClient = httpClient == null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "TempoDesktopSync/2.1 (Windows .NET 9)");
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _httpClient.Dispose();
    }

    public async Task<LyricsResult> GetLyricsAsync(string title, string artist, string album = "", long durationMs = 0)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist) || artist.Equals("unknown artist", StringComparison.OrdinalIgnoreCase))
        {
            return new LyricsResult { Found = false };
        }

        string cacheKey = $"{artist}|{title}".ToLowerInvariant();
        if (_lyricsCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        try
        {
            string url = $"https://lrclib.net/api/get?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
            if (!string.IsNullOrEmpty(album)) url += $"&album_name={Uri.EscapeDataString(album)}";
            if (durationMs > 0) url += $"&duration={durationMs / 1000}";

            using var resp = await _httpClient.GetAsync(url);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync());
                var result = ParseLyricsElement(doc.RootElement);
                CacheResult(cacheKey, result);
                return result;
            }

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                string searchUrl = $"https://lrclib.net/api/search?q={Uri.EscapeDataString($"{artist} {title}")}";
                using var searchResp = await _httpClient.GetAsync(searchUrl);
                if (searchResp.IsSuccessStatusCode)
                {
                    using var searchDoc = await JsonDocument.ParseAsync(await searchResp.Content.ReadAsStreamAsync());
                    if (searchDoc.RootElement.ValueKind == JsonValueKind.Array && searchDoc.RootElement.GetArrayLength() > 0)
                    {
                        var result = ParseLyricsElement(searchDoc.RootElement[0]);
                        CacheResult(cacheKey, result);
                        return result;
                    }

                    // Legitimate 404 + empty search — cache as not found
                    var notFound = new LyricsResult { Found = false };
                    CacheResult(cacheKey, notFound);
                    return notFound;
                }
            }

            // Transient HTTP failure — do NOT cache
            return new LyricsResult { Found = false };
        }
        catch (Exception ex)
        {
            // Network/timeout error — do NOT cache transient failures
            Console.WriteLine($"[Lyrics] Fetch error: {ex.Message}");
            return new LyricsResult { Found = false };
        }
    }

    private void CacheResult(string key, LyricsResult result)
    {
        if (_lyricsCache.Count >= MaxCacheEntries)
        {
            _lyricsCache.Clear();
        }
        _lyricsCache[key] = result;
    }

    private static LyricsResult ParseLyricsElement(JsonElement root)
    {
        string? syncedRaw = root.TryGetProperty("syncedLyrics", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        string plainRaw = root.TryGetProperty("plainLyrics", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
        bool isInstrumental = root.TryGetProperty("instrumental", out var inst) && inst.ValueKind == JsonValueKind.True;

        var parsedSynced = !string.IsNullOrEmpty(syncedRaw) ? ParseSyncedLrc(syncedRaw) : new List<LyricsLine>();

        return new LyricsResult
        {
            Found = parsedSynced.Count > 0 || !string.IsNullOrEmpty(plainRaw) || isInstrumental,
            Synced = parsedSynced,
            Plain = plainRaw,
            Instrumental = isInstrumental
        };
    }

    private static List<LyricsLine> ParseSyncedLrc(string lrcText)
    {
        var lines = new List<LyricsLine>();
        using var reader = new StringReader(lrcText);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            line = line.Trim();
            if (string.IsNullOrEmpty(line)) continue;

            var match = LrcTimeRegex.Match(line);
            if (match.Success)
            {
                if (int.TryParse(match.Groups[1].Value, out int min) &&
                    double.TryParse(match.Groups[2].Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double sec))
                {
                    double totalSec = Math.Round(min * 60 + sec, 2);
                    string text = match.Groups[3].Value.Trim();
                    lines.Add(new LyricsLine { Time = totalSec, Text = text });
                }
            }
        }

        return lines.OrderBy(x => x.Time).ToList();
    }
}
