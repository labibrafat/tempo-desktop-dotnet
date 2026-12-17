using TempoDesktop.Services;
using Xunit;

namespace TempoDesktop.Tests;

public class MediaSessionManagerTests
{
    [Theory]
    [InlineData("Spotify", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", 1)]
    [InlineData("Apple Music", "AppleMusic_zpdnekdrzrea0!App", 1)]
    [InlineData("Tidal", "TIDAL.exe", 1)]
    [InlineData("Foobar2000", "foobar2000.exe", 1)]
    [InlineData("MusicBee", "MusicBee.exe", 1)]
    [InlineData("VLC", "vlc.exe", 2)]
    [InlineData("Chrome", "chrome.exe", 3)]
    [InlineData("Edge", "msedge.exe", 3)]
    [InlineData("Firefox", "firefox.exe", 3)]
    [InlineData("Brave", "brave.exe", 3)]
    [InlineData("Opera", "opera.exe", 3)]
    public void DeterminePriorityTier_ClassifiesSessionsCorrectly(string displayName, string appId, int expectedTier)
    {
        int tier = MediaSessionManager.DeterminePriorityTier(displayName, appId);
        Assert.Equal(expectedTier, tier);
    }

    [Fact]
    public void SmartPriority_SpotifyBeatsYouTube()
    {
        int spotifyTier = MediaSessionManager.DeterminePriorityTier("Spotify", "Spotify.exe");
        int youtubeBrowserTier = MediaSessionManager.DeterminePriorityTier("Chrome", "chrome.exe");

        // Lower number = higher priority
        Assert.True(spotifyTier < youtubeBrowserTier, "Spotify (Tier 1) must prioritize over YouTube/Chrome (Tier 3)");
    }

    [Theory]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [InlineData("chrome.exe", "Chrome")]
    [InlineData("msedge.exe", "Edge")]
    [InlineData("firefox.exe", "Firefox")]
    [InlineData("vlc.exe", "VLC")]
    public void CleanSourceName_ResolvesFriendlyNames(string rawAppId, string expectedFriendlyName)
    {
        string cleaned = MediaSessionManager.CleanSourceName(rawAppId);
        Assert.Equal(expectedFriendlyName, cleaned);
    }
}
