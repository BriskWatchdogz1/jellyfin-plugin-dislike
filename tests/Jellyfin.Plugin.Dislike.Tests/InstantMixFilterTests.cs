using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Dislike.Filtering;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Xunit;

namespace Jellyfin.Plugin.Dislike.Tests;

public class InstantMixFilterTests
{
    private static QueryResult<BaseItemDto> Result(params Guid[] ids) =>
        new() { Items = ids.Select(i => new BaseItemDto { Id = i }).ToList(), TotalRecordCount = ids.Length };

    private static Guid[] Ids(QueryResult<BaseItemDto> r) => r.Items.Select(i => i.Id).ToArray();

    [Fact]
    public void RemovesDislikedAndSetsTotal()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        var result = Result(a, b, c);
        InstantMixFilter.Apply(result, new HashSet<Guid> { b }, null, null);
        Assert.Equal([a, c], Ids(result));
        Assert.Equal(2, result.TotalRecordCount);
    }

    [Fact]
    public void KeepsADislikedSeedAtTheFront()
    {
        Guid seed = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        var result = Result(seed, b, c);
        InstantMixFilter.Apply(result, new HashSet<Guid> { seed, b }, seed, null);
        Assert.Equal([seed, c], Ids(result));
    }

    [Fact]
    public void RemovesADislikedFirstEntryThatIsNotTheSeed()
    {
        Guid x = Guid.NewGuid(), b = Guid.NewGuid();
        var result = Result(x, b);
        InstantMixFilter.Apply(result, new HashSet<Guid> { x }, Guid.NewGuid(), null);
        Assert.Equal([b], Ids(result));
    }

    [Fact]
    public void SeedIsOnlyKeptAtTheFirstPosition()
    {
        Guid a = Guid.NewGuid(), seed = Guid.NewGuid();
        var result = Result(a, seed);
        InstantMixFilter.Apply(result, new HashSet<Guid> { seed }, seed, null);
        Assert.Equal([a], Ids(result));
    }

    [Fact]
    public void LimitIsAppliedAfterFiltering()
    {
        var ids = Enumerable.Range(0, 10).Select(_ => Guid.NewGuid()).ToArray();
        var result = Result(ids);
        InstantMixFilter.Apply(result, new HashSet<Guid>(ids.Take(5)), null, 3);
        Assert.Equal(ids.Skip(5).Take(3), Ids(result));
        Assert.Equal(3, result.TotalRecordCount);
    }

    [Fact]
    public void EmptyAndNullItemListsAreHandled()
    {
        var empty = Result();
        InstantMixFilter.Apply(empty, new HashSet<Guid>(), null, 5);
        Assert.Empty(empty.Items);
        Assert.Equal(0, empty.TotalRecordCount);

        var nothing = new QueryResult<BaseItemDto> { Items = null! };
        InstantMixFilter.Apply(nothing, new HashSet<Guid>(), null, null);
        Assert.Empty(nothing.Items);
    }
}
