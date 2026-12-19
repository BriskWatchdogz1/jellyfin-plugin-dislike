using Jellyfin.Plugin.Dislike.Configuration;
using Jellyfin.Plugin.Dislike.Filtering;
using Xunit;

namespace Jellyfin.Plugin.Dislike.Tests;

public class ArtistRuleTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("Lead Lynx", "lead lynx")]
    [InlineData("Lead Lynx|Guest Wolf", "lead lynx")]
    [InlineData("|Guest Wolf", "guest wolf")]
    [InlineData(" |Guest Wolf", "guest wolf")]
    [InlineData("M\u00f6tley Cr\u00fce|X", "motley crue")]
    public void MainArtistIsTheFirstNonEmptyPartCleaned(string? column, string? expected)
    {
        Assert.Equal(expected, ArtistRule.MainArtistClean(column));
    }

    [Theory]
    [InlineData(ArtistDislikeScope.AlbumArtist)]
    [InlineData(ArtistDislikeScope.AlbumOrMainArtist)]
    [InlineData(ArtistDislikeScope.AnyArtist)]
    public void AlbumArtistValueAlwaysCounts(ArtistDislikeScope scope)
    {
        Assert.True(ArtistRule.Counts(true, "guest wolf", "Lead Lynx|Guest Wolf", scope));
    }

    [Theory]
    [InlineData(ArtistDislikeScope.AlbumArtist, "Guest Wolf|Lead Lynx", "guest wolf", false)]
    [InlineData(ArtistDislikeScope.AlbumOrMainArtist, "Guest Wolf|Lead Lynx", "guest wolf", true)]
    [InlineData(ArtistDislikeScope.AlbumOrMainArtist, "Guest Wolf|Lead Lynx", "lead lynx", false)]
    [InlineData(ArtistDislikeScope.AlbumOrMainArtist, "Lead Lynx|Guest Wolf", "guest wolf", false)]
    [InlineData(ArtistDislikeScope.AlbumOrMainArtist, null, "guest wolf", false)]
    [InlineData(ArtistDislikeScope.AnyArtist, "Lead Lynx|Guest Wolf", "guest wolf", true)]
    [InlineData(ArtistDislikeScope.AnyArtist, "Guest Wolf|Lead Lynx", "lead lynx", true)]
    public void TrackArtistValueFollowsTheScope(ArtistDislikeScope scope, string? column, string clean, bool expected)
    {
        Assert.Equal(expected, ArtistRule.Counts(false, clean, column, scope));
    }

    [Theory]
    [InlineData("AlbumArtist", ArtistDislikeScope.AlbumArtist)]
    [InlineData("albumartist", ArtistDislikeScope.AlbumArtist)]
    [InlineData("ALBUMORMAINARTIST", ArtistDislikeScope.AlbumOrMainArtist)]
    [InlineData("anyartist", ArtistDislikeScope.AnyArtist)]
    [InlineData(" AnyArtist ", ArtistDislikeScope.AnyArtist)]
    [InlineData(null, ArtistDislikeScope.AlbumOrMainArtist)]
    [InlineData("", ArtistDislikeScope.AlbumOrMainArtist)]
    [InlineData("nonsense", ArtistDislikeScope.AlbumOrMainArtist)]
    [InlineData("7", ArtistDislikeScope.AlbumOrMainArtist)]
    public void ScopeParsing(string? value, ArtistDislikeScope expected)
    {
        Assert.Equal(expected, ArtistDislikeScopes.Parse(value));
    }

    [Fact]
    public void DefaultSettingsParseToTheDefaultScope()
    {
        Assert.Equal(ArtistDislikeScope.AlbumOrMainArtist, ArtistDislikeScopes.Parse(new PluginConfiguration().ArtistDislikeScope));
    }
}
