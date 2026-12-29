using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Application = System.Windows.Application;
using TempoDesktop.Models;
using TempoDesktop.Services;

namespace TempoDesktop.ViewModels;

public class MainViewModel : INotifyPropertyChanged
{
    private readonly ConfigService _configService;
    private readonly DatabaseService _databaseService;
    private readonly MediaListenerService _mediaListener;
    private readonly SyncClientService _syncClient;
    private readonly PairingService _pairingService;
    private readonly DiscordRpcService _discordRpc;
    private readonly LyricsService _lyricsService;

    private NowPlayingInfo? _nowPlaying;
    private DetailedStats _detailedStats = new();
    private LyricsResult? _lyrics;
    private string _currentLyricLine = "";
    private string _nextLyricLine = "";
    private bool _isLoadingLyrics;
    private bool _isUserSeeking;
    private double _scrubProgressPercent;
    private long _scrubPositionMs;
    private string _syncStatus = "Ready";
    private string? _lastLyricsTrackKey;
    private bool _lyricsDemandActive;
    private bool _isSyncing;
    private int _pendingCount;
    private int _syncedCount;
    private int _failedCount;
    private int _phoneBattery = -1;
    private bool _phoneBatteryCritical;
    private bool _phoneBatteryLow;

    public event PropertyChangedEventHandler? PropertyChanged;

    public SettingsViewModel Settings { get; }
    public ObservableCollection<PlayEntry> RecentPlays { get; } = new();
    public ObservableCollection<DailyScrobbleStat> DailyHistory { get; } = new();

    public AppConfig Config => _configService.Config;

    public NowPlayingInfo? NowPlaying
    {
        get => _nowPlaying;
        set
        {
            if (_nowPlaying != value)
            {
                _nowPlaying = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasNowPlaying));
                OnPropertyChanged(nameof(NowPlayingTitle));
                OnPropertyChanged(nameof(NowPlayingArtist));
                if (!_isUserSeeking)
                {
                    OnPropertyChanged(nameof(NowPlayingProgress));
                    OnPropertyChanged(nameof(DisplayElapsedText));
                }
                OnPropertyChanged(nameof(DisplayDurationText));
                OnPropertyChanged(nameof(IsPlaying));
                OnPropertyChanged(nameof(CanSeek));
                OnPropertyChanged(nameof(SeekTooltipText));
                OnPropertyChanged(nameof(PlayPauseGlyph));
                OnPropertyChanged(nameof(TrackingBadgeText));
                OnPropertyChanged(nameof(IsCurrentQualified));
                OnPropertyChanged(nameof(LyricsPlaceholderText));
            }
        }
    }

    public bool HasNowPlaying => _nowPlaying != null && !string.IsNullOrEmpty(_nowPlaying.Title);
    public string NowPlayingTitle => _nowPlaying?.Title ?? "Nothing Playing";
    public string NowPlayingArtist => _nowPlaying?.Artist ?? "Play music in Spotify, Mornye, Media Player, or a browser";
    public double NowPlayingProgress => _isUserSeeking
        ? _scrubProgressPercent
        : (_nowPlaying?.ProgressPercent ?? 0.0);

    public string DisplayElapsedText => _isUserSeeking
        ? TimeSpan.FromMilliseconds(_scrubPositionMs).ToString(@"m\:ss")
        : (_nowPlaying?.FormattedElapsed ?? "0:00");

    public string DisplayDurationText => _nowPlaying?.FormattedDuration ?? "--:--";

    public bool IsUserSeeking
    {
        get => _isUserSeeking;
        private set
        {
            if (_isUserSeeking != value)
            {
                _isUserSeeking = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsPlaying => _nowPlaying?.IsPlaying == true;
    public bool CanSeek => _nowPlaying?.CanSeek == true && _nowPlaying.DurationMs > 0;
    public string SeekTooltipText => _nowPlaying == null
        ? ""
        : CanSeek
            ? $"{DisplayElapsedText} / {DisplayDurationText} • Click or drag to seek"
            : $"{DisplayElapsedText} / {DisplayDurationText} • {_nowPlaying.Source} doesn't allow external seeking";
    public string PlayPauseGlyph => IsPlaying ? "⏸" : "▶";
    public bool IsCurrentQualified => _nowPlaying?.IsLogged == true;
    public string TrackingBadgeText => !HasNowPlaying
        ? "Idle"
        : _nowPlaying!.IsLogged ? "Qualified ✓" : (_nowPlaying.IsPlaying ? "Tracking..." : "Paused");

    public DetailedStats Stats
    {
        get => _detailedStats;
        set { _detailedStats = value; OnPropertyChanged(); }
    }

    public LyricsResult? Lyrics
    {
        get => _lyrics;
        set
        {
            _lyrics = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasLyrics));
            OnPropertyChanged(nameof(HasSyncedLyrics));
            OnPropertyChanged(nameof(HasPlainOnlyLyrics));
            OnPropertyChanged(nameof(ShowLyricsPlaceholder));
            OnPropertyChanged(nameof(LyricsPlaceholderText));
        }
    }

    public bool HasLyrics => _lyrics != null && _lyrics.Found;
    public bool HasSyncedLyrics => _lyrics != null && _lyrics.Synced.Count > 0;
    public bool HasPlainOnlyLyrics => _lyrics != null && _lyrics.Found && _lyrics.Synced.Count == 0 && !string.IsNullOrWhiteSpace(_lyrics.Plain);
    public bool ShowLyricsPlaceholder => !HasSyncedLyrics && !HasPlainOnlyLyrics;

    public bool IsLoadingLyrics
    {
        get => _isLoadingLyrics;
        private set
        {
            if (_isLoadingLyrics != value)
            {
                _isLoadingLyrics = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(LyricsPlaceholderText));
                OnPropertyChanged(nameof(ShowLyricsPlaceholder));
            }
        }
    }

    public string LyricsPlaceholderText =>
        !HasNowPlaying ? "Nothing playing" :
        _isLoadingLyrics ? "Loading lyrics…" :
        _lyrics?.Instrumental == true ? "Instrumental" :
        "No lyrics available";

    public string CurrentLyricLine
    {
        get => _currentLyricLine;
        set { _currentLyricLine = value; OnPropertyChanged(); }
    }

    public string NextLyricLine
    {
        get => _nextLyricLine;
        set { _nextLyricLine = value; OnPropertyChanged(); }
    }

    public string SyncStatus
    {
        get => _syncStatus;
        set { _syncStatus = value; OnPropertyChanged(); }
    }

    public bool IsSyncing
    {
        get => _isSyncing;
        set
        {
            if (_isSyncing != value)
            {
                _isSyncing = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SyncButtonText));
                OnPropertyChanged(nameof(CanSyncNow));
            }
        }
    }

    public string SyncButtonText => _isSyncing ? "Syncing..." : "Sync Now";
    public bool CanSyncNow => !_isSyncing && IsPaired;

    public int PendingCount
    {
        get => _pendingCount;
        set
        {
            if (_pendingCount != value)
            {
                _pendingCount = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasPendingPlays));
            }
        }
    }

    public bool HasPendingPlays => _pendingCount > 0;

    public int SyncedCount
    {
        get => _syncedCount;
        set { _syncedCount = value; OnPropertyChanged(); }
    }

    public int FailedCount
    {
        get => _failedCount;
        set
        {
            if (_failedCount != value)
            {
                _failedCount = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasFailedPlays));
            }
        }
    }

    public bool HasFailedPlays => _failedCount > 0;
    public bool HasRecentPlays => RecentPlays.Count > 0;

    public int PhoneBattery
    {
        get => _phoneBattery;
        set
        {
            _phoneBattery = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BatteryText));
            OnPropertyChanged(nameof(BatteryColorHex));
        }
    }

    public bool PhoneBatteryCritical
    {
        get => _phoneBatteryCritical;
        set { _phoneBatteryCritical = value; OnPropertyChanged(); OnPropertyChanged(nameof(BatteryColorHex)); }
    }

    public bool PhoneBatteryLow
    {
        get => _phoneBatteryLow;
        set { _phoneBatteryLow = value; OnPropertyChanged(); OnPropertyChanged(nameof(BatteryColorHex)); }
    }

    public string BatteryText => _phoneBattery >= 0 ? $"{_phoneBattery}%" : "--";

    public string BatteryColorHex =>
        _phoneBattery < 0 ? "#868A95" :
        (_phoneBatteryCritical || _phoneBattery <= 20) ? "#FF7A6B" :
        (_phoneBatteryLow || _phoneBattery <= 30) ? "#FFB37A" :
        "#8FCB9B";

    public bool IsPaired => _configService.Config.IsPaired;
    public bool IsUnpaired => !IsPaired;

    public string PhoneName => IsPaired
        ? (!string.IsNullOrEmpty(_configService.Config.PhoneDeviceName) ? _configService.Config.PhoneDeviceName : "Android Phone")
        : "Not Paired";

    public string PhoneAddressText => IsPaired
        ? $"{_configService.Config.PhoneIp}:{_configService.Config.PhonePort}"
        : "";

    public string PairingSubtitle => IsPaired
        ? $"Paired with {PhoneName} ({PhoneAddressText})"
        : "No phone connected yet — scan a QR code to start syncing.";

    public MainViewModel(
        ConfigService configService,
        DatabaseService databaseService,
        MediaListenerService mediaListener,
        SyncClientService syncClient,
        PairingService pairingService,
        DiscordRpcService discordRpc,
        LyricsService lyricsService,
        SettingsViewModel settingsViewModel)
    {
        _configService = configService;
        _databaseService = databaseService;
        _mediaListener = mediaListener;
        _syncClient = syncClient;
        _pairingService = pairingService;
        _discordRpc = discordRpc;
        _lyricsService = lyricsService;
        Settings = settingsViewModel;

        _mediaListener.PlaybackChanged += OnPlaybackChanged;
        _mediaListener.TrackLogged += OnTrackLogged;
        _syncClient.StatusChanged += status => RunOnUI(() => SyncStatus = status);
        _pairingService.PairingSucceeded += OnPairingSucceeded;

        RefreshData();
    }

    /// <summary>
    /// Enable/disable lazy lyrics fetching (only active when Lyrics tab or MiniPlayer is open).
    /// Prevents leaking every played track to lrclib.net in the background.
    /// </summary>
    public void SetLyricsDemand(bool active)
    {
        _lyricsDemandActive = active;
        if (active && _nowPlaying != null)
        {
            string key = $"{_nowPlaying.Title}|{_nowPlaying.Artist}";
            if (!string.Equals(key, _lastLyricsTrackKey, StringComparison.Ordinal))
            {
                _ = LoadLyricsAsync(_nowPlaying.Title, _nowPlaying.Artist, _nowPlaying.Album, _nowPlaying.DurationMs);
            }
        }
    }

    private static void RunOnUI(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    public void RefreshData()
    {
        RunOnUI(() =>
        {
            Stats = _databaseService.GetDetailedStats();

            var (p, s, f) = _databaseService.GetQueueCounts();
            PendingCount = p;
            SyncedCount = s;
            FailedCount = f;

            RecentPlays.Clear();
            foreach (var item in _databaseService.GetRecentPlays(60))
            {
                RecentPlays.Add(item);
            }
            OnPropertyChanged(nameof(HasRecentPlays));

            DailyHistory.Clear();
            foreach (var d in _databaseService.Get7DayHistoryStats())
            {
                DailyHistory.Add(d);
            }

            OnPropertyChanged(nameof(IsPaired));
            OnPropertyChanged(nameof(IsUnpaired));
            OnPropertyChanged(nameof(CanSyncNow));
            OnPropertyChanged(nameof(PhoneName));
            OnPropertyChanged(nameof(PhoneAddressText));
            OnPropertyChanged(nameof(PairingSubtitle));

            Settings.RefreshAvailableSessions();
        });
    }

    private void OnPlaybackChanged(NowPlayingInfo? info)
    {
        RunOnUI(() =>
        {
            NowPlaying = info;
            _discordRpc.UpdatePresence(info);

            if (info == null)
            {
                _lastLyricsTrackKey = null;
                Lyrics = null;
                CurrentLyricLine = "";
                NextLyricLine = "";
                IsLoadingLyrics = false;
                return;
            }

            string trackKey = $"{info.Title}|{info.Artist}";
            if (!string.Equals(trackKey, _lastLyricsTrackKey, StringComparison.Ordinal))
            {
                Lyrics = null;
                CurrentLyricLine = "";
                NextLyricLine = "";
                IsLoadingLyrics = false;
                if (_lyricsDemandActive)
                {
                    _ = LoadLyricsAsync(info.Title, info.Artist, info.Album, info.DurationMs);
                }
            }
            else if (_lyrics != null && _lyrics.Synced.Count > 0 && !_isUserSeeking)
            {
                UpdateActiveLyricLines(info.DisplayPositionMs);
            }
        });
    }

    private void UpdateActiveLyricLines(long positionMs)
    {
        if (_lyrics == null || _lyrics.Synced.Count == 0)
        {
            CurrentLyricLine = _lyrics?.Instrumental == true ? "[Instrumental]" : "";
            NextLyricLine = "";
            return;
        }

        double posSec = positionMs / 1000.0;
        int idx = -1;
        for (int i = 0; i < _lyrics.Synced.Count; i++)
        {
            if (_lyrics.Synced[i].Time <= posSec)
                idx = i;
            else
                break;
        }

        if (idx >= 0)
        {
            CurrentLyricLine = _lyrics.Synced[idx].Text;
            NextLyricLine = idx + 1 < _lyrics.Synced.Count ? _lyrics.Synced[idx + 1].Text : "";
        }
        else
        {
            CurrentLyricLine = "";
            NextLyricLine = _lyrics.Synced[0].Text;
        }
    }

    private async Task LoadLyricsAsync(string title, string artist, string album, long durationMs)
    {
        string key = $"{title}|{artist}";
        _lastLyricsTrackKey = key;
        RunOnUI(() => IsLoadingLyrics = true);

        try
        {
            var result = await _lyricsService.GetLyricsAsync(title, artist, album, durationMs);
            RunOnUI(() =>
            {
                if (!string.Equals(_lastLyricsTrackKey, key, StringComparison.Ordinal))
                    return;

                Lyrics = result;
                UpdateActiveLyricLines(_nowPlaying?.DisplayPositionMs ?? 0);
            });
        }
        finally
        {
            RunOnUI(() =>
            {
                if (string.Equals(_lastLyricsTrackKey, key, StringComparison.Ordinal))
                    IsLoadingLyrics = false;
            });
        }
    }

    private void OnTrackLogged(string title, string artist)
    {
        RefreshData();
        // Wait for the 40s settle window before auto-syncing so Android's 30s batch flush
        // writes phone-side Spotify Connect / Mornye plays first and deduplicates cleanly.
        if (IsPaired)
        {
            RunOnUI(() => SyncStatus = "Queued (syncing in ~40s)");
        }
    }

    private void OnPairingSucceeded(string deviceName)
    {
        RunOnUI(() =>
        {
            OnPropertyChanged(nameof(IsPaired));
            OnPropertyChanged(nameof(IsUnpaired));
            OnPropertyChanged(nameof(CanSyncNow));
            OnPropertyChanged(nameof(PhoneName));
            OnPropertyChanged(nameof(PhoneAddressText));
            OnPropertyChanged(nameof(PairingSubtitle));
            SyncStatus = $"Paired with {deviceName}";
        });
        RefreshData();
        _ = TriggerSyncAsync(ignoreBackoff: true);
        _ = RefreshBatteryAsync();
    }

    public async Task RefreshBatteryAsync()
    {
        if (!IsPaired)
        {
            RunOnUI(() =>
            {
                PhoneBattery = -1;
                PhoneBatteryCritical = false;
                PhoneBatteryLow = false;
            });
            return;
        }

        var (level, isCrit, isLow) = await _syncClient.GetBatteryInfoAsync();
        RunOnUI(() =>
        {
            PhoneBattery = level;
            PhoneBatteryCritical = isCrit;
            PhoneBatteryLow = isLow;
        });
    }

    public async Task TriggerSyncAsync(bool ignoreBackoff = false, bool bypassSettleWindow = false)
    {
        if (IsSyncing) return;

        RunOnUI(() => IsSyncing = true);
        try
        {
            var (_, msg) = await _syncClient.SyncBatchAsync(ignoreBackoff: ignoreBackoff, bypassSettleWindow: bypassSettleWindow);
            RunOnUI(() => SyncStatus = msg);
        }
        finally
        {
            RunOnUI(() =>
            {
                IsSyncing = false;
                RefreshData();
            });
        }
    }

    public async Task RetryFailedPlaysAsync()
    {
        int count = _databaseService.RetryFailedPlays();
        if (count > 0)
        {
            SyncStatus = $"Retrying {count} failed plays...";
            RefreshData();
            await TriggerSyncAsync(ignoreBackoff: true, bypassSettleWindow: true);
        }
    }

    public async Task PlayPauseAsync() => await _mediaListener.TryTogglePlayPauseAsync();
    public async Task NextTrackAsync() => await _mediaListener.TrySkipNextAsync();
    public async Task PreviousTrackAsync() => await _mediaListener.TrySkipPreviousAsync();

    public void BeginScrub(double percent)
    {
        IsUserSeeking = true;
        UpdateScrub(percent);
    }

    public void UpdateScrub(double percent)
    {
        double clamped = Math.Clamp(percent, 0.0, 100.0);
        _scrubProgressPercent = clamped;

        long durationMs = _nowPlaying?.DurationMs ?? 0;
        _scrubPositionMs = durationMs > 0
            ? (long)Math.Round(durationMs * (clamped / 100.0))
            : 0;

        OnPropertyChanged(nameof(NowPlayingProgress));
        OnPropertyChanged(nameof(DisplayElapsedText));
        OnPropertyChanged(nameof(SeekTooltipText));

        if (_lyrics != null && _lyrics.Synced.Count > 0)
        {
            UpdateActiveLyricLines(_scrubPositionMs);
        }
    }

    public async Task CommitScrubAsync(double percent)
    {
        UpdateScrub(percent);
        await SeekToPercentAsync(percent);
        IsUserSeeking = false;
        OnPropertyChanged(nameof(NowPlayingProgress));
        OnPropertyChanged(nameof(DisplayElapsedText));
        OnPropertyChanged(nameof(SeekTooltipText));
    }

    public void CancelScrub()
    {
        if (!_isUserSeeking) return;
        IsUserSeeking = false;
        if (_lyrics != null && _lyrics.Synced.Count > 0)
        {
            UpdateActiveLyricLines(_nowPlaying?.DisplayPositionMs ?? 0);
        }
        OnPropertyChanged(nameof(NowPlayingProgress));
        OnPropertyChanged(nameof(DisplayElapsedText));
        OnPropertyChanged(nameof(SeekTooltipText));
    }

    public async Task SeekToPercentAsync(double percent)
    {
        var np = _nowPlaying;
        if (np == null || np.DurationMs <= 0)
            return;

        double clamped = Math.Clamp(percent, 0.0, 100.0);
        long targetMs = (long)Math.Round(np.DurationMs * (clamped / 100.0));
        await _mediaListener.TrySeekAsync(targetMs);
    }

    public void DeletePlay(long id)
    {
        _databaseService.DeletePlay(id);
        RefreshData();
    }

    public void ClearHistory()
    {
        _databaseService.ClearAllHistory();
        RefreshData();
    }

    public int ExportCsv(string path) => _databaseService.ExportToCsv(path);
    public int ExportJson(string path) => _databaseService.ExportToJson(path);

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
