using System.IO;
using TempoDesktop.Services;
using Xunit;

namespace TempoDesktop.Tests;

public class DatabaseServiceTests : IDisposable
{
    private readonly string _testDbPath;
    private readonly DatabaseService _dbService;

    public DatabaseServiceTests()
    {
        _testDbPath = Path.Combine(Path.GetTempPath(), $"tempo_test_{Guid.NewGuid():N}.db");
        _dbService = new DatabaseService(_testDbPath);
    }

    [Fact]
    public void Enqueue_ValidTrack_ReturnsPositiveIdAndIncrementsPendingCount()
    {
        long id = _dbService.Enqueue(
            title: "Bohemian Rhapsody",
            artist: "Queen",
            album: "A Night at the Opera",
            durationMs: 354000,
            listenedMs: 200000,
            sourceApp: "Spotify",
            timestampUtc: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            thumbnail: null
        );

        Assert.True(id > 0);

        var (pending, synced, failed) = _dbService.GetQueueCounts();
        Assert.Equal(1, pending);
        Assert.Equal(0, synced);
        Assert.Equal(0, failed);
    }

    [Fact]
    public void Enqueue_DuplicateTrackWithinWindow_ReturnsNegativeOne()
    {
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        long id1 = _dbService.Enqueue(
            title: "Hotel California",
            artist: "Eagles",
            album: "Hotel California",
            durationMs: 390000,
            listenedMs: 250000,
            sourceApp: "Spotify",
            timestampUtc: timestamp,
            thumbnail: null
        );
        Assert.True(id1 > 0);

        // Immediate identical play should be deduplicated
        long id2 = _dbService.Enqueue(
            title: "Hotel California",
            artist: "Eagles",
            album: "Hotel California",
            durationMs: 390000,
            listenedMs: 250000,
            sourceApp: "Spotify",
            timestampUtc: timestamp + 5000, // 5s later
            thumbnail: null
        );
        Assert.Equal(-1, id2);
    }

    [Fact]
    public void MarkSynced_UpdatesStatusToSynced()
    {
        long id = _dbService.Enqueue(
            title: "Starboy",
            artist: "The Weeknd",
            album: "Starboy",
            durationMs: 230000,
            listenedMs: 180000,
            sourceApp: "Spotify",
            timestampUtc: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        );

        _dbService.MarkSynced(new List<long> { id });

        var (pending, synced, _) = _dbService.GetQueueCounts();
        Assert.Equal(0, pending);
        Assert.Equal(1, synced);
    }

    [Fact]
    public void ClearAllHistory_EmptiesPlays()
    {
        _dbService.Enqueue("Song 1", "Artist 1", "Album 1", 180000, 100000, "Desktop", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _dbService.ClearAllHistory();

        var (pending, synced, failed) = _dbService.GetQueueCounts();
        Assert.Equal(0, pending);
        Assert.Equal(0, synced);
        Assert.Equal(0, failed);
    }

    [Fact]
    public void GetPending_WithMinAgeMs_HoldsFreshPlaysUntilSettled()
    {
        long id = _dbService.Enqueue("Fresh Song", "Artist", "Album", 200000, 120000, "Spotify", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Assert.True(id > 0);

        // Fresh play is held back when minAgeMs = 40_000
        Assert.Empty(_dbService.GetPending(10, minAgeMs: 40_000));
        // Still returned when bypassing the settle window (manual sync)
        Assert.Single(_dbService.GetPending(10, minAgeMs: 0));
    }

    [Fact]
    public void Enqueue_CaseInsensitiveDuplicateWithinWindow_ReturnsNegativeOne()
    {
        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long id1 = _dbService.Enqueue("Wicked Game", "Chris Isaak", "Heart Shaped World", 289000, 120000, "Mornye", ts);
        long id2 = _dbService.Enqueue("wicked game", "chris isaak", "Heart Shaped World", 289000, 120000, "Spotify", ts + 10000);

        Assert.True(id1 > 0);
        Assert.Equal(-1, id2);
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(_testDbPath))
            {
                File.Delete(_testDbPath);
            }
        }
        catch { }
    }
}
