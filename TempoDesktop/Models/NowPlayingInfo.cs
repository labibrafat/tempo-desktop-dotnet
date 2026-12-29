using System.Text.Json.Serialization;

namespace TempoDesktop.Models;

public class NowPlayingInfo
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("artist")]
    public string Artist { get; set; } = "";

    [JsonPropertyName("album")]
    public string Album { get; set; } = "";

    [JsonPropertyName("source")]
    public string Source { get; set; } = "Desktop";

    [JsonPropertyName("duration_ms")]
    public long DurationMs { get; set; }

    [JsonPropertyName("listened_ms")]
    public long ListenedMs { get; set; }

    [JsonPropertyName("position_ms")]
    public long PositionMs { get; set; }

    [JsonPropertyName("is_playing")]
    public bool IsPlaying { get; set; }

    [JsonPropertyName("can_seek")]
    public bool CanSeek { get; set; }

    [JsonPropertyName("is_logged")]
    public bool IsLogged { get; set; }

    [JsonPropertyName("thumbnail")]
    public string? Thumbnail { get; set; }

    [JsonIgnore]
    public long DisplayPositionMs => PositionMs > 0 ? PositionMs : ListenedMs;

    [JsonIgnore]
    public double ProgressPercent => DurationMs > 0 ? Math.Min(100.0, (double)DisplayPositionMs / DurationMs * 100.0) : 0;

    [JsonIgnore]
    public string FormattedDuration => DurationMs > 0 ? TimeSpan.FromMilliseconds(DurationMs).ToString(@"m\:ss") : "--:--";

    [JsonIgnore]
    public string FormattedElapsed => TimeSpan.FromMilliseconds(DisplayPositionMs).ToString(@"m\:ss");
}
