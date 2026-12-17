using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Control;
using Windows.Storage.Streams;
using TempoDesktop.Helpers;
using TempoDesktop.Models;

namespace TempoDesktop.Services;

public class MediaListenerService : IDisposable
{
    private readonly ConfigService _configService;
    private readonly DatabaseService _databaseService;
    private readonly MusicGuardService _musicGuardService;
    private readonly AudioRecognizerService _audioRecognizerService;
    private readonly MediaSessionManager _sessionManagerHelper;

    private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;

    private readonly object _stateLock = new();
    private bool _running;
    private System.Threading.Timer? _progressTimer;

    // Track state
    private string _currentTitle = "";
    private string _currentArtist = "";
    private string _currentAlbum = "";
    private string _currentSource = "Desktop";
    private long _currentDurationMs = 0;
    private string? _currentThumbnail;
    private double _accumulatedPlayTime = 0.0;
    private DateTime _trackStartTime = DateTime.UtcNow;
    private DateTime _lastPollTime = DateTime.UtcNow;
    private bool _isPlaying = false;
    private bool _isLogged = false;

    public event Action<NowPlayingInfo?>? PlaybackChanged;
    public event Action<string, string>? TrackLogged;

    public MediaSessionManager SessionManager => _sessionManagerHelper;

    public MediaListenerService(
        ConfigService configService,
        DatabaseService databaseService,
        MusicGuardService musicGuardService,
        AudioRecognizerService audioRecognizerService,
        MediaSessionManager? sessionManagerHelper = null)
    {
        _configService = configService;
        _databaseService = databaseService;
        _musicGuardService = musicGuardService;
        _audioRecognizerService = audioRecognizerService;
        _sessionManagerHelper = sessionManagerHelper ?? new MediaSessionManager(configService);
    }

    public async Task StartAsync()
    {
        if (_running) return;
        _running = true;

        try
        {
            _sessionManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_sessionManager != null)
            {
                _sessionManagerHelper.Initialize(_sessionManager);
                _sessionManager.CurrentSessionChanged += OnCurrentSessionChanged;
                _sessionManager.SessionsChanged += OnSessionsChanged;
                AttachSession(_sessionManagerHelper.SelectBestSession() ?? _sessionManager.GetCurrentSession());
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[GSMTC] Error requesting session manager: {ex.Message}");
        }

        // Lightweight 1-second progress timer for accumulating listen time and checking qualification
        _progressTimer = new System.Threading.Timer(OnProgressTick, null, 1000, 1000);
        Console.WriteLine("[GSMTC] Native Windows Media Listener started (Smart Multi-Session + Event-driven)");
    }

    public void RefreshActiveSession()
    {
        if (_sessionManager != null)
        {
            try
            {
                var session = _sessionManagerHelper.SelectBestSession() ?? _sessionManager.GetCurrentSession();
                AttachSession(session);
            }
            catch { }
        }
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        try
        {
            var session = _sessionManagerHelper.SelectBestSession() ?? sender.GetCurrentSession();
            AttachSession(session);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[GSMTC] Session changed error: {ex.Message}");
        }
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        try
        {
            var session = _sessionManagerHelper.SelectBestSession() ?? sender.GetCurrentSession();
            AttachSession(session);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[GSMTC] Sessions changed error: {ex.Message}");
        }
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        lock (_stateLock)
        {
            if (_currentSession != null)
            {
                try
                {
                    _currentSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                    _currentSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                }
                catch { }
            }

            _currentSession = session;

            if (_currentSession != null)
            {
                _currentSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
                _currentSession.PlaybackInfoChanged += OnPlaybackInfoChanged;
                _ = UpdateMediaStateAsync(_currentSession);
            }
            else
            {
                HandleMediaStopped();
            }
        }
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        _ = UpdateMediaStateAsync(sender);
    }

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        try
        {
            var playbackInfo = sender.GetPlaybackInfo();
            if (playbackInfo != null)
            {
                bool isPlaying = playbackInfo.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                lock (_stateLock)
                {
                    if (_isPlaying != isPlaying)
                    {
                        _isPlaying = isPlaying;
                        _lastPollTime = DateTime.UtcNow;
                        NotifyPlaybackChanged();
                    }
                }
            }
        }
        catch { }
    }

    private async Task UpdateMediaStateAsync(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            if (props == null || string.IsNullOrWhiteSpace(props.Title))
            {
                HandleMediaStopped();
                return;
            }

            string appId = session.SourceAppUserModelId ?? "Desktop";
            string sourceName = CleanSourceName(appId);

            bool isBrowser = sourceName is "Chrome" or "Edge" or "Firefox" or "Brave" or "Opera";
            if (isBrowser && !_configService.Config.TrackBrowsers)
            {
                HandleMediaStopped();
                return;
            }

            var playbackInfo = session.GetPlaybackInfo();
            bool currentlyPlaying = playbackInfo?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            var timeline = session.GetTimelineProperties();
            long durationMs = timeline?.EndTime.TotalMilliseconds > 0 ? (long)timeline.EndTime.TotalMilliseconds : 0;

            string rawTitle = props.Title.Trim();
            string rawArtist = props.Artist?.Trim() ?? "";
            string rawAlbum = props.AlbumTitle?.Trim() ?? "";

            // Pass through Music Guard & Privacy Shield
            var (finalTitle, finalArtist, finalAlbum, isValidSong) = await ProcessThroughGuardAsync(
                rawTitle, rawArtist, rawAlbum, sourceName, isBrowser, currentlyPlaying);

            if (!isValidSong)
            {
                HandleMediaStopped();
                return;
            }

            // Extract thumbnail
            string? thumbUri = null;
            if (props.Thumbnail != null)
            {
                try
                {
                    using var stream = await props.Thumbnail.OpenReadAsync();
                    if (stream != null && stream.Size > 0)
                    {
                        var bytes = new byte[stream.Size];
                        var buffer = bytes.AsBuffer();
                        await stream.ReadAsync(buffer, (uint)stream.Size, InputStreamOptions.None);
                        thumbUri = $"data:image/jpeg;base64,{Convert.ToBase64String(bytes)}";
                    }
                }
                catch { }
            }

            lock (_stateLock)
            {
                if (finalTitle != _currentTitle || finalArtist != _currentArtist)
                {
                    EvaluateAndLogCurrent();

                    _currentTitle = finalTitle;
                    _currentArtist = finalArtist;
                    _currentAlbum = finalAlbum;
                    _currentSource = sourceName;
                    _currentDurationMs = durationMs;
                    _currentThumbnail = thumbUri;
                    _trackStartTime = DateTime.UtcNow;
                    _accumulatedPlayTime = 0.0;
                    _lastPollTime = DateTime.UtcNow;
                    _isPlaying = currentlyPlaying;
                    _isLogged = false;

                    Console.WriteLine($"[GSMTC Now Playing] {_currentTitle} — {_currentArtist} ({_currentSource})");
                    NotifyPlaybackChanged();
                }
                else
                {
                    if (durationMs > 0 && _currentDurationMs == 0)
                        _currentDurationMs = durationMs;

                    if (string.IsNullOrEmpty(_currentThumbnail) && !string.IsNullOrEmpty(thumbUri))
                        _currentThumbnail = thumbUri;

                    _isPlaying = currentlyPlaying;
                    _lastPollTime = DateTime.UtcNow;
                    NotifyPlaybackChanged();
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[GSMTC] Update media state error: {ex.Message}");
        }
    }

    private async Task<(string Title, string Artist, string Album, bool IsValidSong)> ProcessThroughGuardAsync(
        string rawTitle,
        string rawArtist,
        string rawAlbum,
        string sourceName,
        bool isBrowser,
        bool isPlaying)
    {
        // Dedicated desktop players are trusted
        bool isDedicated = sourceName is "Spotify" or "Tidal" or "Apple Music" or "Foobar2000" or "AIMP" or "MusicBee";
        if (isDedicated)
        {
            var cleaned = TitleCleaner.CleanMediaTitle(rawTitle, rawArtist, rawAlbum);
            return (cleaned.Title, cleaned.Artist, cleaned.Album, true);
        }

        // Clean browser or general app titles
        var c = TitleCleaner.CleanMediaTitle(rawTitle, rawArtist, rawAlbum);

        // 1. Adult Shield
        if (_musicGuardService.IsAdultOrExplicit(rawTitle, sourceName))
        {
            if (_configService.Config.AudioRecognitionEnabled && isPlaying)
            {
                var recognized = await _audioRecognizerService.IdentifyCurrentAudioAsync();
                if (recognized != null)
                {
                    return (recognized.Title, recognized.Artist, recognized.Album, true);
                }
            }
            return ("", "", "", false);
        }

        // 2. Non-music video tag filter
        if (_musicGuardService.IsNonMusicVideo(rawTitle))
        {
            if (_configService.Config.AudioRecognitionEnabled && isPlaying)
            {
                var recognized = await _audioRecognizerService.IdentifyCurrentAudioAsync();
                if (recognized != null)
                {
                    return (recognized.Title, recognized.Artist, recognized.Album, true);
                }
            }
            return ("", "", "", false);
        }

        // 3. Catalog Validation Check (iTunes)
        var cat = await _musicGuardService.CheckItunesCatalogAsync(c.Title, c.Artist);
        if (cat.IsVerified)
        {
            return (cat.VerifiedTitle ?? c.Title, cat.VerifiedArtist ?? c.Artist, cat.VerifiedAlbum ?? c.Album, true);
        }

        // 4. Strict Music Shield
        if (_configService.Config.StrictMusicShield)
        {
            if (_configService.Config.AudioRecognitionEnabled && isPlaying)
            {
                var recognized = await _audioRecognizerService.IdentifyCurrentAudioAsync();
                if (recognized != null)
                {
                    return (recognized.Title, recognized.Artist, recognized.Album, true);
                }
            }
            return ("", "", "", false);
        }

        return (c.Title, c.Artist, c.Album, true);
    }

    private void OnProgressTick(object? state)
    {
        lock (_stateLock)
        {
            if (!_running || string.IsNullOrEmpty(_currentTitle))
                return;

            var now = DateTime.UtcNow;
            if (_isPlaying)
            {
                double delta = (now - _lastPollTime).TotalSeconds;
                if (delta is > 0 and < 3.0)
                {
                    _accumulatedPlayTime += delta;
                }
                _lastPollTime = now;

                CheckQualification();
                NotifyPlaybackChanged();
            }
        }
    }

    private void CheckQualification()
    {
        if (_isLogged || string.IsNullOrEmpty(_currentTitle))
            return;

        int minSec = _configService.Config.MinListenSeconds;
        int minPct = _configService.Config.MinCompletionPercent;

        bool meetsMinTime = _accumulatedPlayTime >= minSec;
        bool meetsPercent = false;

        if (_currentDurationMs > 0)
        {
            double listenPct = (_accumulatedPlayTime * 1000.0 / _currentDurationMs) * 100.0;
            meetsPercent = listenPct >= minPct;
        }

        if (meetsMinTime || meetsPercent)
        {
            LogCurrentTrack();
        }
    }

    private void LogCurrentTrack()
    {
        if (_isLogged || string.IsNullOrEmpty(_currentTitle))
            return;

        long listenedMs = (long)(_accumulatedPlayTime * 1000.0);
        long startUtc = new DateTimeOffset(_trackStartTime).ToUnixTimeMilliseconds();

        long id = _databaseService.Enqueue(
            title: _currentTitle,
            artist: _currentArtist,
            album: _currentAlbum,
            durationMs: _currentDurationMs,
            listenedMs: listenedMs,
            sourceApp: _currentSource,
            timestampUtc: startUtc,
            thumbnail: _currentThumbnail
        );

        if (id > 0)
        {
            _isLogged = true;
            Console.WriteLine($"[Logged Play] Queued: {_currentTitle} by {_currentArtist} ({listenedMs / 1000}s listened)");
            TrackLogged?.Invoke(_currentTitle, _currentArtist);
        }
    }

    private void EvaluateAndLogCurrent()
    {
        if (!_isLogged && !string.IsNullOrEmpty(_currentTitle))
        {
            CheckQualification();
        }
    }

    private void HandleMediaStopped()
    {
        lock (_stateLock)
        {
            if (!string.IsNullOrEmpty(_currentTitle))
            {
                EvaluateAndLogCurrent();
                _currentTitle = "";
                _currentArtist = "";
                _currentAlbum = "";
                _currentThumbnail = null;
                _accumulatedPlayTime = 0;
                _isPlaying = false;
                _isLogged = false;
                NotifyPlaybackChanged();
            }
        }
    }

    public NowPlayingInfo? GetNowPlaying()
    {
        lock (_stateLock)
        {
            if (string.IsNullOrEmpty(_currentTitle))
                return null;

            return new NowPlayingInfo
            {
                Title = _currentTitle,
                Artist = _currentArtist,
                Album = _currentAlbum,
                Source = _currentSource,
                DurationMs = _currentDurationMs,
                ListenedMs = (long)(_accumulatedPlayTime * 1000.0),
                IsPlaying = _isPlaying,
                IsLogged = _isLogged,
                Thumbnail = _currentThumbnail
            };
        }
    }

    private void NotifyPlaybackChanged()
    {
        var info = GetNowPlaying();
        PlaybackChanged?.Invoke(info);
    }

    public async Task TryTogglePlayPauseAsync()
    {
        if (_currentSession != null)
        {
            try { await _currentSession.TryTogglePlayPauseAsync(); } catch { }
        }
    }

    public async Task TrySkipNextAsync()
    {
        if (_currentSession != null)
        {
            try { await _currentSession.TrySkipNextAsync(); } catch { }
        }
    }

    public async Task TrySkipPreviousAsync()
    {
        if (_currentSession != null)
        {
            try { await _currentSession.TrySkipPreviousAsync(); } catch { }
        }
    }

    private static string CleanSourceName(string appId)
    {
        string lower = appId.ToLowerInvariant();
        if (lower.Contains("spotify")) return "Spotify";
        if (lower.Contains("chrome")) return "Chrome";
        if (lower.Contains("firefox")) return "Firefox";
        if (lower.Contains("edge")) return "Edge";
        if (lower.Contains("brave")) return "Brave";
        if (lower.Contains("apple") && lower.Contains("music")) return "Apple Music";
        if (lower.Contains("tidal")) return "Tidal";
        if (lower.Contains("vlc")) return "VLC";
        if (lower.Contains("foobar")) return "Foobar2000";
        if (lower.Contains("aimp")) return "AIMP";
        if (lower.Contains("musicbee")) return "MusicBee";

        string baseName = Path.GetFileNameWithoutExtension(appId);
        return string.IsNullOrEmpty(baseName) ? "Desktop" : char.ToUpper(baseName[0]) + baseName[1..];
    }

    public void Dispose()
    {
        _running = false;
        _progressTimer?.Dispose();
        if (_sessionManager != null)
        {
            try { _sessionManager.CurrentSessionChanged -= OnCurrentSessionChanged; } catch { }
            try { _sessionManager.SessionsChanged -= OnSessionsChanged; } catch { }
        }
        if (_currentSession != null)
        {
            try
            {
                _currentSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _currentSession.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            }
            catch { }
        }
    }
}
