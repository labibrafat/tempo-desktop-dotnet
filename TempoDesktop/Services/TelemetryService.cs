using System.IO;
using System.Text.Json;

namespace TempoDesktop.Services;

public class TelemetryService : IDisposable
{
    private const long MaxLogBytes = 1024 * 1024; // 1 MB

    private readonly ConfigService _configService;
    private readonly string _localLogPath;
    private readonly object _lock = new();

    public TelemetryService(ConfigService configService)
    {
        _configService = configService;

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
                version = "2.1.0-dotnet9",
                properties
            };

            string json = JsonSerializer.Serialize(payload);

            lock (_lock)
            {
                if (File.Exists(_localLogPath) && new FileInfo(_localLogPath).Length > MaxLogBytes)
                {
                    string rotated = _localLogPath + ".old";
                    File.Move(_localLogPath, rotated, overwrite: true);
                }

                File.AppendAllText(_localLogPath, json + Environment.NewLine);
            }
        }
        catch
        {
            // Never crash the app due to telemetry logging
        }
    }

    public void TrackHotkey(string action) => TrackEvent("HotkeyAction", new { action });

    public void Dispose()
    {
    }
}
