using System;
using Jellyfin.Plugin.Dislike.Services;
using Xunit;

namespace Jellyfin.Plugin.Dislike.Tests;

public class SnapshotCacheTests
{
    private static readonly TimeSpan _age = TimeSpan.FromSeconds(300);
    private readonly Guid _alice = Guid.NewGuid();
    private readonly Guid _bob = Guid.NewGuid();
    private DateTime _time = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

    private SnapshotCache Create() => new(() => _time);

    private static DislikeSnapshot Snap(string scope = "AnyArtist", bool containers = true) => DislikeSnapshot.Empty(scope, containers);

    [Fact]
    public void HitWithinAgeMissAfter()
    {
        var cache = Create();
        cache.Store(_alice, Snap(), cache.Generation);
        _time = _time.AddSeconds(299);
        Assert.True(cache.TryGet(_alice, _age, "AnyArtist", true, out _));
        _time = _time.AddSeconds(2);
        Assert.False(cache.TryGet(_alice, _age, "AnyArtist", true, out _));
    }

    [Fact]
    public void AgeZeroNeverHits()
    {
        var cache = Create();
        cache.Store(_alice, Snap(), cache.Generation);
        Assert.False(cache.TryGet(_alice, TimeSpan.Zero, "AnyArtist", true, out _));
    }

    [Fact]
    public void InvalidateUserRemovesOneUserOnly()
    {
        var cache = Create();
        cache.Store(_alice, Snap(), cache.Generation);
        cache.Store(_bob, Snap(), cache.Generation);
        cache.InvalidateUser(_alice);
        Assert.False(cache.TryGet(_alice, _age, "AnyArtist", true, out _));
        Assert.True(cache.TryGet(_bob, _age, "AnyArtist", true, out _));
    }

    [Fact]
    public void InvalidateAllRemovesEveryone()
    {
        var cache = Create();
        cache.Store(_alice, Snap(), cache.Generation);
        cache.Store(_bob, Snap(), cache.Generation);
        cache.InvalidateAll();
        Assert.False(cache.TryGet(_alice, _age, "AnyArtist", true, out _));
        Assert.False(cache.TryGet(_bob, _age, "AnyArtist", true, out _));
    }

    [Fact]
    public void StoreWithOldGenerationIsIgnored()
    {
        var cache = Create();
        var started = cache.Generation;
        cache.InvalidateUser(_alice);
        cache.Store(_alice, Snap(), started);
        Assert.False(cache.TryGet(_alice, _age, "AnyArtist", true, out _));
        cache.Store(_alice, Snap(), cache.Generation);
        Assert.True(cache.TryGet(_alice, _age, "AnyArtist", true, out _));
    }

    [Fact]
    public void OtherScopeOrContainerSwitchMisses()
    {
        var cache = Create();
        cache.Store(_alice, Snap("AnyArtist", true), cache.Generation);
        Assert.False(cache.TryGet(_alice, _age, "AlbumArtist", true, out _));
        Assert.False(cache.TryGet(_alice, _age, "AnyArtist", false, out _));
        Assert.True(cache.TryGet(_alice, _age, "AnyArtist", true, out _));
    }
}
