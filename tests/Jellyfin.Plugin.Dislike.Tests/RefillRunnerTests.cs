using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Plugin.Dislike.Configuration;
using Jellyfin.Plugin.Dislike.Filtering;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Xunit;

namespace Jellyfin.Plugin.Dislike.Tests;

public class RefillRunnerTests
{
    private static readonly RefillSettings _plain = new(0, 0, 4, 0.9);

    private static Guid G(int n) => new(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private static QueryResult<BaseItemDto> Page(int total, params int[] ids) =>
        new(0, total, ids.Select(i => new BaseItemDto { Id = G(i) }).ToArray());

    private static ISet<Guid> Ex(params int[] ids) => ids.Select(G).ToHashSet();

    [Fact]
    public void FirstLimitUsesMarginAndShare()
    {
        Assert.Equal(110 + 10, RefillRunner.FirstLimit(100, 0, 1000, new RefillSettings(10, 10, 4, 0.9)));
        Assert.Equal(200, RefillRunner.FirstLimit(100, 500, 1000, _plain));
        Assert.Equal(1000, RefillRunner.FirstLimit(100, 999, 1000, _plain));
        Assert.Equal(100, RefillRunner.FirstLimit(100, 50, 0, _plain));
    }

    [Fact]
    public void NextLimitUsesObservedShareOrDoubles()
    {
        Assert.Equal(40, RefillRunner.NextLimit(10, 40, 10, 40, _plain));
        Assert.Equal(80, RefillRunner.NextLimit(10, 40, 0, 40, _plain));
    }

    [Fact]
    public void SettingsAreClamped()
    {
        var s = RefillSettings.From(new PluginConfiguration { FetchMarginPercent = -5, FetchMarginMinimum = 99999, MaxFetchRounds = 0, MaxExpectedExcludedShare = 5 });
        Assert.Equal(new RefillSettings(0, 10000, 1, 0.99), s);
        Assert.Equal(new RefillSettings(10, 10, 4, 0.9), RefillSettings.From(new PluginConfiguration()));
    }

    [Fact]
    public async Task EnoughInTheFirstRoundNeedsNoMore()
    {
        var o = await RunAsync(Page(100, 1, 2, 3, 4, 5, 6), 6, 3, 0, true, false, Ex(1, 2), (_, _) => throw new InvalidOperationException());
        Assert.Equal([3, 4, 5], o.Items.Select(i => (int)i.Id.ToByteArray()[0]));
        Assert.Equal(1, o.Rounds);
        Assert.Equal(98, o.Total);
    }

    [Fact]
    public async Task OrderedFurtherRoundContinuesAfterWhatWasFetched()
    {
        var starts = new List<int>();
        var o = await RunAsync(Page(100, 1, 2, 3, 4), 4, 3, 5, false, false, Ex(1, 2, 3), (start, limit) =>
        {
            starts.Add(start);
            return Task.FromResult<QueryResult<BaseItemDto>?>(Page(100, 5, 6, 7, 8));
        });
        Assert.Equal([9], starts);
        Assert.Equal(3, o.Items.Count);
        Assert.Null(o.Total);
    }

    [Fact]
    public async Task RandomFurtherRoundKeepsTheStartIndexAndDropsDuplicates()
    {
        var starts = new List<int>();
        var o = await RunAsync(Page(100, 1, 2, 3), 3, 3, 0, false, true, Ex(1), (start, limit) =>
        {
            starts.Add(start);
            return Task.FromResult<QueryResult<BaseItemDto>?>(Page(100, 3, 2, 9, 10, 11, 12));
        });
        Assert.Equal([0], starts);
        Assert.Equal([2, 3, 9], o.Items.Select(i => (int)i.Id.ToByteArray()[0]));
    }

    [Fact]
    public async Task ExhaustedOrderedScopeGivesAnExactTotal()
    {
        var o = await RunAsync(Page(50, 1, 2, 3), 10, 5, 0, true, false, Ex(1), (_, _) => throw new InvalidOperationException());
        Assert.Equal(2, o.Items.Count);
        Assert.Equal(2, o.Total);
        Assert.Equal(1, o.Rounds);
    }

    [Fact]
    public async Task NoLimitRunsOnceAndKeepsEverything()
    {
        var o = await RunAsync(Page(5, 1, 2, 3, 4, 5), null, null, 0, true, false, Ex(2), (_, _) => throw new InvalidOperationException());
        Assert.Equal(4, o.Items.Count);
        Assert.Equal(4, o.Total);
    }

    [Fact]
    public async Task RoundsAreCappedAndAFailingRoundStops()
    {
        var calls = 0;
        var o = await RunAsync(Page(1000, 1, 2), 2, 5, 0, true, false, Enumerable.Range(1, 1000).Select(G).ToHashSet(), (start, limit) =>
        {
            calls++;
            return Task.FromResult<QueryResult<BaseItemDto>?>(Page(1000, Enumerable.Range(100 * calls, limit).ToArray()));
        });
        Assert.Equal(3, calls);
        Assert.Equal(4, o.Rounds);
        Assert.Empty(o.Items);

        var failed = await RunAsync(Page(1000, 1, 2, 3), 3, 5, 0, true, false, Ex(1, 2), (_, _) => throw new InvalidOperationException("down"));
        Assert.Single(failed.Items);
        Assert.Equal(2, failed.Rounds);
        Assert.NotNull(failed.Total);
    }

    [Fact]
    public async Task NullFromAFurtherRoundStops()
    {
        var o = await RunAsync(Page(100, 1, 2), 2, 5, 0, true, true, Ex(1), (_, _) => Task.FromResult<QueryResult<BaseItemDto>?>(null));
        Assert.Single(o.Items);
        Assert.True(o.Total >= 1);
    }

    [Fact]
    public async Task RandomTotalIsTheServerTotalMinusRemovedAndNeverBelowTheReturnedItems()
    {
        var o = await RunAsync(Page(10, 1, 2, 3, 4, 5), 5, 3, 0, true, true, Ex(1, 2), (_, _) => throw new InvalidOperationException());
        Assert.Equal(8, o.Total);
        var low = await RunAsync(Page(3, 1, 2, 3, 4, 5), 5, 3, 0, true, true, Ex(1), (_, _) => throw new InvalidOperationException());
        Assert.Equal(3, low.Total);
    }

    private static Task<RefillOutcome> RunAsync(QueryResult<BaseItemDto> first, int? asked, int? limit, int start, bool total, bool random, ISet<Guid> ex, RefillFetch fetch) =>
        RefillRunner.RunAsync(first, asked, limit, start, total, random, ex, _plain, fetch);
}
