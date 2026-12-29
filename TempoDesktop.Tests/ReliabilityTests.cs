using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TempoDesktop.Helpers;
using TempoDesktop.Models;
using TempoDesktop.Services;
using TempoDesktop.ViewModels;
using Xunit;

namespace TempoDesktop.Tests;

public class ReliabilityTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configPath;

    public ReliabilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"tempo_rel_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _configPath = Path.Combine(_tempDir, "config.json");
    }

    private sealed class DelegateHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;
        public int CallCount { get; private set; }

        public DelegateHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(_handler(request));
        }
    }

    [Fact]
    public async Task SyncClientService_Http500_BacksOffWithoutMarkingFailed()
    {
        var configService = new ConfigService(_configPath);
        configService.Update(c =>
        {
            c.Paired = true;
            c.PhoneIp = "192.168.1.50";
            c.PhonePort = 8765;
            c.AuthToken = "0123456789abcdef0123456789abcdef";
            c.AutoDiscover = false;
        });

        string dbPath = Path.Combine(_tempDir, "queue_500.db");
        var db = new DatabaseService(dbPath);
        db.Enqueue("Server Error Song", "Artist", "Album", 180000, 120000, "Spotify");

        using var handler = new DelegateHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var httpClient = new HttpClient(handler);
        using var sync = new SyncClientService(configService, db, new PhoneDiscoveryService(), httpClient);

        var (synced1, status1) = await sync.SyncBatchAsync(bypassSettleWindow: true);
        Assert.Equal(0, synced1);
        Assert.Contains("500", status1);
        Assert.Contains("cooldown", status1, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, handler.CallCount);

        var pending = db.GetPending(10);
        Assert.Single(pending);
        Assert.Equal(0, pending[0].RetryCount);

        var (synced2, status2) = await sync.SyncBatchAsync(ignoreBackoff: false, bypassSettleWindow: true);
        Assert.Equal(0, synced2);
        Assert.Contains("cooldown", status2, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task SyncClientService_Unauthorized_SelfHealsUpToThreeRotationSteps()
    {
        const string token0 = "0123456789abcdef0123456789abcdef";
        string token1 = HmacSigner.RotateToken(token0);
        string token2 = HmacSigner.RotateToken(token1);
        string token3 = HmacSigner.RotateToken(token2);
        string token4 = HmacSigner.RotateToken(token3);

        var configService = new ConfigService(_configPath);
        configService.Update(c =>
        {
            c.Paired = true;
            c.PhoneIp = "192.168.1.50";
            c.PhonePort = 8765;
            c.AuthToken = token0;
            c.AutoDiscover = false;
        });

        string dbPath = Path.Combine(_tempDir, "queue_401.db");
        var db = new DatabaseService(dbPath);
        db.Enqueue("Rotated Token Song", "Artist", "Album", 200000, 150000, "Spotify");

        using var handler = new DelegateHttpMessageHandler(req =>
        {
            string? auth = req.Headers.Authorization?.Parameter;
            if (!string.Equals(auth, token3, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            if (req.RequestUri?.AbsolutePath == "/api/ping")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json")
                };
            }

            string okJson = JsonSerializer.Serialize(new
            {
                ok = true,
                accepted = 1,
                duplicates = 0,
                next_token = token4
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(okJson, Encoding.UTF8, "application/json")
            };
        });

        using var httpClient = new HttpClient(handler);
        using var sync = new SyncClientService(configService, db, new PhoneDiscoveryService(), httpClient);

        var (syncedCount, statusMsg) = await sync.SyncBatchAsync(bypassSettleWindow: true);
        Assert.Equal(1, syncedCount);
        Assert.Contains("Synced 1", statusMsg);
        Assert.Empty(db.GetPending(10));
        Assert.Equal(token4, configService.GetSnapshot().AuthToken);
    }

    [Fact]
    public void MediaListenerService_PausedQualifiedTrack_FlushesAfterFiveMinutesWithoutDoubleLogging()
    {
        var configService = new ConfigService(_configPath);
        string dbPath = Path.Combine(_tempDir, "queue_pause.db");
        var db = new DatabaseService(dbPath);
        using var guard = new MusicGuardService();
        using var listener = new MediaListenerService(configService, db, guard);

        var t0 = new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);
        listener.SeedTrackStateForTest(
            title: "Paused Song",
            artist: "Test Artist",
            album: "Test Album",
            source: "Spotify",
            durationMs: 240_000,
            accumulatedSec: 90,
            isPlaying: false,
            pausedSinceUtc: t0);

        Assert.Null(listener.EvaluatePausedFlushForTest(t0.AddMinutes(4)));
        Assert.Empty(db.GetPending(10));

        var flushed = listener.EvaluatePausedFlushForTest(t0.AddMinutes(5).AddSeconds(1));
        Assert.NotNull(flushed);
        Assert.Equal("Paused Song", flushed.Value.Title);
        Assert.Single(db.GetPending(10));

        // Subsequent flush attempts and finalization must not double-log
        Assert.Null(listener.EvaluatePausedFlushForTest(t0.AddMinutes(10)));
        Assert.Null(listener.FinalizeCurrentForTest());
        Assert.Single(db.GetPending(10));
    }

    [Theory]
    [InlineData(@"C:\Program Files\dotnet\dotnet.exe", false)]
    [InlineData(@"C:\tools\testhost.exe", false)]
    [InlineData("", false)]
    [InlineData(@"D:\tempo-desktop-dotnet\TempoDesktop.dll", false)]
    [InlineData(@"C:\Users\Alice\AppData\Local\Programs\TempoDesktop\TempoDesktop.exe", true)]
    public void AutostartService_IsValidAutostartTarget_BlocksDotnetHostAndAllowsAppExe(string path, bool expected)
    {
        Assert.Equal(expected, AutostartService.IsValidAutostartTarget(path));
    }

    [Fact]
    public void SettingsViewModel_ReconcilesAutostartFromRegistryProvider()
    {
        var configService = new ConfigService(_configPath);
        configService.Update(c => c.Autostart = false);

        var vm = new SettingsViewModel(configService, isAutostartEnabledProvider: () => true);

        Assert.True(vm.Autostart);
        Assert.True(configService.GetSnapshot().Autostart);
    }

    [Fact]
    public void DatabaseService_ThumbnailCleanup_CompactsWalAfterVacuum()
    {
        string dbPath = Path.Combine(_tempDir, "queue_wal.db");
        _ = new DatabaseService(dbPath);

        string hugeThumb = new('A', 512 * 1024);
        using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO queued_plays (
                    title, artist, album, duration_ms, listened_ms,
                    source_app, timestamp_utc, status, created_at, thumbnail
                ) VALUES (
                    'Bloated Track', 'Artist', 'Album', 180000, 120000,
                    'Spotify', 1700000000000, 'synced', 1700000000000, @thumb
                );
            ";
            cmd.Parameters.AddWithValue("@thumb", hugeThumb);
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        // Re-open via DatabaseService to trigger thumbnail cleanup + VACUUM + WAL checkpoint
        _ = new DatabaseService(dbPath);

        using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM queued_plays WHERE thumbnail IS NOT NULL;";
            Assert.Equal(0L, Convert.ToInt64(cmd.ExecuteScalar()));
        }
        SqliteConnection.ClearAllPools();

        string walPath = dbPath + "-wal";
        long walLength = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
        long dbLength = new FileInfo(dbPath).Length;

        Assert.Equal(0L, walLength);
        Assert.True(dbLength < 100_000, $"Expected compacted DB < 100KB, actual: {dbLength} bytes");
    }

    [Fact]
    public void NowPlayingInfo_DisplayPositionMs_PrefersTimelinePositionOverListenedMs()
    {
        var withTimeline = new NowPlayingInfo
        {
            DurationMs = 200_000,
            ListenedMs = 20_000,
            PositionMs = 100_000
        };
        Assert.Equal(100_000, withTimeline.DisplayPositionMs);
        Assert.Equal(50.0, withTimeline.ProgressPercent);
        Assert.Equal("1:40", withTimeline.FormattedElapsed);

        var fallback = new NowPlayingInfo
        {
            DurationMs = 200_000,
            ListenedMs = 50_000,
            PositionMs = 0
        };
        Assert.Equal(50_000, fallback.DisplayPositionMs);
        Assert.Equal(25.0, fallback.ProgressPercent);
        Assert.Equal("0:50", fallback.FormattedElapsed);
    }

    [Fact]
    public void MediaListenerService_ExtrapolateTimelineSeconds_AdvancesWhilePlayingAndClamps()
    {
        var updatedAt = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);
        var now = updatedAt.AddSeconds(3.5);

        // Playing: adds elapsed drift since LastUpdatedTime
        double playingPos = MediaListenerService.ExtrapolateTimelineSeconds(40.0, updatedAt, now, isPlaying: true, durationSec: 180.0);
        Assert.Equal(43.5, playingPos, precision: 2);

        // Paused: stays frozen at reported position
        double pausedPos = MediaListenerService.ExtrapolateTimelineSeconds(40.0, updatedAt, now, isPlaying: false, durationSec: 180.0);
        Assert.Equal(40.0, pausedPos, precision: 2);

        // Clamped at duration
        double clampedPos = MediaListenerService.ExtrapolateTimelineSeconds(179.0, updatedAt, now, isPlaying: true, durationSec: 180.0);
        Assert.Equal(180.0, clampedPos, precision: 2);
    }

    [Fact]
    public void ArtworkColorExtractor_BuildPaletteFromSeed_DerivesWarmDarkSurfaceAndLuminousAccent()
    {
        // Warm golden-amber album art seed
        var warm = ArtworkColorExtractor.BuildPaletteFromSeed(210, 155, 70);
        Assert.True(warm.SurfaceBg.R > warm.SurfaceBg.B);
        Assert.True(warm.SurfaceBg.R < 60); // stays dark for legibility
        Assert.True(warm.Accent.R > 180);   // luminous accent
        Assert.True(warm.OnAccent.R < 50);  // dark icon on luminous accent

        // Monochrome artwork falls back cleanly to crisp neutral silver accent
        var mono = ArtworkColorExtractor.BuildPaletteFromSeed(128, 128, 128);
        Assert.Equal(0xE4, mono.Accent.R);
        Assert.Equal(0xE4, mono.Accent.G);
        Assert.Equal(0xE7, mono.Accent.B);
    }

    [Fact]
    public void MainViewModel_Scrubbing_UpdatesElapsedAndSyncedLyricsContinuously()
    {
        var configService = new ConfigService(_configPath);
        var db = new DatabaseService(Path.Combine(_tempDir, "queue_scrub.db"));
        using var guard = new MusicGuardService();
        using var listener = new MediaListenerService(configService, db, guard);
        using var sync = new SyncClientService(configService, db, new PhoneDiscoveryService());
        using var pairing = new PairingService(configService);
        using var discord = new DiscordRpcService(configService);
        using var lyricsSvc = new LyricsService();
        var settingsVm = new SettingsViewModel(configService, isAutostartEnabledProvider: () => false);
        var vm = new MainViewModel(configService, db, listener, sync, pairing, discord, lyricsSvc, settingsVm);

        vm.NowPlaying = new NowPlayingInfo
        {
            Title = "Test Song",
            Artist = "Test Artist",
            DurationMs = 100_000,
            PositionMs = 10_000,
            IsPlaying = true,
            CanSeek = true
        };
        vm.Lyrics = new LyricsResult
        {
            Found = true,
            Synced = new List<LyricsLine>
            {
                new() { Time = 5, Text = "Line One" },
                new() { Time = 30, Text = "Line Two" },
                new() { Time = 60, Text = "Line Three" },
                new() { Time = 85, Text = "Line Four" }
            }
        };

        vm.BeginScrub(35.0);
        Assert.True(vm.IsUserSeeking);
        Assert.Equal(35.0, vm.NowPlayingProgress);
        Assert.Equal("0:35", vm.DisplayElapsedText);
        Assert.Equal("Line Two", vm.CurrentLyricLine);
        Assert.Equal("Line Three", vm.NextLyricLine);

        vm.UpdateScrub(70.0);
        Assert.Equal("1:10", vm.DisplayElapsedText);
        Assert.Equal("Line Three", vm.CurrentLyricLine);
        Assert.Equal("Line Four", vm.NextLyricLine);

        vm.CancelScrub();
        Assert.False(vm.IsUserSeeking);
        Assert.Equal("0:10", vm.DisplayElapsedText);
        Assert.Equal("Line One", vm.CurrentLyricLine);
        Assert.Equal("Line Two", vm.NextLyricLine);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }
}
