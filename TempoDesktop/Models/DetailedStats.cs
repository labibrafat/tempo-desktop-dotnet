using System.Text.Json.Serialization;

namespace TempoDesktop.Models;

public class DetailedStats
{
    [JsonPropertyName("total_plays")]
    public long TotalPlays { get; set; }

    [JsonPropertyName("total_listen_ms")]
    public long TotalListenMs { get; set; }

    [JsonPropertyName("today_plays")]
    public long TodayPlays { get; set; }

    [JsonPropertyName("today_listen_ms")]
    public long TodayListenMs { get; set; }

    [JsonPropertyName("top_artist")]
    public string TopArtist { get; set; } = "—";

    [JsonPropertyName("sources")]
    public List<SourceStat> Sources { get; set; } = new();

    [JsonIgnore]
    public string FormattedTotalListenHours => $"{TotalListenMs / 3600000.0:F1} hrs";

    [JsonIgnore]
    public string FormattedTodayListenMinutes => $"{TodayListenMs / 60000.0:F0} min";
}

public class SourceStat
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("count")]
    public long Count { get; set; }
}

public class DailyScrobbleStat
{
    [JsonPropertyName("day")]
    public string Day { get; set; } = "";

    [JsonPropertyName("scrobbles")]
    public int Scrobbles { get; set; }

    [JsonPropertyName("minutes")]
    public double Minutes { get; set; }
}

public class LyricsLine
{
    [JsonPropertyName("time")]
    public double Time { get; set; }

    [JsonPropertyName("text")]
    public string Text { get; set; } = "";
}

public class LyricsResult
{
    [JsonPropertyName("found")]
    public bool Found { get; set; }

    [JsonPropertyName("synced")]
    public List<LyricsLine> Synced { get; set; } = new();

    [JsonPropertyName("plain")]
    public string Plain { get; set; } = "";

    [JsonPropertyName("instrumental")]
    public bool Instrumental { get; set; }
}

public class PairingInfo
{
    [JsonPropertyName("token")]
    public string Token { get; set; } = "";

    [JsonPropertyName("desktop_ip")]
    public string DesktopIp { get; set; } = "";

    [JsonPropertyName("desktop_port")]
    public int DesktopPort { get; set; } = 8766;

    [JsonPropertyName("qr_payload")]
    public string QrPayload { get; set; } = "";

    [JsonPropertyName("paired")]
    public bool Paired { get; set; }

    [JsonPropertyName("detected_phone_ip")]
    public string DetectedPhoneIp { get; set; } = "";
}
