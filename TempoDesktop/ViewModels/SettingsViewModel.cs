using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using TempoDesktop.Helpers;
using TempoDesktop.Models;
using TempoDesktop.Services;

namespace TempoDesktop.ViewModels;

public class SettingsViewModel : INotifyPropertyChanged
{
    private readonly ConfigService _configService;
    private readonly MediaSessionManager? _sessionManager;
    private readonly TelemetryService? _telemetryService;
    private HotkeyRegisterStatus? _playPauseRegStatus;
    private HotkeyRegisterStatus? _nextRegStatus;
    private HotkeyRegisterStatus? _previousRegStatus;
    private string _draftDesktopName;
    private bool _desktopNameSavedFlash;
    private int _saveFlashVersion;
    private string? _recordingHotkeyTarget;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? SettingsChanged;

    public ObservableCollection<string> AvailableSessions { get; } = new() { "Auto", "Spotify", "Mornye", "Media Player", "PotPlayer", "Chrome", "Edge", "Firefox" };
    public ObservableCollection<ThemeChoiceItem> ThemeOptions { get; } = new();
    public ObservableCollection<AccentChoiceItem> AccentOptions { get; } = new();

    public SettingsViewModel(
        ConfigService configService,
        MediaSessionManager? sessionManager = null,
        TelemetryService? telemetryService = null,
        Func<bool>? isAutostartEnabledProvider = null)
    {
        _configService = configService;
        _sessionManager = sessionManager;
        _telemetryService = telemetryService;

        bool actualAutostart = (isAutostartEnabledProvider ?? AutostartService.IsAutostartEnabled)();
        if (_configService.Config.Autostart != actualAutostart)
        {
            _configService.Update(c => c.Autostart = actualAutostart);
        }

        foreach (var t in ThemeService.BaseThemes)
        {
            ThemeOptions.Add(new ThemeChoiceItem(t.Key, t.Label, t.BgHex, t.SurfaceHex));
        }
        foreach (var a in ThemeService.AccentChoices)
        {
            AccentOptions.Add(new AccentChoiceItem(a.Key, a.Label, a.Hex));
        }
        _draftDesktopName = _configService.Config.DesktopName;
        SyncAppearanceSelections();

        RefreshAvailableSessions();
    }

    private void SyncAppearanceSelections()
    {
        string activeTheme = _configService.Config.Theme;
        string activeAccent = _configService.Config.Accent;
        foreach (var t in ThemeOptions)
        {
            t.IsSelected = t.Key.Equals(activeTheme, StringComparison.OrdinalIgnoreCase);
        }
        foreach (var a in AccentOptions)
        {
            a.IsSelected = a.Key.Equals(activeAccent, StringComparison.OrdinalIgnoreCase);
        }
    }

    public string Theme
    {
        get => _configService.Config.Theme;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var resolved = ThemeService.ResolvePalette(value, Accent);
            if (!string.Equals(_configService.Config.Theme, resolved.ThemeKey, StringComparison.Ordinal))
            {
                _configService.Update(c => c.Theme = resolved.ThemeKey);
                SyncAppearanceSelections();
                ThemeService.ApplyTheme(resolved.ThemeKey, resolved.AccentKey);
                OnPropertyChanged();
            }
        }
    }

    public string Accent
    {
        get => _configService.Config.Accent;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var resolved = ThemeService.ResolvePalette(Theme, value);
            if (!string.Equals(_configService.Config.Accent, resolved.AccentKey, StringComparison.Ordinal))
            {
                _configService.Update(c => c.Accent = resolved.AccentKey);
                SyncAppearanceSelections();
                ThemeService.ApplyTheme(resolved.ThemeKey, resolved.AccentKey);
                OnPropertyChanged();
            }
        }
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

    public string DesktopName
    {
        get => _configService.Config.DesktopName;
        set
        {
            string v = string.IsNullOrWhiteSpace(value) ? "Windows PC" : value.Trim();
            if (_configService.Config.DesktopName != v)
            {
                _configService.Update(c => c.DesktopName = v);
                OnPropertyChanged();
            }
            _draftDesktopName = v;
            OnPropertyChanged(nameof(DraftDesktopName));
            OnPropertyChanged(nameof(HasUnsavedDesktopName));
        }
    }

    public string DraftDesktopName
    {
        get => _draftDesktopName;
        set
        {
            if (_draftDesktopName != value)
            {
                _draftDesktopName = value;
                _desktopNameSavedFlash = false;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasUnsavedDesktopName));
                OnPropertyChanged(nameof(DesktopNameSavedFlash));
            }
        }
    }

    public bool HasUnsavedDesktopName =>
        !string.IsNullOrWhiteSpace(_draftDesktopName) &&
        !string.Equals(_draftDesktopName.Trim(), _configService.Config.DesktopName, StringComparison.Ordinal);

    public bool DesktopNameSavedFlash
    {
        get => _desktopNameSavedFlash;
        private set
        {
            if (_desktopNameSavedFlash != value)
            {
                _desktopNameSavedFlash = value;
                OnPropertyChanged();
            }
        }
    }

    public bool SaveDesktopName()
    {
        string trimmed = string.IsNullOrWhiteSpace(_draftDesktopName) ? "Windows PC" : _draftDesktopName.Trim();
        DesktopName = trimmed;

        int version = Interlocked.Increment(ref _saveFlashVersion);
        DesktopNameSavedFlash = true;
        _ = Task.Delay(2000).ContinueWith(_ =>
        {
            if (Volatile.Read(ref _saveFlashVersion) == version)
            {
                var disp = System.Windows.Application.Current?.Dispatcher;
                if (disp != null && !disp.HasShutdownStarted)
                    disp.BeginInvoke(() => DesktopNameSavedFlash = false);
                else
                    DesktopNameSavedFlash = false;
            }
        });
        return true;
    }

    public int MinListenSeconds
    {
        get => _configService.Config.MinListenSeconds;
        set
        {
            int clamped = Math.Clamp(value, 5, 300);
            if (_configService.Config.MinListenSeconds != clamped)
            {
                _configService.Update(c => c.MinListenSeconds = clamped);
                OnPropertyChanged();
            }
        }
    }

    public int MinCompletionPercent
    {
        get => _configService.Config.MinCompletionPercent;
        set
        {
            int clamped = Math.Clamp(value, 10, 100);
            if (_configService.Config.MinCompletionPercent != clamped)
            {
                _configService.Update(c => c.MinCompletionPercent = clamped);
                OnPropertyChanged();
            }
        }
    }

    public int SyncIntervalSeconds
    {
        get => _configService.Config.SyncIntervalSeconds;
        set
        {
            int clamped = Math.Clamp(value, 5, 300);
            if (_configService.Config.SyncIntervalSeconds != clamped)
            {
                _configService.Update(c => c.SyncIntervalSeconds = clamped);
                OnPropertyChanged();
                SettingsChanged?.Invoke();
            }
        }
    }

    public bool AutoDiscover
    {
        get => _configService.Config.AutoDiscover;
        set
        {
            if (_configService.Config.AutoDiscover != value)
            {
                _configService.Update(c => c.AutoDiscover = value);
                OnPropertyChanged();
            }
        }
    }

    public string PlayPauseHotkey
    {
        get => _configService.Config.PlayPauseHotkey;
        set
        {
            if (_configService.Config.PlayPauseHotkey != value)
            {
                _playPauseRegStatus = null;
                _configService.Update(c => c.PlayPauseHotkey = value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(PlayPauseHotkeyStatus));
                OnPropertyChanged(nameof(PlayPauseHotkeyDisplay));
                OnPropertyChanged(nameof(HasPlayPauseHotkey));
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
                _nextRegStatus = null;
                _configService.Update(c => c.NextHotkey = value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(NextHotkeyStatus));
                OnPropertyChanged(nameof(NextHotkeyDisplay));
                OnPropertyChanged(nameof(HasNextHotkey));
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
                _previousRegStatus = null;
                _configService.Update(c => c.PreviousHotkey = value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(PreviousHotkeyStatus));
                OnPropertyChanged(nameof(PreviousHotkeyDisplay));
                OnPropertyChanged(nameof(HasPreviousHotkey));
                SettingsChanged?.Invoke();
            }
        }
    }

    public string? RecordingHotkeyTarget => _recordingHotkeyTarget;
    public bool IsRecordingPlayPause => _recordingHotkeyTarget == "PlayPause";
    public bool IsRecordingNext => _recordingHotkeyTarget == "Next";
    public bool IsRecordingPrevious => _recordingHotkeyTarget == "Previous";

    public string PlayPauseHotkeyDisplay => IsRecordingPlayPause
        ? "Press keys… (Esc to cancel)"
        : HotkeyParser.FormatDisplay(PlayPauseHotkey);

    public string NextHotkeyDisplay => IsRecordingNext
        ? "Press keys… (Esc to cancel)"
        : HotkeyParser.FormatDisplay(NextHotkey);

    public string PreviousHotkeyDisplay => IsRecordingPrevious
        ? "Press keys… (Esc to cancel)"
        : HotkeyParser.FormatDisplay(PreviousHotkey);

    public bool HasPlayPauseHotkey => !string.IsNullOrWhiteSpace(PlayPauseHotkey);
    public bool HasNextHotkey => !string.IsNullOrWhiteSpace(NextHotkey);
    public bool HasPreviousHotkey => !string.IsNullOrWhiteSpace(PreviousHotkey);

    public void BeginRecordingHotkey(string target)
    {
        _recordingHotkeyTarget = target;
        NotifyRecordingChanged();
    }

    public void CancelRecordingHotkey()
    {
        if (_recordingHotkeyTarget == null) return;
        _recordingHotkeyTarget = null;
        NotifyRecordingChanged();
    }

    public void ApplyRecordedHotkey(string target, string hotkeyString)
    {
        _recordingHotkeyTarget = null;
        switch (target)
        {
            case "PlayPause":
                PlayPauseHotkey = hotkeyString;
                break;
            case "Next":
                NextHotkey = hotkeyString;
                break;
            case "Previous":
                PreviousHotkey = hotkeyString;
                break;
        }
        NotifyRecordingChanged();
    }

    private void NotifyRecordingChanged()
    {
        OnPropertyChanged(nameof(IsRecordingPlayPause));
        OnPropertyChanged(nameof(IsRecordingNext));
        OnPropertyChanged(nameof(IsRecordingPrevious));
        OnPropertyChanged(nameof(PlayPauseHotkeyDisplay));
        OnPropertyChanged(nameof(NextHotkeyDisplay));
        OnPropertyChanged(nameof(PreviousHotkeyDisplay));
    }

    public void UpdateHotkeyRegistrationStatuses(
        HotkeyRegisterStatus playPause,
        HotkeyRegisterStatus next,
        HotkeyRegisterStatus previous)
    {
        _playPauseRegStatus = playPause;
        _nextRegStatus = next;
        _previousRegStatus = previous;
        OnPropertyChanged(nameof(PlayPauseHotkeyStatus));
        OnPropertyChanged(nameof(NextHotkeyStatus));
        OnPropertyChanged(nameof(PreviousHotkeyStatus));
    }

    private static string FormatHotkeyStatus(string hotkey, HotkeyRegisterStatus? regStatus)
    {
        if (string.IsNullOrWhiteSpace(hotkey))
            return "Disabled";
        if (!HotkeyParser.TryParse(hotkey, out _, out _))
            return "Invalid format";

        return regStatus switch
        {
            HotkeyRegisterStatus.ConflictInUse => "Conflict (in use)",
            HotkeyRegisterStatus.Failed => "Registration failed",
            HotkeyRegisterStatus.Registered => "Active",
            _ => "Valid"
        };
    }

    public string PlayPauseHotkeyStatus => FormatHotkeyStatus(PlayPauseHotkey, _playPauseRegStatus);

    public string NextHotkeyStatus => FormatHotkeyStatus(NextHotkey, _nextRegStatus);

    public string PreviousHotkeyStatus => FormatHotkeyStatus(PreviousHotkey, _previousRegStatus);

    public bool TelemetryEnabled
    {
        get => _configService.Config.TelemetryEnabled;
        set
        {
            if (_configService.Config.TelemetryEnabled != value)
            {
                _configService.Update(c => c.TelemetryEnabled = value);
                OnPropertyChanged();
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
            if (!string.IsNullOrWhiteSpace(value) && _configService.Config.PreferredSession != value)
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
                if (AutostartService.SetAutostart(value))
                {
                    _configService.Update(c => c.Autostart = value);
                    OnPropertyChanged();
                }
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

    public bool DiscordRpcEnabled
    {
        get => _configService.Config.DiscordRpcEnabled;
        set
        {
            if (_configService.Config.DiscordRpcEnabled != value)
            {
                _configService.Update(c => c.DiscordRpcEnabled = value);
                OnPropertyChanged();
                SettingsChanged?.Invoke();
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

public sealed class ThemeChoiceItem : INotifyPropertyChanged
{
    private bool _isSelected;
    public string Key { get; }
    public string Label { get; }
    public string BgHex { get; }
    public string SurfaceHex { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ThemeChoiceItem(string key, string label, string bgHex, string surfaceHex)
    {
        Key = key;
        Label = label;
        BgHex = bgHex;
        SurfaceHex = surfaceHex;
    }
}

public sealed class AccentChoiceItem : INotifyPropertyChanged
{
    private bool _isSelected;
    public string Key { get; }
    public string Label { get; }
    public string Hex { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public AccentChoiceItem(string key, string label, string hex)
    {
        Key = key;
        Label = label;
        Hex = hex;
    }
}
