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
    [InlineData("308046B0AF4A39CB", "Firefox")]
    [InlineData("com.zarz.mornye", "Mornye")]
    [InlineData("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Media Player")]
    [InlineData("18496Starpine.Screenbox_rm8wvch11q4my!App", "Screenbox")]
    [InlineData("PotPlayerMini64.exe", "PotPlayer")]
    [InlineData("iTunes.exe", "iTunes")]
    [InlineData("chrome.exe", "Chrome")]
    [InlineData("msedge.exe", "Edge")]
    [InlineData("firefox.exe", "Firefox")]
    [InlineData("vlc.exe", "VLC")]
    public void CleanSourceName_ResolvesFriendlyNames(string rawAppId, string expectedFriendlyName)
    {
        string cleaned = MediaSessionManager.CleanSourceName(rawAppId);
        Assert.Equal(expectedFriendlyName, cleaned);
    }

    [Theory]
    [InlineData("Media Player", "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", 2)]
    [InlineData("Screenbox", "18496Starpine.Screenbox_rm8wvch11q4my!App", 2)]
    [InlineData("PotPlayer", "PotPlayerMini64.exe", 2)]
    [InlineData("iTunes", "iTunes.exe", 1)]
    [InlineData("Mornye", "com.zarz.mornye", 1)]
    public void DeterminePriorityTier_ClassifiesLocalPlayersCorrectly(string displayName, string appId, int expectedTier)
    {
        Assert.Equal(expectedTier, MediaSessionManager.DeterminePriorityTier(displayName, appId));
    }

    [Theory]
    [InlineData("308046B0AF4A39CB;PrivateBrowsingAUMID", true)]
    [InlineData("msedge.exe;InPrivate", true)]
    [InlineData("308046B0AF4A39CB", false)]
    [InlineData("Spotify", false)]
    public void IsPrivateBrowsingSession_DetectsPrivateWindows(string appId, bool expected)
    {
        Assert.Equal(expected, MediaSessionManager.IsPrivateBrowsingSession(appId));
    }

    [Fact]
    public void SelectBestFromItems_PausedSpotifyDoesNotBlockPlayingChrome()
    {
        var items = new List<MediaSessionItem>
        {
            new() { AppId = "Spotify.exe", DisplayName = "Spotify", PriorityTier = 1, IsPlaying = false },
            new() { AppId = "chrome.exe", DisplayName = "Chrome", PriorityTier = 3, IsPlaying = true }
        };

        var picked = MediaSessionManager.SelectBestFromItems(items, "Auto", trackBrowsers: true, "Spotify.exe");
        Assert.NotNull(picked);
        Assert.Equal("Chrome", picked!.DisplayName);
    }

    [Fact]
    public void SelectBestFromItems_PlayingSpotifyBeatsPlayingChrome()
    {
        var items = new List<MediaSessionItem>
        {
            new() { AppId = "Spotify.exe", DisplayName = "Spotify", PriorityTier = 1, IsPlaying = true },
            new() { AppId = "chrome.exe", DisplayName = "Chrome", PriorityTier = 3, IsPlaying = true }
        };

        var picked = MediaSessionManager.SelectBestFromItems(items, "Auto", trackBrowsers: true, "chrome.exe");
        Assert.NotNull(picked);
        Assert.Equal("Spotify", picked!.DisplayName);
    }
}
