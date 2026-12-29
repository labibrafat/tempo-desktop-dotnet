using System.Text.RegularExpressions;

namespace TempoDesktop.Helpers;

public static class TitleCleaner
{
    private static readonly Regex NotificationPrefixRegex = new(@"^\(\d+\)\s+", RegexOptions.Compiled);
    private static readonly Regex AudioExtensionRegex = new(@"\.(?:mp3|flac|wav|m4a|aac|ogg|opus|wma|alac|aiff|ape|wv|mka)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex LeadingTrackNumberRegex = new(@"^\d{1,2}\s*(?:\.\s+|\s+-\s+|_)", RegexOptions.Compiled);

    private static readonly Regex[] SuffixStripRegexes =
    {
        new(@"\s*\|\s*topic$", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\s*[-•|]\s*(?:youtube\s+music|youtube|soundcloud|vevo|facebook|instagram|tiktok|twitch)$", RegexOptions.IgnoreCase | RegexOptions.Compiled),
    };

    private static readonly Regex[] JunkRegexes =
    {
        new(@"\s*[\(\[][^)\]]*?(?:official|lyric|visualizer|audio|hd|4k|remaster|extended\s+mix|music\s+video|live\s+at)[^)\]]*?[\)\]]", RegexOptions.IgnoreCase | RegexOptions.Compiled),
    };

    private static readonly Regex MultiWhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    private static readonly HashSet<string> GenericArtists = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "youtube", "youtube music", "chrome", "edge", "firefox", "brave", "opera",
        "zen browser", "vivaldi", "arc", "desktop", "unknown artist", "unknown",
        "media player", "screenbox", "potplayer", "vlc", "mpv", "mpc-hc"
    };

    public static bool HasAudioFileExtension(string? rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle)) return false;
        return AudioExtensionRegex.IsMatch(rawTitle.Trim());
    }

    public static (string Title, string Artist, string Album) CleanMediaTitle(string rawTitle, string rawArtist = "", string rawAlbum = "")
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return ("", string.IsNullOrWhiteSpace(rawArtist) ? "Unknown Artist" : rawArtist.Trim(), rawAlbum?.Trim() ?? "");
        }

        string title = NotificationPrefixRegex.Replace(rawTitle.Trim(), "").Trim();
        string artist = rawArtist?.Trim() ?? "";
        string album = rawAlbum?.Trim() ?? "";

        // Strip trailing topic or platform suffixes
        foreach (var reg in SuffixStripRegexes)
        {
            title = reg.Replace(title, "").Trim();
        }

        // Local audio filename cleaning: strip extension, strip 01./01 -/01_ prefix, normalize underscore-only names
        bool hasAudioExt = HasAudioFileExtension(title);
        if (hasAudioExt)
        {
            title = AudioExtensionRegex.Replace(title, "").Trim();
        }
        title = LeadingTrackNumberRegex.Replace(title, "").Trim();
        if (hasAudioExt && !title.Contains(' ') && title.Contains('_'))
        {
            title = title.Replace('_', ' ').Trim();
        }

        // Strip matching outer quotes BEFORE splitting "Artist - Title" so `"Artist - Song"` splits cleanly
        title = StripMatchingOuterQuotes(title);

        // If artist is generic or empty, try splitting "Artist - Title"
        if (GenericArtists.Contains(artist))
        {
            if (title.Contains(" - ", StringComparison.Ordinal))
            {
                var parts = title.Split(new[] { " - " }, 2, StringSplitOptions.None);
                string candidateArtist = parts[0].Trim();
                string candidateTitle = parts[1].Trim();

                if (candidateArtist.Length is >= 1 and <= 60 && !string.IsNullOrEmpty(candidateTitle))
                {
                    artist = candidateArtist;
                    title = candidateTitle;
                }
            }
        }

        // Strip bracketed noise like (Official Video)
        foreach (var reg in JunkRegexes)
        {
            title = reg.Replace(title, "").Trim();
        }

        // Collapse whitespace and trim surrounding spaces/dashes
        title = MultiWhitespaceRegex.Replace(title, " ").Trim(' ', '-');
        artist = MultiWhitespaceRegex.Replace(artist, " ").Trim(' ', '-');

        // Only strip MATCHING outer quote pairs so titles like `"Slut!" (Taylor's Version)` stay intact
        title = StripMatchingOuterQuotes(title);
        artist = StripMatchingOuterQuotes(artist);

        if (GenericArtists.Contains(artist))
        {
            artist = "Unknown Artist";
        }

        return (title, artist, album);
    }

    private static string StripMatchingOuterQuotes(string value)
    {
        if (value.Length >= 2)
        {
            if ((value[0] == '"' && value[^1] == '"') ||
                (value[0] == '\'' && value[^1] == '\''))
            {
                return value[1..^1].Trim();
            }
        }
        return value;
    }
}
