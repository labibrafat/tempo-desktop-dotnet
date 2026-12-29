using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Control;
using Windows.Storage.Streams;
using TempoDesktop.Helpers;
using TempoDesktop.Models;

namespace TempoDesktop.Services;

public class MediaListenerService : IDisposable
{
    internal const double PausedFlushThresholdSeconds = 300.0;

    private readonly ConfigService _configService;
    private readonly DatabaseService _databaseService;
    private readonly MusicGuardService _musicGuardService;
    private readonly MediaSessionManager _sessionManagerHelper;

    private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;

    private readonly object _stateLock = new();
    private bool _running;
    private System.Threading.Timer? _progressTimer;
    private long _updateGeneration;
    private int _tickCount;

    // Track state
    private string _currentTitle = "";
    private string _currentArtist = "";
    private string _currentAlbum = "";
    private string _currentSource = "Desktop";
    private long _currentDurationMs;
    private string? _currentThumbnail;
    private double _accumulatedPlayTime;
    private double _lastTimelinePositionSec;
    private DateTime _trackStartTime = DateTime.UtcNow;
    private DateTime _lastPollTime = DateTime.UtcNow;
    private DateTime _suppressTimelineReadUntilUtc = DateTime.MinValue;
    private DateTime? _pausedSinceUtc;
    private bool _isPlaying;
    private bool _canSeek;
    private bool _isQualified;
    private bool _hasEnqueuedCurrent;

    public event Action<NowPlayingInfo?>? PlaybackChanged;
    public event Action<string, string>? TrackLogged;

    public MediaSessionManager SessionManager => _sessionManagerHelper;

    public MediaListenerService(
        ConfigService configService,
        DatabaseService databaseService,
        MusicGuardService musicGuardService,
        MediaSessionManager? sessionManagerHelper = null)
    {
        _configService = configService;
        _databaseService = databaseService;
        _musicGuardService = musicGuardService;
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
                AttachSession(_sessionManagerHelper.SelectBestSession());
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[GSMTC] Error requesting session manager: {ex.Message}");
        }

        // Lightweight 500ms timer for smooth timeline/lyric sync, repeat-one detection, and session re-check
        _progressTimer = new System.Threading.Timer(OnProgressTick, null, 500, 500);
        Console.WriteLine("[GSMTC] Native Windows Media Listener started");
    }

    public void RefreshActiveSession()
    {
        if (_sessionManager == null) return;
        try
        {
            var session = _sessionManagerHelper.SelectBestSession();
            AttachSession(session);
        }
        catch { }
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        try
        {
            var session = _sessionManagerHelper.SelectBestSession();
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
            var session = _sessionManagerHelper.SelectBestSession();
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
            string? oldId = _currentSession?.SourceAppUserModelId;
            string? newId = session?.SourceAppUserModelId;

            // Avoid detaching/re-attaching the exact same session unnecessarily
            if (_currentSession != null && session != null &&
                string.Equals(oldId, newId, StringComparison.OrdinalIgnoreCase))
            {
                return;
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

            _currentSession = session;

            if (_currentSession != null)
            {
                _currentSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
                _currentSession.PlaybackInfoChanged += OnPlaybackInfoChanged;
                long gen = Interlocked.Increment(ref _updateGeneration);
                _ = UpdateMediaStateAsync(_currentSession, gen);
            }
            else
            {
                Interlocked.Increment(ref _updateGeneration);
                HandleMediaStopped();
            }
        }
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        long gen = Interlocked.Increment(ref _updateGeneration);
        _ = UpdateMediaStateAsync(sender, gen);
    }

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        try
        {
            var playbackInfo = sender.GetPlaybackInfo();
            bool isPlaying = playbackInfo?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            bool canSeek = playbackInfo?.Controls?.IsPlaybackPositionEnabled == true;
            bool stateChanged = false;

            lock (_stateLock)
            {
                if (_isPlaying != isPlaying || _canSeek != canSeek)
                {
                    if (_isPlaying != isPlaying)
                    {
                        _isPlaying = isPlaying;
                        _pausedSinceUtc = isPlaying ? null : DateTime.UtcNow;
                        _lastPollTime = DateTime.UtcNow;
                    }
                    _canSeek = canSeek;
                    stateChanged = true;
                }
            }

            if (stateChanged)
            {
                NotifyPlaybackChanged();
            }

            // If playback changed in a different session, let SelectBestSession re-evaluate immediately
            RefreshActiveSession();
        }
        catch { }
    }

    private async Task UpdateMediaStateAsync(GlobalSystemMediaTransportControlsSession session, long generation)
    {
        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            if (generation != Interlocked.Read(ref _updateGeneration))
                return;

            string appId = session.SourceAppUserModelId ?? "Desktop";
            if (MediaSessionManager.IsPrivateBrowsingSession(appId))
            {
                HandleMediaStopped();
                return;
            }

            if (props == null || string.IsNullOrWhiteSpace(props.Title))
            {
                HandleMediaStopped();
                return;
            }

            string sourceName = MediaSessionManager.CleanSourceName(appId);
            int tier = MediaSessionManager.DeterminePriorityTier(sourceName, appId);
            bool isBrowser = tier == 3;

            if (isBrowser && !_configService.Config.TrackBrowsers)
            {
                HandleMediaStopped();
                return;
            }

            var playbackInfo = session.GetPlaybackInfo();
            bool currentlyPlaying = playbackInfo?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            bool canSeek = playbackInfo?.Controls?.IsPlaybackPositionEnabled == true;

            Windows.Media.MediaPlaybackType? playbackType = playbackInfo?.PlaybackType;
            if (!playbackType.HasValue || playbackType == Windows.Media.MediaPlaybackType.Unknown)
            {
                try { playbackType = props.PlaybackType; } catch { }
            }

            var timeline = session.GetTimelineProperties();
            long durationMs = timeline?.EndTime.TotalMilliseconds > 0 ? (long)timeline.EndTime.TotalMilliseconds : 0;
            double posSec = ComputeEffectiveTimelineSeconds(timeline, currentlyPlaying, durationMs);

            string rawTitle = props.Title.Trim();
            string rawArtist = props.Artist?.Trim() ?? "";
            string rawAlbum = props.AlbumTitle?.Trim() ?? "";

            // Pass through Music Guard & Privacy Shield
            var (finalTitle, finalArtist, finalAlbum, isValidSong) = await ProcessThroughGuardAsync(
                rawTitle, rawArtist, rawAlbum, sourceName, tier, playbackType);

            if (generation != Interlocked.Read(ref _updateGeneration))
                return;

            if (!isValidSong)
            {
                HandleMediaStopped();
                return;
            }

            bool needThumbnail;
            lock (_stateLock)
            {
                bool trackChanged = !string.Equals(finalTitle, _currentTitle, StringComparison.Ordinal) ||
                                    !string.Equals(finalArtist, _currentArtist, StringComparison.Ordinal);
                needThumbnail = trackChanged || string.IsNullOrEmpty(_currentThumbnail);
            }

            string? thumbUri = null;
            if (needThumbnail && props.Thumbnail != null)
            {
                try
                {
                    using var stream = await props.Thumbnail.OpenReadAsync();
                    if (stream != null && stream.Size > 0 && stream.Size < 2 * 1024 * 1024)
                    {
                        var bytes = new byte[stream.Size];
                        var buffer = bytes.AsBuffer();
                        await stream.ReadAsync(buffer, (uint)stream.Size, InputStreamOptions.None);
                        thumbUri = $"data:image/jpeg;base64,{Convert.ToBase64String(bytes)}";
                    }
                }
                catch { }
            }

            if (generation != Interlocked.Read(ref _updateGeneration))
                return;

            (string Title, string Artist)? loggedTrack = null;
            lock (_stateLock)
            {
                if (!string.Equals(finalTitle, _currentTitle, StringComparison.Ordinal) ||
                    !string.Equals(finalArtist, _currentArtist, StringComparison.Ordinal))
                {
                    // Finalize the previous track with its FULL actual listened_ms before switching
                    loggedTrack = FinalizeAndEnqueueCurrentLocked();

                    _currentTitle = finalTitle;
                    _currentArtist = finalArtist;
                    _currentAlbum = finalAlbum;
                    _currentSource = sourceName;
                    _currentDurationMs = durationMs;
                    _currentThumbnail = thumbUri;
                    _trackStartTime = DateTime.UtcNow;
                    _accumulatedPlayTime = 0.0;
                    _lastTimelinePositionSec = posSec;
                    _lastPollTime = DateTime.UtcNow;
                    _isPlaying = currentlyPlaying;
                    _canSeek = canSeek;
                    _pausedSinceUtc = currentlyPlaying ? null : DateTime.UtcNow;
                    _isQualified = false;
                    _hasEnqueuedCurrent = false;

                    Console.WriteLine($"[GSMTC Now Playing] {_currentTitle} — {_currentArtist} ({_currentSource})");
                }
                else
                {
                    if (durationMs > 0 && _currentDurationMs == 0)
                        _currentDurationMs = durationMs;

                    if (string.IsNullOrEmpty(_currentThumbnail) && !string.IsNullOrEmpty(thumbUri))
                        _currentThumbnail = thumbUri;

                    _lastTimelinePositionSec = posSec;
                    _isPlaying = currentlyPlaying;
                    _canSeek = canSeek;
                    if (currentlyPlaying)
                        _pausedSinceUtc = null;
                    else
                        _pausedSinceUtc ??= DateTime.UtcNow;
                    _lastPollTime = DateTime.UtcNow;
                }
            }

            if (loggedTrack.HasValue)
            {
                TrackLogged?.Invoke(loggedTrack.Value.Title, loggedTrack.Value.Artist);
            }

            NotifyPlaybackChanged();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[GSMTC] Update media state error: {ex.Message}");
        }
    }

    internal static bool? EvaluateLocalPlayerDecision(
        string rawTitle,
        string cleanedArtist,
        string cleanedAlbum,
        Windows.Media.MediaPlaybackType? playbackType,
        bool strictShield,
        MusicGuardService guard)
    {
        if (playbackType == Windows.Media.MediaPlaybackType.Video ||
            guard.IsLocalVideoFile(rawTitle) ||
            guard.IsAdultOrExplicit(rawTitle) ||
            guard.IsNonMusicVideo(rawTitle))
        {
            return false;
        }

        bool hasRealArtist = !string.IsNullOrWhiteSpace(cleanedArtist) &&
                             !cleanedArtist.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase);

        if (hasRealArtist)
            return true;

        bool looksLikeAudio = playbackType == Windows.Media.MediaPlaybackType.Music ||
                              TitleCleaner.HasAudioFileExtension(rawTitle) ||
                              !string.IsNullOrWhiteSpace(cleanedAlbum);

        if (strictShield)
            return false;

        return looksLikeAudio ? true : null;
    }

    private async Task<(string Title, string Artist, string Album, bool IsValidSong)> ProcessThroughGuardAsync(
        string rawTitle,
        string rawArtist,
        string rawAlbum,
        string sourceName,
        int tier,
        Windows.Media.MediaPlaybackType? playbackType)
    {
        var cleaned = TitleCleaner.CleanMediaTitle(rawTitle, rawArtist, rawAlbum);

        // Tier 1: Dedicated music players (Spotify, Mornye, Apple Music, Tidal, Foobar2000, etc.) are trusted
        if (tier == 1)
        {
            return (cleaned.Title, cleaned.Artist, cleaned.Album, !string.IsNullOrWhiteSpace(cleaned.Title));
        }

        // Tier 2: General dual audio+video local media players (Media Player, Screenbox, PotPlayer, VLC, MPV)
        if (tier == 2)
        {
            bool? localDecision = EvaluateLocalPlayerDecision(
                rawTitle,
                cleaned.Artist,
                cleaned.Album,
                playbackType,
                _configService.Config.StrictMusicShield,
                _musicGuardService);

            if (localDecision.HasValue)
            {
                return localDecision.Value
                    ? (cleaned.Title, cleaned.Artist, cleaned.Album, !string.IsNullOrWhiteSpace(cleaned.Title))
                    : ("", "", "", false);
            }
        }

        // 1. Platform/generic tab titles (e.g. "Facebook", "Instagram", "YouTube", "New Tab")
        if (_musicGuardService.IsBlockedPlatformTitle(cleaned.Title))
        {
            return ("", "", "", false);
        }

        // 2. Adult Shield
        if (_musicGuardService.IsAdultOrExplicit(rawTitle, sourceName))
        {
            return ("", "", "", false);
        }

        // 3. Non-music video tag filter
        if (_musicGuardService.IsNonMusicVideo(rawTitle))
        {
            return ("", "", "", false);
        }

        // 4. Catalog Validation Check (iTunes)
        var cat = await _musicGuardService.CheckItunesCatalogAsync(cleaned.Title, cleaned.Artist);
        if (cat.IsVerified)
        {
            return (cat.VerifiedTitle ?? cleaned.Title, cat.VerifiedArtist ?? cleaned.Artist, cat.VerifiedAlbum ?? cleaned.Album, true);
        }

        // 5. Strict Music Shield rejects unverified browser/general media
        if (_configService.Config.StrictMusicShield)
        {
            return ("", "", "", false);
        }

        return (cleaned.Title, cleaned.Artist, cleaned.Album, !string.IsNullOrWhiteSpace(cleaned.Title));
    }

    private GlobalSystemMediaTransportControlsSession? GetCurrentSessionSnapshot()
    {
        lock (_stateLock)
        {
            return _currentSession;
        }
    }

    private void OnProgressTick(object? state)
    {
        if (!_running) return;

        // Every 3 seconds (6 x 500ms ticks), re-check if a higher-priority session started playing
        int ticks = Interlocked.Increment(ref _tickCount);
        if (ticks % 6 == 0)
        {
            try
            {
                var best = _sessionManagerHelper.SelectBestSession();
                var current = GetCurrentSessionSnapshot();
                if (best != null &&
                    !string.Equals(best.SourceAppUserModelId, current?.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase))
                {
                    AttachSession(best);
                    return;
                }
            }
            catch { }
        }

        (string Title, string Artist)? repeatedTrack = null;
        (string Title, string Artist)? flushedPausedTrack = null;
        bool shouldNotify = false;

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

                // Repeat-one detection & real-time extrapolated position via GSMTC timeline
                if (now < _suppressTimelineReadUntilUtc)
                {
                    if (delta is > 0 and < 3.0)
                    {
                        _lastTimelinePositionSec = Math.Min(
                            _currentDurationMs > 0 ? _currentDurationMs / 1000.0 : double.MaxValue,
                            _lastTimelinePositionSec + delta);
                    }
                }
                else
                {
                    try
                    {
                        var timeline = _currentSession?.GetTimelineProperties();
                        if (timeline != null)
                        {
                            double newPosSec = ComputeEffectiveTimelineSeconds(timeline, isPlaying: true, _currentDurationMs);
                            int minSec = _configService.Config.MinListenSeconds;
                            if (_isQualified &&
                                _lastTimelinePositionSec > Math.Max(15, minSec) &&
                                newPosSec >= 0 && newPosSec < 5.0)
                            {
                                repeatedTrack = FinalizeAndEnqueueCurrentLocked();
                                _trackStartTime = DateTime.UtcNow;
                                _accumulatedPlayTime = 0.0;
                                _isQualified = false;
                                _hasEnqueuedCurrent = false;
                            }
                            _lastTimelinePositionSec = newPosSec;
                        }
                    }
                    catch { }
                }

                UpdateQualificationLocked();
                shouldNotify = true;
            }
            else
            {
                flushedPausedTrack = EvaluatePausedFlushLocked(now);
            }
        }

        if (repeatedTrack.HasValue)
        {
            TrackLogged?.Invoke(repeatedTrack.Value.Title, repeatedTrack.Value.Artist);
        }

        if (flushedPausedTrack.HasValue)
        {
            TrackLogged?.Invoke(flushedPausedTrack.Value.Title, flushedPausedTrack.Value.Artist);
            shouldNotify = true;
        }

        if (shouldNotify)
        {
            NotifyPlaybackChanged();
        }
    }

    private static double ComputeEffectiveTimelineSeconds(
        GlobalSystemMediaTransportControlsSessionTimelineProperties? timeline,
        bool isPlaying,
        long durationMs)
    {
        if (timeline == null)
            return 0;

        return ExtrapolateTimelineSeconds(
            timeline.Position.TotalSeconds,
            timeline.LastUpdatedTime,
            DateTimeOffset.UtcNow,
            isPlaying,
            durationMs / 1000.0);
    }

    internal static double ExtrapolateTimelineSeconds(
        double reportedPosSec,
        DateTimeOffset lastUpdatedUtc,
        DateTimeOffset nowUtc,
        bool isPlaying,
        double durationSec)
    {
        double pos = Math.Max(0.0, reportedPosSec);
        if (isPlaying && lastUpdatedUtc.Year >= 2000)
        {
            double driftSec = (nowUtc - lastUpdatedUtc).TotalSeconds;
            if (driftSec is > 0.0 and < 600.0)
            {
                pos += driftSec;
            }
        }

        if (durationSec > 0.0 && pos > durationSec)
        {
            pos = durationSec;
        }

        return pos;
    }

    internal (string Title, string Artist)? EvaluatePausedFlushLocked(DateTime nowUtc)
    {
        if (_isPlaying || !_isQualified || _hasEnqueuedCurrent || string.IsNullOrEmpty(_currentTitle))
            return null;

        _pausedSinceUtc ??= nowUtc;
        if ((nowUtc - _pausedSinceUtc.Value).TotalSeconds >= PausedFlushThresholdSeconds)
        {
            return FinalizeAndEnqueueCurrentLocked();
        }

        return null;
    }

    internal void SeedTrackStateForTest(
        string title,
        string artist,
        string album,
        string source,
        long durationMs,
        double accumulatedSec,
        bool isPlaying,
        DateTime? pausedSinceUtc)
    {
        lock (_stateLock)
        {
            _currentTitle = title;
            _currentArtist = artist;
            _currentAlbum = album;
            _currentSource = source;
            _currentDurationMs = durationMs;
            _accumulatedPlayTime = accumulatedSec;
            _trackStartTime = DateTime.UtcNow.AddSeconds(-accumulatedSec);
            _lastPollTime = DateTime.UtcNow;
            _isPlaying = isPlaying;
            _pausedSinceUtc = pausedSinceUtc;
            _isQualified = false;
            _hasEnqueuedCurrent = false;
            UpdateQualificationLocked();
        }
    }

    internal (string Title, string Artist)? EvaluatePausedFlushForTest(DateTime nowUtc)
    {
        lock (_stateLock)
        {
            return EvaluatePausedFlushLocked(nowUtc);
        }
    }

    internal (string Title, string Artist)? FinalizeCurrentForTest()
    {
        lock (_stateLock)
        {
            return FinalizeAndEnqueueCurrentLocked();
        }
    }

    private void UpdateQualificationLocked()
    {
        if (_isQualified || string.IsNullOrEmpty(_currentTitle))
            return;

        int minSec = _configService.Config.MinListenSeconds;
        int minPct = _configService.Config.MinCompletionPercent;

        bool meetsMinTime = _accumulatedPlayTime >= minSec;
        bool meetsPercent = _currentDurationMs > 0 &&
                            (_accumulatedPlayTime * 1000.0 / _currentDurationMs) * 100.0 >= minPct;

        if (meetsMinTime || meetsPercent)
        {
            _isQualified = true;
            Console.WriteLine($"[Qualified] {_currentTitle} by {_currentArtist} ({_accumulatedPlayTime:F0}s so far)");
        }
    }

    private (string Title, string Artist)? FinalizeAndEnqueueCurrentLocked()
    {
        if (_hasEnqueuedCurrent || string.IsNullOrEmpty(_currentTitle))
            return null;

        UpdateQualificationLocked();
        if (!_isQualified)
            return null;

        long listenedMs = (long)(_accumulatedPlayTime * 1000.0);
        if (_currentDurationMs > 0 && listenedMs > _currentDurationMs)
        {
            listenedMs = _currentDurationMs;
        }

        long startUtc = new DateTimeOffset(_trackStartTime).ToUnixTimeMilliseconds();

        long id = _databaseService.Enqueue(
            title: _currentTitle,
            artist: _currentArtist,
            album: _currentAlbum,
            durationMs: _currentDurationMs,
            listenedMs: listenedMs,
            sourceApp: _currentSource,
            timestampUtc: startUtc);

        _hasEnqueuedCurrent = true;
        if (id > 0)
        {
            Console.WriteLine($"[Logged Play] Queued: {_currentTitle} by {_currentArtist} ({listenedMs / 1000}s listened)");
            return (_currentTitle, _currentArtist);
        }

        return null;
    }

    private void HandleMediaStopped()
    {
        (string Title, string Artist)? loggedTrack = null;
        bool hadTrack = false;

        lock (_stateLock)
        {
            if (!string.IsNullOrEmpty(_currentTitle))
            {
                hadTrack = true;
                loggedTrack = FinalizeAndEnqueueCurrentLocked();
                _currentTitle = "";
                _currentArtist = "";
                _currentAlbum = "";
                _currentThumbnail = null;
                _accumulatedPlayTime = 0;
                _lastTimelinePositionSec = 0;
                _pausedSinceUtc = null;
                _isPlaying = false;
                _canSeek = false;
                _isQualified = false;
                _hasEnqueuedCurrent = false;
            }
        }

        if (loggedTrack.HasValue)
        {
            TrackLogged?.Invoke(loggedTrack.Value.Title, loggedTrack.Value.Artist);
        }

        if (hadTrack)
        {
            NotifyPlaybackChanged();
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
                PositionMs = _lastTimelinePositionSec > 0 ? (long)(_lastTimelinePositionSec * 1000.0) : 0,
                IsPlaying = _isPlaying,
                CanSeek = _canSeek,
                IsLogged = _isQualified,
                Thumbnail = _currentThumbnail
            };
        }
    }

    private void NotifyPlaybackChanged()
    {
        PlaybackChanged?.Invoke(GetNowPlaying());
    }

    public async Task TryTogglePlayPauseAsync()
    {
        var session = GetCurrentSessionSnapshot();
        if (session != null)
        {
            try { await session.TryTogglePlayPauseAsync(); } catch { }
        }
    }

    public async Task TrySkipNextAsync()
    {
        var session = GetCurrentSessionSnapshot();
        if (session != null)
        {
            try { await session.TrySkipNextAsync(); } catch { }
        }
    }

    public async Task TrySkipPreviousAsync()
    {
        var session = GetCurrentSessionSnapshot();
        if (session != null)
        {
            try { await session.TrySkipPreviousAsync(); } catch { }
        }
    }

    public async Task<bool> TrySeekAsync(long positionMs)
    {
        GlobalSystemMediaTransportControlsSession? session;
        long durationMs;
        lock (_stateLock)
        {
            session = _currentSession;
            durationMs = _currentDurationMs;
        }

        if (session == null || durationMs <= 0)
            return false;

        long targetMs = Math.Clamp(positionMs, 0, durationMs);
        long startTicks = 0;
        try
        {
            var timeline = session.GetTimelineProperties();
            if (timeline != null)
                startTicks = timeline.StartTime.Ticks;
        }
        catch { }

        long targetTicks = startTicks + (targetMs * TimeSpan.TicksPerMillisecond);

        try
        {
            bool ok = await session.TryChangePlaybackPositionAsync(targetTicks);
            if (ok)
            {
                lock (_stateLock)
                {
                    _lastTimelinePositionSec = targetMs / 1000.0;
                    _lastPollTime = DateTime.UtcNow;
                    _suppressTimelineReadUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
                }
                NotifyPlaybackChanged();
            }
            return ok;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _running = false;
        _progressTimer?.Dispose();
        _progressTimer = null;

        GlobalSystemMediaTransportControlsSession? sessionToDetach;
        // Flush any in-progress qualified play before exiting
        lock (_stateLock)
        {
            FinalizeAndEnqueueCurrentLocked();
            sessionToDetach = _currentSession;
            _currentSession = null;
        }

        if (_sessionManager != null)
        {
            try { _sessionManager.CurrentSessionChanged -= OnCurrentSessionChanged; } catch { }
            try { _sessionManager.SessionsChanged -= OnSessionsChanged; } catch { }
        }
        if (sessionToDetach != null)
        {
            try
            {
                sessionToDetach.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                sessionToDetach.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            }
            catch { }
        }
    }
}
