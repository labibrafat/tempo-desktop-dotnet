using System.Text.RegularExpressions;

namespace TempoDesktop.Helpers;

public static class TitleCleaner
{
    private static readonly Regex[] JunkRegexes = new[]
    {
        new Regex(@"\s*[\(\[][^)\]]*?(?:official|lyric|visualizer|audio|hd|4k|remaster|extended\s+mix|music\s+video|live\s+at)[^)\]]*?[\)\]]", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new Regex(@"\s*\|\s*topic$", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new Regex(@"\s*-\s*(?:youtube|soundcloud|vevo)$", RegexOptions.IgnoreCase | RegexOptions.Compiled)
    };

    private static readonly HashSet<string> GenericArtists = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "youtube", "chrome", "edge", "firefox", "brave", "opera", "desktop", "unknown artist", "unknown"
    };

    public static (string Title, string Artist, string Album) CleanMediaTitle(string rawTitle, string rawArtist = "", string rawAlbum = "")
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return ("", string.IsNullOrWhiteSpace(rawArtist) ? "Unknown Artist" : rawArtist.Trim(), rawAlbum?.Trim() ?? "");
        }

        string title = rawTitle.Trim();
        string artist = rawArtist?.Trim() ?? "";
        string album = rawAlbum?.Trim() ?? "";

        // Strip trailing topic or platform noise
        title = Regex.Replace(title, @"\s*\|\s*topic$", "", RegexOptions.IgnoreCase).Trim();
        title = Regex.Replace(title, @"\s*-\s*(?:youtube|soundcloud|vevo)$", "", RegexOptions.IgnoreCase).Trim();

        // If artist is generic or empty, try splitting "Artist - Title"
        if (GenericArtists.Contains(artist))
        {
            if (title.Contains(" - "))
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

        // Apply junk patterns
        foreach (var reg in JunkRegexes)
        {
            title = reg.Replace(title, "").Trim();
        }

        // Collapse multiple whitespace and trim quotes/dashes
        title = Regex.Replace(title, @"\s+", " ").Trim(' ', '-', '"', '\'');
        artist = Regex.Replace(artist, @"\s+", " ").Trim(' ', '-', '"', '\'');

        if (GenericArtists.Contains(artist))
        {
            artist = "Unknown Artist";
        }

        return (title, artist, album);
    }
}
