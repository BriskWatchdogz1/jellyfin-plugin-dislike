using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Dislike.Filtering;
using Jellyfin.Plugin.Dislike.Services;
using Xunit;

namespace Jellyfin.Plugin.Dislike.Tests;

public class ExclusionCalculatorTests
{
    private static Guid G(int n) => new(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private static DislikeSnapshot Snap(
        int[]? songs = null,
        Dictionary<int, int[]>? albums = null,
        Dictionary<int, int[]>? artists = null,
        Dictionary<int, int>? twins = null,
        int[]? protectedIds = null)
    {
        return new DislikeSnapshot(
            (songs ?? []).Select(G).ToList(),
            (albums ?? []).ToDictionary(p => G(p.Key), p => (IReadOnlyCollection<Guid>)p.Value.Select(G).ToList()),
            (artists ?? []).ToDictionary(p => G(p.Key), p => (IReadOnlyCollection<Guid>)p.Value.Select(G).ToList()),
            (twins ?? []).ToDictionary(p => G(p.Key), p => G(p.Value)),
            (protectedIds ?? []).Select(G).ToHashSet(),
            "AlbumOrMainArtist",
            true);
    }


    private static List<Guid> Expect(params int[] n) => n.Select(G).ToList();

    [Fact]
    public void EmptySnapshotExcludesNothing()
    {
        var r = ExclusionCalculator.Excluded(DislikeSnapshot.Empty("AnyArtist", true), ExplicitContainers.None);
        Assert.Empty(r.Ids);
    }

    [Fact]
    public void SongsOnly()
    {
        var r = ExclusionCalculator.Excluded(Snap(songs: [1, 2]), ExplicitContainers.None);
        Assert.Equal(Expect(1, 2), r.Ids);
    }

    [Fact]
    public void AlbumSongsAreAdded()
    {
        var r = ExclusionCalculator.Excluded(Snap(songs: [1], albums: new() { [100] = [2, 3] }), ExplicitContainers.None);
        Assert.Equal(Expect(1, 2, 3), r.Ids);
    }

    [Fact]
    public void ProtectedSongIsLeftOutOfContainers()
    {
        var r = ExclusionCalculator.Excluded(
            Snap(albums: new() { [100] = [2, 3] }, artists: new() { [200] = [3, 4] }, protectedIds: [3]),
            ExplicitContainers.None);
        Assert.Equal(Expect(2, 4), r.Ids);
    }

    [Fact]
    public void SongDislikeBeatsProtection()
    {
        var r = ExclusionCalculator.Excluded(Snap(songs: [3], albums: new() { [100] = [3] }, protectedIds: [3]), ExplicitContainers.None);
        Assert.Equal(Expect(3), r.Ids);
    }

    [Fact]
    public void ExplicitAlbumKeepsOnlySongDislikes()
    {
        var r = ExclusionCalculator.Excluded(
            Snap(songs: [1], albums: new() { [100] = [2, 3] }, artists: new() { [200] = [4] }),
            new ExplicitContainers(true, []));
        Assert.Equal(Expect(1), r.Ids);
    }

    [Fact]
    public void ExplicitArtistByRatedIdAndByTwinId()
    {
        var snap = Snap(
            albums: new() { [100] = [5] },
            artists: new() { [200] = [2, 3], [201] = [6] },
            twins: new() { [202] = 200 });
        var byRated = ExclusionCalculator.Excluded(snap, new ExplicitContainers(false, [G(200)]));
        var byTwin = ExclusionCalculator.Excluded(snap, new ExplicitContainers(false, [G(202)]));
        Assert.Equal(Expect(5, 6), byRated.Ids);
        Assert.Equal(Expect(5, 6), byTwin.Ids);
    }

    [Fact]
    public void NoneAppliesEverything()
    {
        var r = ExclusionCalculator.Excluded(Snap(albums: new() { [100] = [5] }, artists: new() { [200] = [2, 3] }), ExplicitContainers.None);
        Assert.Equal(Expect(5, 2, 3), r.Ids);
    }

    [Fact]
    public void NoDuplicatesAcrossContainers()
    {
        var r = ExclusionCalculator.Excluded(
            Snap(songs: [1], albums: new() { [100] = [1, 2] }, artists: new() { [200] = [2, 3] }),
            ExplicitContainers.None);
        Assert.Equal(Expect(1, 2, 3), r.Ids);
    }

    [Fact]
    public void OrderIsSongsThenAlbumsThenArtists()
    {
        var r = ExclusionCalculator.Excluded(
            Snap(songs: [9], albums: new() { [100] = [8] }, artists: new() { [200] = [7] }),
            ExplicitContainers.None);
        Assert.Equal(Expect(9, 8, 7), r.Ids);
    }

    [Fact]
    public void NoUpperBound()
    {
        var songs = Enumerable.Range(1, 40_000).ToArray();
        var r = ExclusionCalculator.Excluded(
            Snap(songs: songs, albums: new() { [100] = [50_001, 50_002] }, artists: new() { [200] = [50_003] }),
            ExplicitContainers.None);
        Assert.Equal(40_003, r.Ids.Count);
    }
}
