using System;
using Jellyfin.Plugin.Dislike.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.Dislike.Tests;

public class CacheInvalidatorTests
{
    [Theory]
    [InlineData(UserDataSaveReason.UpdateUserRating)]
    [InlineData(UserDataSaveReason.UpdateUserData)]
    [InlineData(UserDataSaveReason.Import)]
    public void RatingReasonsAreRelevantForSongAlbumArtist(UserDataSaveReason reason)
    {
        Assert.True(CacheInvalidator.IsRelevant(reason, typeof(Audio)));
        Assert.True(CacheInvalidator.IsRelevant(reason, typeof(MusicAlbum)));
        Assert.True(CacheInvalidator.IsRelevant(reason, typeof(MusicArtist)));
    }

    [Theory]
    [InlineData(UserDataSaveReason.PlaybackStart)]
    [InlineData(UserDataSaveReason.PlaybackProgress)]
    [InlineData(UserDataSaveReason.PlaybackFinished)]
    [InlineData(UserDataSaveReason.TogglePlayed)]
    public void PlaybackReasonsAreNot(UserDataSaveReason reason)
    {
        Assert.False(CacheInvalidator.IsRelevant(reason, typeof(Audio)));
        Assert.False(CacheInvalidator.IsRelevant(reason, typeof(MusicAlbum)));
        Assert.False(CacheInvalidator.IsRelevant(reason, typeof(MusicArtist)));
    }

    [Fact]
    public void OtherTypesAndNullAreNot()
    {
        Assert.False(CacheInvalidator.IsRelevant(UserDataSaveReason.UpdateUserRating, typeof(Movie)));
        Assert.False(CacheInvalidator.IsRelevant(UserDataSaveReason.UpdateUserRating, null));
        Assert.False(CacheInvalidator.IsRelevantType(typeof(Folder)));
        Assert.False(CacheInvalidator.IsRelevantType(null));
        Assert.True(CacheInvalidator.IsRelevantType(typeof(MusicAlbum)));
    }
}
