using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using TempoDesktop.Models;

namespace TempoDesktop.Services;

public class LyricsService
{
    private readonly HttpClient _httpClient;
    private readonly ConcurrentDictionary<string, LyricsResult> _lyricsCache = new();
    private static readonly Regex LrcTimeRegex = new(@"^\[(\d+):(\d+(?:\.\d+)?)\](.*)$", RegexOptions.Compiled);

    public LyricsService(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "TempoDesktopSync/2.0 (Windows .NET 9)");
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
            JsonDocument? doc = null;

            if (resp.IsSuccessStatusCode)
            {
                doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync());
            }
            else if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // Fallback search
                string searchUrl = $"https://lrclib.net/api/search?q={Uri.EscapeDataString($"{artist} {title}")}";
                using var searchResp = await _httpClient.GetAsync(searchUrl);
                if (searchResp.IsSuccessStatusCode)
                {
                    var searchDoc = await JsonDocument.ParseAsync(await searchResp.Content.ReadAsStreamAsync());
                    if (searchDoc.RootElement.ValueKind == JsonValueKind.Array && searchDoc.RootElement.GetArrayLength() > 0)
                    {
                        doc = JsonDocument.Parse(searchDoc.RootElement[0].GetRawText());
                    }
                }
            }

            if (doc != null)
            {
                var root = doc.RootElement;
                string? syncedRaw = root.TryGetProperty("syncedLyrics", out var s) ? s.GetString() : null;
                string plainRaw = root.TryGetProperty("plainLyrics", out var p) ? p.GetString() ?? "" : "";
                bool isInstrumental = root.TryGetProperty("instrumental", out var inst) && inst.GetBoolean();

                var parsedSynced = !string.IsNullOrEmpty(syncedRaw) ? ParseSyncedLrc(syncedRaw) : new List<LyricsLine>();

                var result = new LyricsResult
                {
                    Found = parsedSynced.Count > 0 || !string.IsNullOrEmpty(plainRaw) || isInstrumental,
                    Synced = parsedSynced,
                    Plain = plainRaw,
                    Instrumental = isInstrumental
                };

                _lyricsCache[cacheKey] = result;
                return result;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Lyrics] Fetch error: {ex.Message}");
        }

        var notFound = new LyricsResult { Found = false };
        _lyricsCache[cacheKey] = notFound;
        return notFound;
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
