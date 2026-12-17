using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using TempoDesktop.Models;

namespace TempoDesktop.Services;

public class TelemetryService : IDisposable
{
    private readonly ConfigService _configService;
    private readonly HttpClient _httpClient;
    private readonly string _localLogPath;
    private readonly object _lock = new();

    public TelemetryService(ConfigService configService, HttpClient? httpClient = null)
    {
        _configService = configService;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TempoDesktop");
        Directory.CreateDirectory(appData);
        _localLogPath = Path.Combine(appData, "telemetry.jsonl");
    }

    public bool IsEnabled => _configService.Config.TelemetryEnabled;

    public void TrackEvent(string eventName, object? properties = null)
    {
        if (!IsEnabled) return;

        try
        {
            var payload = new
            {
                eventName,
                timestamp = DateTime.UtcNow.ToString("o"),
                platform = "Windows",
                version = "2.0.0-dotnet9",
                properties
            };

            string json = JsonSerializer.Serialize(payload);

            lock (_lock)
            {
                File.AppendAllText(_localLogPath, json + Environment.NewLine);
            }
        }
        catch
        {
            // Fail silently; telemetry should never crash the app
        }
    }

    public void TrackHotkey(string action)
    {
        TrackEvent("HotkeyAction", new { action });
    }

    public void TrackPlayback(string source, long durationMs, bool qualified)
    {
        TrackEvent("Playback", new { source, durationMs, qualified });
    }

    public void TrackError(string context, string message)
    {
        TrackEvent("Error", new { context, message });
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
