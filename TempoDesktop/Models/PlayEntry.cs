using System.Text.Json.Serialization;

namespace TempoDesktop.Models;

public class PlayEntry
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("artist")]
    public string Artist { get; set; } = "";

    [JsonPropertyName("album")]
    public string Album { get; set; } = "";

    [JsonPropertyName("duration_ms")]
    public long DurationMs { get; set; }

    [JsonPropertyName("listened_ms")]
    public long ListenedMs { get; set; }

    [JsonPropertyName("source_app")]
    public string SourceApp { get; set; } = "Desktop";

    [JsonPropertyName("timestamp_utc")]
    public long TimestampUtc { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = "queued"; // queued, synced, failed

    [JsonPropertyName("retry_count")]
    public int RetryCount { get; set; }

    [JsonPropertyName("error_message")]
    public string? ErrorMessage { get; set; }

    [JsonPropertyName("created_at")]
    public long CreatedAt { get; set; }

    [JsonPropertyName("thumbnail")]
    public string? Thumbnail { get; set; }

    [JsonIgnore]
    public DateTime LocalTime => DateTimeOffset.FromUnixTimeMilliseconds(TimestampUtc).LocalDateTime;

    [JsonIgnore]
    public string FormattedDuration => TimeSpan.FromMilliseconds(DurationMs).ToString(@"m\:ss");

    [JsonIgnore]
    public string FormattedTime => LocalTime.ToString("MMM d, h:mm tt");
}
