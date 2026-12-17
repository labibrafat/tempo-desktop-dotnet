using System.IO;
using TempoDesktop.Services;
using Xunit;

namespace TempoDesktop.Tests;

public class ConfigAndTelemetryTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configFile;

    public ConfigAndTelemetryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"tempo_cfg_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _configFile = Path.Combine(_tempDir, "config.json");
    }

    [Fact]
    public void ConfigService_DefaultValues_MatchUserRequirements()
    {
        var configService = new ConfigService(_configFile);
        var cfg = configService.Config;

        Assert.Equal("Control+Alt+P", cfg.PlayPauseHotkey);
        Assert.Equal("Control+Alt+Right", cfg.NextHotkey);
        Assert.Equal("Control+Alt+Left", cfg.PreviousHotkey);
        Assert.False(cfg.TelemetryEnabled);
        Assert.Equal("Auto", cfg.PreferredSession);
        Assert.Equal("Dark", cfg.Theme);
    }

    [Fact]
    public void ConfigService_Update_PersistsChangesToFile()
    {
        var configService = new ConfigService(_configFile);
        configService.Update(c =>
        {
            c.PlayPauseHotkey = "Ctrl+Shift+P";
            c.PreferredSession = "Spotify";
            c.TelemetryEnabled = true;
        });

        // Load new instance from same file
        var reloaded = new ConfigService(_configFile);
        Assert.Equal("Ctrl+Shift+P", reloaded.Config.PlayPauseHotkey);
        Assert.Equal("Spotify", reloaded.Config.PreferredSession);
        Assert.True(reloaded.Config.TelemetryEnabled);
    }

    [Fact]
    public void TelemetryService_WhenDisabled_DoesNotThrow()
    {
        var configService = new ConfigService(_configFile);
        configService.Update(c => c.TelemetryEnabled = false);

        using var telemetry = new TelemetryService(configService);
        Assert.False(telemetry.IsEnabled);

        // Tracking should be safe and no-op
        telemetry.TrackEvent("TestEvent", new { foo = "bar" });
        telemetry.TrackHotkey("PlayPause");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }
        catch { }
    }
}
