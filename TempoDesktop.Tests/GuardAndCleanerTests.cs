using System.IO;
using TempoDesktop.Helpers;
using TempoDesktop.Services;
using Xunit;

namespace TempoDesktop.Tests;

public class GuardAndCleanerTests
{
    [Fact]
    public void TitleCleaner_PreservesUnbalancedQuotesInsideTrackTitle()
    {
        var res = TitleCleaner.CleanMediaTitle("\"Slut!\" (Taylor's Version) (From The Vault)", "Taylor Swift");
        Assert.Equal("\"Slut!\" (Taylor's Version) (From The Vault)", res.Title);
        Assert.Equal("Taylor Swift", res.Artist);
    }

    [Fact]
    public void TitleCleaner_StripsMatchingOuterQuotesAndYouTubeNotificationPrefix()
    {
        var res = TitleCleaner.CleanMediaTitle("(3) \"Artist Name - Cool Song (Official Video)\"", "YouTube");
        Assert.Equal("Cool Song", res.Title);
        Assert.Equal("Artist Name", res.Artist);
    }

    [Fact]
    public void MusicGuard_BlocksGenericPlatformTitlesAndDoesNotFalsePositiveLegitSongs()
    {
        var guard = new MusicGuardService();

        Assert.True(guard.IsBlockedPlatformTitle("Facebook"));
        Assert.True(guard.IsBlockedPlatformTitle("Instagram"));
        Assert.True(guard.IsBlockedPlatformTitle("YouTube"));
        Assert.False(guard.IsBlockedPlatformTitle("Wicked Game"));

        // "Sex on Fire" must NOT be flagged as adult content
        Assert.False(guard.IsAdultOrExplicit("Sex on Fire", "Spotify"));
        Assert.False(guard.IsAdultOrExplicit("SexyBack", "Chrome"));
        Assert.True(guard.IsAdultOrExplicit("pornhub video", "Chrome"));
    }

    [Fact]
    public void MusicGuard_StrongTitleMatch_RejectsShortSubstringCollision()
    {
        Assert.False(MusicGuardService.IsStrongTitleMatch("Facebook", "Facebook Story", requireExact: false));
        Assert.False(MusicGuardService.IsStrongTitleMatch("Facebook", "Facebook Story", requireExact: true));
        Assert.True(MusicGuardService.IsStrongTitleMatch("Wicked Game", "Wicked Game", requireExact: true));
        Assert.True(MusicGuardService.IsStrongTitleMatch("Wicked Game", "Wicked Game (Remaster)", requireExact: false) == false);
    }

    [Fact]
    public void DatabaseService_MarkFailedTransitionsAfterMaxRetriesAndRetryResets()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"tempo_retry_test_{Guid.NewGuid():N}.db");
        try
        {
            var db = new DatabaseService(dbPath);
            long id = db.Enqueue("Track", "Artist", "Album", 200000, 150000, "Spotify", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), thumbnail: "data:image/jpeg;base64,HUGE");
            Assert.True(id > 0);

            // Thumbnails must never be persisted
            var pending = db.GetPending(10);
            Assert.Null(pending[0].Thumbnail);

            for (int i = 0; i < DatabaseService.MaxRetryCount; i++)
            {
                db.MarkFailed(new[] { id }, $"err-{i}");
            }

            var (p, s, f) = db.GetQueueCounts();
            Assert.Equal(0, p);
            Assert.Equal(0, s);
            Assert.Equal(1, f);

            int retried = db.RetryFailedPlays();
            Assert.Equal(1, retried);

            (p, s, f) = db.GetQueueCounts();
            Assert.Equal(1, p);
            Assert.Equal(0, f);
        }
        finally
        {
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public void DatabaseService_EscapeCsvCell_NeutralizesFormulaInjection()
    {
        Assert.Equal("\"'=CMD|'/C calc'!A0\"", DatabaseService.EscapeCsvCell("=CMD|'/C calc'!A0"));
        Assert.Equal("\"'+1+1\"", DatabaseService.EscapeCsvCell("+1+1"));
        Assert.Equal("\"'@SUM(A1)\"", DatabaseService.EscapeCsvCell("@SUM(A1)"));
        Assert.Equal("\"Normal \"\"Title\"\"\"", DatabaseService.EscapeCsvCell("Normal \"Title\""));
    }

    [Fact]
    public void TitleCleaner_CleansLocalAudioFilenamesWithoutBreakingYears()
    {
        var flac = TitleCleaner.CleanMediaTitle("01 - Pink Floyd - Time.flac", "");
        Assert.Equal("Time", flac.Title);
        Assert.Equal("Pink Floyd", flac.Artist);

        var underscored = TitleCleaner.CleanMediaTitle("03. Bohemian_Rhapsody.mp3", "Queen");
        Assert.Equal("Bohemian Rhapsody", underscored.Title);
        Assert.Equal("Queen", underscored.Artist);

        var year = TitleCleaner.CleanMediaTitle("1979.mp3", "The Smashing Pumpkins");
        Assert.Equal("1979", year.Title);
    }

    [Fact]
    public void MusicGuard_IsLocalVideoFile_DetectsExtensionsAndReleaseTags()
    {
        var guard = new MusicGuardService();

        Assert.True(guard.IsLocalVideoFile("Movie.2024.1080p.BluRay.mkv"));
        Assert.True(guard.IsLocalVideoFile("Show.S01E02.mp4"));
        Assert.False(guard.IsLocalVideoFile("01 - Pink Floyd - Time.flac"));
        Assert.False(guard.IsLocalVideoFile("song.mp3"));
    }

    [Fact]
    public void MediaListener_EvaluateLocalPlayerDecision_HandlesMusicVideoAndUntagged()
    {
        var guard = new MusicGuardService();

        // Rich-metadata local song: accepted offline regardless of strict shield
        Assert.True(MediaListenerService.EvaluateLocalPlayerDecision(
            "Time.flac", "Pink Floyd", "Dark Side of the Moon",
            Windows.Media.MediaPlaybackType.Music, strictShield: true, guard));

        // Local video: always rejected
        Assert.False(MediaListenerService.EvaluateLocalPlayerDecision(
            "Movie.1080p.mkv", "Director", "",
            Windows.Media.MediaPlaybackType.Video, strictShield: false, guard));

        // Untagged local file: skipped when strict shield is ON, allowed when OFF
        Assert.False(MediaListenerService.EvaluateLocalPlayerDecision(
            "voice_note.mp3", "Unknown Artist", "",
            Windows.Media.MediaPlaybackType.Music, strictShield: true, guard));

        Assert.True(MediaListenerService.EvaluateLocalPlayerDecision(
            "voice_note.mp3", "Unknown Artist", "",
            Windows.Media.MediaPlaybackType.Music, strictShield: false, guard));
    }
}
