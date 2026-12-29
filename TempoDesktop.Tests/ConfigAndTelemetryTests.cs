using System.IO;
using TempoDesktop.Services;
using TempoDesktop.ViewModels;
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
        Assert.Equal("Obsidian", cfg.Theme);
        Assert.Equal("Silver", cfg.Accent);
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

    [Fact]
    public void ConfigService_GetSnapshot_ReturnsIsolatedClone()
    {
        var configService = new ConfigService(_configFile);
        configService.Update(c =>
        {
            c.PhoneIp = "192.168.1.50";
            c.AuthToken = "initial-token";
        });

        var snap = configService.GetSnapshot();
        snap.PhoneIp = "10.9.9.9";
        snap.AuthToken = "mutated";

        Assert.Equal("192.168.1.50", configService.Config.PhoneIp);
        Assert.Equal("initial-token", configService.Config.AuthToken);

        var snapBeforeUpdate = configService.GetSnapshot();
        configService.Update(c =>
        {
            c.PhoneIp = "192.168.0.20";
            c.AuthToken = "updated-token";
        });

        Assert.Equal("192.168.1.50", snapBeforeUpdate.PhoneIp);
        Assert.Equal("initial-token", snapBeforeUpdate.AuthToken);
    }

    [Fact]
    public void App_IsFatalException_DetectsFatalAndNonFatal()
    {
        Assert.True(App.IsFatalException(new OutOfMemoryException()));
        Assert.True(App.IsFatalException(new InvalidOperationException("wrap", new OutOfMemoryException())));
        Assert.False(App.IsFatalException(new InvalidOperationException("normal error")));
        Assert.False(App.IsFatalException(null));
    }

    [Fact]
    public void ConfigService_LegacyDarkTheme_MigratesToObsidian()
    {
        File.WriteAllText(_configFile, "{\"theme\":\"Dark\",\"paired\":false}");
        var configService = new ConfigService(_configFile);
        Assert.Equal("Obsidian", configService.Config.Theme);
        Assert.Equal("Silver", configService.Config.Accent);
    }

    [Fact]
    public void ThemeService_ResolvePalette_SupportsAllBasesAndAccentsWithSafeFallback()
    {
        foreach (var t in ThemeService.BaseThemes)
        {
            foreach (var a in ThemeService.AccentChoices)
            {
                var p = ThemeService.ResolvePalette(t.Key, a.Key);
                Assert.Equal(t.Key, p.ThemeKey);
                Assert.Equal(a.Key, p.AccentKey);
                Assert.Equal(System.Windows.Media.ColorConverter.ConvertFromString(t.BgHex), p.Bg);
                Assert.Equal(System.Windows.Media.ColorConverter.ConvertFromString(a.Hex), p.Accent);
            }
        }

        var fallback = ThemeService.ResolvePalette("UnknownBase", "UnknownAccent");
        Assert.Equal("Obsidian", fallback.ThemeKey);
        Assert.Equal("Silver", fallback.AccentKey);
    }

    [Fact]
    public void SettingsViewModel_DraftDesktopName_SavesExplicitly()
    {
        var configService = new ConfigService(_configFile);
        var vm = new SettingsViewModel(configService, isAutostartEnabledProvider: () => false);

        vm.DraftDesktopName = "  Studio PC  ";
        Assert.True(vm.HasUnsavedDesktopName);
        Assert.Equal("Windows PC", configService.GetSnapshot().DesktopName);

        vm.SaveDesktopName();
        Assert.False(vm.HasUnsavedDesktopName);
        Assert.True(vm.DesktopNameSavedFlash);
        Assert.Equal("Studio PC", configService.GetSnapshot().DesktopName);
        Assert.Equal("Studio PC", vm.DraftDesktopName);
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
