using System.Text.Json.Serialization;

namespace TempoDesktop.Models;

public class AppConfig
{
    [JsonPropertyName("paired")]
    public bool Paired { get; set; } = false;

    [JsonPropertyName("phone_ip")]
    public string PhoneIp { get; set; } = "";

    [JsonPropertyName("phone_port")]
    public int PhonePort { get; set; } = 8765;

    [JsonPropertyName("auth_token")]
    public string AuthToken { get; set; } = "";

    [JsonPropertyName("phone_device_name")]
    public string PhoneDeviceName { get; set; } = "";

    [JsonPropertyName("desktop_name")]
    public string DesktopName { get; set; } = "Windows PC";

    [JsonPropertyName("min_listen_seconds")]
    public int MinListenSeconds { get; set; } = 30;

    [JsonPropertyName("min_completion_percent")]
    public int MinCompletionPercent { get; set; } = 50;

    [JsonPropertyName("sync_interval_seconds")]
    public int SyncIntervalSeconds { get; set; } = 15;

    [JsonPropertyName("auto_discover")]
    public bool AutoDiscover { get; set; } = true;

    [JsonPropertyName("autostart")]
    public bool Autostart { get; set; } = false;

    [JsonPropertyName("track_browsers")]
    public bool TrackBrowsers { get; set; } = true;

    [JsonPropertyName("audio_recognition_enabled")]
    public bool AudioRecognitionEnabled { get; set; } = true;

    [JsonPropertyName("strict_music_shield")]
    public bool StrictMusicShield { get; set; } = true;

    [JsonPropertyName("discord_rpc_enabled")]
    public bool DiscordRpcEnabled { get; set; } = true;

    [JsonPropertyName("play_pause_hotkey")]
    public string PlayPauseHotkey { get; set; } = "Control+Alt+P";

    [JsonPropertyName("next_hotkey")]
    public string NextHotkey { get; set; } = "Control+Alt+Right";

    [JsonPropertyName("previous_hotkey")]
    public string PreviousHotkey { get; set; } = "Control+Alt+Left";

    [JsonPropertyName("telemetry_enabled")]
    public bool TelemetryEnabled { get; set; } = false;

    [JsonPropertyName("preferred_session")]
    public string PreferredSession { get; set; } = "Auto";

    [JsonPropertyName("theme")]
    public string Theme { get; set; } = "Dark";

    [JsonIgnore]
    public bool IsPaired => Paired && !string.IsNullOrWhiteSpace(AuthToken);
}
