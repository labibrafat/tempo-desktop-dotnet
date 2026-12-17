using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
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
    private readonly PhoneWebSocketService _webSocketService;
    private readonly DiscordRpcService _discordRpc;
    private readonly LyricsService _lyricsService;

    private NowPlayingInfo? _nowPlaying;
    private DetailedStats _detailedStats = new();
    private LyricsResult? _lyrics;
    private string _currentLyricLine = "";
    private string _syncStatus = "Ready";
    private int _pendingCount;
    private int _syncedCount;
    private int _failedCount;
    private int _phoneBattery = -1;
    private bool _isMiniPlayerMode;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<PlayEntry> RecentPlays { get; } = new();
    public ObservableCollection<DailyScrobbleStat> DailyHistory { get; } = new();
    public ObservableCollection<string> AvailableSessions { get; } = new() { "Auto", "Spotify", "Chrome", "Edge", "Firefox" };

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
                OnPropertyChanged(nameof(NowPlayingProgress));
            }
        }
    }

    public bool HasNowPlaying => _nowPlaying != null && !string.IsNullOrEmpty(_nowPlaying.Title);
    public string NowPlayingTitle => _nowPlaying?.Title ?? "Nothing Playing";
    public string NowPlayingArtist => _nowPlaying?.Artist ?? "No active media detected";
    public double NowPlayingProgress => _nowPlaying?.ProgressPercent ?? 0.0;

    public DetailedStats Stats
    {
        get => _detailedStats;
        set { _detailedStats = value; OnPropertyChanged(); }
    }

    public LyricsResult? Lyrics
    {
        get => _lyrics;
        set { _lyrics = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasLyrics)); }
    }

    public bool HasLyrics => _lyrics != null && _lyrics.Found;

    public string CurrentLyricLine
    {
        get => _currentLyricLine;
        set { _currentLyricLine = value; OnPropertyChanged(); }
    }

    public string SyncStatus
    {
        get => _syncStatus;
        set { _syncStatus = value; OnPropertyChanged(); }
    }

    public int PendingCount
    {
        get => _pendingCount;
        set { _pendingCount = value; OnPropertyChanged(); }
    }

    public int SyncedCount
    {
        get => _syncedCount;
        set { _syncedCount = value; OnPropertyChanged(); }
    }

    public int FailedCount
    {
        get => _failedCount;
        set { _failedCount = value; OnPropertyChanged(); }
    }

    public int PhoneBattery
    {
        get => _phoneBattery;
        set { _phoneBattery = value; OnPropertyChanged(); OnPropertyChanged(nameof(BatteryText)); }
    }

    public string BatteryText => _phoneBattery >= 0 ? $"{_phoneBattery}%" : "--";

    public bool IsPaired => _configService.Config.IsPaired;
    public string PhoneName => !string.IsNullOrEmpty(_configService.Config.PhoneDeviceName) ? _configService.Config.PhoneDeviceName : "Android Phone";

    public bool IsMiniPlayerMode
    {
        get => _isMiniPlayerMode;
        set { _isMiniPlayerMode = value; OnPropertyChanged(); }
    }

    public MainViewModel(
        ConfigService configService,
        DatabaseService databaseService,
        MediaListenerService mediaListener,
        SyncClientService syncClient,
        PairingService pairingService,
        PhoneWebSocketService webSocketService,
        DiscordRpcService discordRpc,
        LyricsService lyricsService)
    {
        _configService = configService;
        _databaseService = databaseService;
        _mediaListener = mediaListener;
        _syncClient = syncClient;
        _pairingService = pairingService;
        _webSocketService = webSocketService;
        _discordRpc = discordRpc;
        _lyricsService = lyricsService;

        _mediaListener.PlaybackChanged += OnPlaybackChanged;
        _mediaListener.TrackLogged += OnTrackLogged;
        _syncClient.StatusChanged += status => RunOnUI(() => SyncStatus = status);
        _pairingService.PairingSucceeded += OnPairingSucceeded;

        RefreshData();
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
            // Stats
            Stats = _databaseService.GetDetailedStats();

            // Counts
            var (p, s, f) = _databaseService.GetQueueCounts();
            PendingCount = p;
            SyncedCount = s;
            FailedCount = f;

            // Recent plays
            RecentPlays.Clear();
            foreach (var item in _databaseService.GetRecentPlays(40))
            {
                RecentPlays.Add(item);
            }

            // 7-day history
            DailyHistory.Clear();
            foreach (var d in _databaseService.Get7DayHistoryStats())
            {
                DailyHistory.Add(d);
            }

            OnPropertyChanged(nameof(IsPaired));
            OnPropertyChanged(nameof(PhoneName));

            RefreshAvailableSessions();
        });
    }

    public void RefreshAvailableSessions()
    {
        var detected = _mediaListener.SessionManager.GetAvailableSessionNames();
        RunOnUI(() =>
        {
            foreach (var name in detected)
            {
                if (!AvailableSessions.Contains(name))
                {
                    AvailableSessions.Add(name);
                }
            }
        });
    }

    private void OnPlaybackChanged(NowPlayingInfo? info)
    {
        RunOnUI(() =>
        {
            string? prevTrack = _nowPlaying != null ? $"{_nowPlaying.Title}|{_nowPlaying.Artist}" : null;
            NowPlaying = info;

            // Discord RPC
            _discordRpc.UpdatePresence(info);

            // WebSocket to phone
            _ = _webSocketService.SendNowPlayingAsync(info);

            // Check if track changed to load lyrics
            string? newTrack = info != null ? $"{info.Title}|{info.Artist}" : null;
            if (newTrack != prevTrack && info != null)
            {
                _ = LoadLyricsAsync(info.Title, info.Artist, info.Album, info.DurationMs);
            }
            else if (info != null && _lyrics != null && _lyrics.Synced.Count > 0)
            {
                // Update current synchronized lyric line
                double elapsedSec = info.ListenedMs / 1000.0;
                var currentLine = _lyrics.Synced.LastOrDefault(l => l.Time <= elapsedSec);
                if (currentLine != null)
                {
                    CurrentLyricLine = currentLine.Text;
                }
            }
        });
    }

    private async Task LoadLyricsAsync(string title, string artist, string album, long durationMs)
    {
        var result = await _lyricsService.GetLyricsAsync(title, artist, album, durationMs);
        RunOnUI(() =>
        {
            Lyrics = result;
            CurrentLyricLine = result.Synced.FirstOrDefault()?.Text ?? result.Plain;
        });
    }

    private void OnTrackLogged(string title, string artist)
    {
        RefreshData();
        _ = TriggerSyncAsync();
    }

    private void OnPairingSucceeded(string deviceName)
    {
        RunOnUI(() =>
        {
            OnPropertyChanged(nameof(IsPaired));
            OnPropertyChanged(nameof(PhoneName));
            SyncStatus = $"Paired with {deviceName}";
        });
        RefreshData();
        _ = TriggerSyncAsync();
    }

    public async Task TriggerSyncAsync()
    {
        var (count, msg) = await _syncClient.SyncBatchAsync();
        RunOnUI(() =>
        {
            SyncStatus = msg;
            RefreshData();
        });
    }

    public async Task PlayPauseAsync() => await _mediaListener.TryTogglePlayPauseAsync();
    public async Task NextTrackAsync() => await _mediaListener.TrySkipNextAsync();
    public async Task PreviousTrackAsync() => await _mediaListener.TrySkipPreviousAsync();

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

    public void SaveConfig()
    {
        _configService.SaveConfig();
        AutostartService.SetAutostart(_configService.Config.Autostart);
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
