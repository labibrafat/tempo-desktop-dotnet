using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using TempoDesktop.Models;
using TempoDesktop.Services;

namespace TempoDesktop.ViewModels;

public class SettingsViewModel : INotifyPropertyChanged
{
    private readonly ConfigService _configService;
    private readonly MediaSessionManager? _sessionManager;
    private readonly TelemetryService? _telemetryService;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? SettingsChanged;

    public ObservableCollection<string> AvailableSessions { get; } = new() { "Auto", "Spotify", "Chrome", "Edge", "Firefox" };

    public SettingsViewModel(ConfigService configService, MediaSessionManager? sessionManager = null, TelemetryService? telemetryService = null)
    {
        _configService = configService;
        _sessionManager = sessionManager;
        _telemetryService = telemetryService;

        RefreshAvailableSessions();
    }

    public void RefreshAvailableSessions()
    {
        if (_sessionManager != null)
        {
            var detected = _sessionManager.GetAvailableSessionNames();
            foreach (var name in detected)
            {
                if (!AvailableSessions.Contains(name))
                {
                    AvailableSessions.Add(name);
                }
            }
        }
    }

    public AppConfig Config => _configService.Config;

    public string PlayPauseHotkey
    {
        get => _configService.Config.PlayPauseHotkey;
        set
        {
            if (_configService.Config.PlayPauseHotkey != value)
            {
                _configService.Update(c => c.PlayPauseHotkey = value);
                OnPropertyChanged();
                SettingsChanged?.Invoke();
            }
        }
    }

    public string NextHotkey
    {
        get => _configService.Config.NextHotkey;
        set
        {
            if (_configService.Config.NextHotkey != value)
            {
                _configService.Update(c => c.NextHotkey = value);
                OnPropertyChanged();
                SettingsChanged?.Invoke();
            }
        }
    }

    public string PreviousHotkey
    {
        get => _configService.Config.PreviousHotkey;
        set
        {
            if (_configService.Config.PreviousHotkey != value)
            {
                _configService.Update(c => c.PreviousHotkey = value);
                OnPropertyChanged();
                SettingsChanged?.Invoke();
            }
        }
    }

    public bool TelemetryEnabled
    {
        get => _configService.Config.TelemetryEnabled;
        set
        {
            if (_configService.Config.TelemetryEnabled != value)
            {
                _configService.Update(c => c.TelemetryEnabled = value);
                OnPropertyChanged();
                SettingsChanged?.Invoke();
                if (value)
                {
                    _telemetryService?.TrackEvent("TelemetryOptIn");
                }
            }
        }
    }

    public string PreferredSession
    {
        get => _configService.Config.PreferredSession;
        set
        {
            if (_configService.Config.PreferredSession != value)
            {
                _configService.Update(c => c.PreferredSession = value);
                OnPropertyChanged();
                SettingsChanged?.Invoke();
            }
        }
    }

    public bool Autostart
    {
        get => _configService.Config.Autostart;
        set
        {
            if (_configService.Config.Autostart != value)
            {
                _configService.Update(c => c.Autostart = value);
                AutostartService.SetAutostart(value);
                OnPropertyChanged();
            }
        }
    }

    public bool TrackBrowsers
    {
        get => _configService.Config.TrackBrowsers;
        set
        {
            if (_configService.Config.TrackBrowsers != value)
            {
                _configService.Update(c => c.TrackBrowsers = value);
                OnPropertyChanged();
                SettingsChanged?.Invoke();
            }
        }
    }

    public bool StrictMusicShield
    {
        get => _configService.Config.StrictMusicShield;
        set
        {
            if (_configService.Config.StrictMusicShield != value)
            {
                _configService.Update(c => c.StrictMusicShield = value);
                OnPropertyChanged();
            }
        }
    }

    public bool AudioRecognitionEnabled
    {
        get => _configService.Config.AudioRecognitionEnabled;
        set
        {
            if (_configService.Config.AudioRecognitionEnabled != value)
            {
                _configService.Update(c => c.AudioRecognitionEnabled = value);
                OnPropertyChanged();
            }
        }
    }

    public bool DiscordRpcEnabled
    {
        get => _configService.Config.DiscordRpcEnabled;
        set
        {
            if (_configService.Config.DiscordRpcEnabled != value)
            {
                _configService.Update(c => c.DiscordRpcEnabled = value);
                OnPropertyChanged();
            }
        }
    }

    public void ResetHotkeysToDefault()
    {
        PlayPauseHotkey = "Control+Alt+P";
        NextHotkey = "Control+Alt+Right";
        PreviousHotkey = "Control+Alt+Left";
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
