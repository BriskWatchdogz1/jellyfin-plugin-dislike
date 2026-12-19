using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.Dislike.Configuration;
using Jellyfin.Plugin.Dislike.Filtering;
using Jellyfin.Plugin.Dislike.Services;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Dislike.Tests;

// Fake copies of the server's controllers: the filter looks at assembly, controller and action names.
public class ItemsController
{
}

public class InstantMixController
{
}

public class OtherController
{
}

public class QueryFilterTests
{
    private static readonly string _assembly = typeof(ItemsController).Assembly.GetName().Name!;

    private sealed class FakeStore : IDislikeStore
    {
        public List<Guid> Ids { get; set; } = [];

        /// <summary>Gets or sets a full snapshot; when null one is built from <see cref="Ids"/>.</summary>
        public DislikeSnapshot? Snapshot { get; set; }

        public bool Throws { get; set; }

        public int Calls { get; private set; }

        public Task<DislikeSnapshot> GetSnapshotAsync(Guid userId, CancellationToken cancellationToken)
        {
            Calls++;
            if (Throws)
            {
                throw new InvalidOperationException("db down");
            }

            return Task.FromResult(Snapshot ?? DislikeSnapshot.Empty("AlbumOrMainArtist", true) with { SongIds = Ids.ToList() });
        }
    }

    private sealed class FakeKinds : IItemKindLookup
    {
        public HashSet<Guid> Albums { get; } = [];

        public bool Throws { get; set; }

        public int Calls { get; private set; }

        public bool IsMusicAlbum(Guid itemId)
        {
            Calls++;
            if (Throws)
            {
                throw new InvalidOperationException("library down");
            }

            return Albums.Contains(itemId);
        }
    }

    private sealed class FakeAuth : IAuthorizationContext
    {
        public Guid UserId { get; set; } = Guid.NewGuid();

        public bool IsApiKey { get; set; }

        public string? Client { get; set; } = "Jellyfin Web";

        public Task<AuthorizationInfo> GetAuthorizationInfo(HttpContext requestContext) => Task.FromResult(Info());

        public Task<AuthorizationInfo> GetAuthorizationInfo(HttpRequest requestContext) => Task.FromResult(Info());

        private AuthorizationInfo Info() => new()
        {
            User = new Jellyfin.Database.Implementations.Entities.User("tester", "auth", "reset") { Id = UserId },
            IsApiKey = IsApiKey,
            Client = Client
        };
    }

    private static (DislikeQueryFilter Filter, FakeStore Store, FakeAuth Auth) Create(PluginConfiguration? config = null, string? assembly = null)
    {
        var (filter, store, auth, _) = CreateWithKinds(config, assembly);
        return (filter, store, auth);
    }

    private static (DislikeQueryFilter Filter, FakeStore Store, FakeAuth Auth, FakeKinds Kinds) CreateWithKinds(PluginConfiguration? config = null, string? assembly = null)
    {
        var store = new FakeStore();
        var auth = new FakeAuth();
        var kinds = new FakeKinds();
        config ??= new PluginConfiguration();
        return (new DislikeQueryFilter(store, kinds, auth, NullLogger<DislikeQueryFilter>.Instance, assembly ?? _assembly, () => config), store, auth, kinds);
    }

    private static Guid G(int n) => new(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private static DislikeSnapshot Containers(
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

    private static ActionExecutingContext Executing(Type controller, string controllerName, string actionName, Dictionary<string, object?> args, FakeItems? api = null)
    {
        var descriptor = new ControllerActionDescriptor
        {
            ControllerTypeInfo = controller.GetTypeInfo(),
            ControllerName = controllerName,
            ActionName = actionName,
            MethodInfo = api is null ? null! : typeof(FakeItems).GetMethod(nameof(FakeItems.GetItems))!
        };
        var actionContext = new ActionContext(new DefaultHttpContext(), new RouteData(), descriptor);
        return new ActionExecutingContext(actionContext, new List<IFilterMetadata>(), args, api ?? new object());
    }

    private static Dictionary<string, object?> RandomQuery() => new()
    {
        ["sortBy"] = new[] { ItemSortBy.Random },
        ["excludeItemIds"] = null,
        ["userId"] = null,
        ["limit"] = 10
    };

    /// <summary>The action method of the fake server: a library of songs 1..Songs, ordered or in a random draw.</summary>
    public sealed class FakeItems
    {
        public int Songs { get; set; } = 30;

        /// <summary>Gets or sets the number of the call (1-based) that throws; 0 never.</summary>
        public int ThrowOnCall { get; set; }

        public List<(int? Start, int? Limit, bool Total)> Calls { get; } = [];

        public async Task<ActionResult<QueryResult<BaseItemDto>>> GetItems(
            Guid? userId,
            Guid[]? excludeItemIds,
            int? startIndex,
            int? limit,
            ItemSortBy[]? sortBy,
            bool enableTotalRecordCount = true)
        {
            await Task.Yield();
            Calls.Add((startIndex, limit, enableTotalRecordCount));
            if (ThrowOnCall == Calls.Count)
            {
                throw new InvalidOperationException("server down");
            }

            var ids = Enumerable.Range(1, Songs).Select(G).Except(excludeItemIds ?? []).ToList();
            if (sortBy is not null && sortBy.Contains(ItemSortBy.Random))
            {
                var rng = new Random(Calls.Count);
                ids = ids.OrderBy(_ => rng.Next()).ToList();
            }

            var page = ids.Skip(startIndex ?? 0);
            if (limit is { } l)
            {
                page = page.Take(l);
            }

            return new QueryResult<BaseItemDto>(startIndex, ids.Count, page.Select(i => new BaseItemDto { Id = i }).ToArray());
        }
    }

    private static async Task<QueryResult<BaseItemDto>> RunItems(DislikeQueryFilter filter, ActionExecutingContext ctx)
    {
        var api = (FakeItems)ctx.Controller;
        ActionExecutedContext? executed = null;
        await filter.OnActionExecutionAsync(ctx, async () =>
        {
            var answer = await api.GetItems(
                ctx.ActionArguments["userId"] as Guid?,
                ctx.ActionArguments["excludeItemIds"] as Guid[],
                (ctx.ActionArguments.TryGetValue("startIndex", out var st) ? st : null) as int?,
                ctx.ActionArguments["limit"] as int?,
                ctx.ActionArguments["sortBy"] as ItemSortBy[],
                (ctx.ActionArguments.TryGetValue("enableTotalRecordCount", out var et) ? et : null) as bool? ?? true);
            executed = new ActionExecutedContext(ctx, new List<IFilterMetadata>(), ctx.Controller) { Result = new ObjectResult(answer.Value) };
            return executed;
        });
        return (QueryResult<BaseItemDto>)((ObjectResult)executed!.Result!).Value!;
    }

    private static IEnumerable<int> Numbers(QueryResult<BaseItemDto> result) => result.Items.Select(i => BitConverter.ToInt32(i.Id.ToByteArray(), 0));

    private static PluginConfiguration NoMargin() => new() { FetchMarginPercent = 0, FetchMarginMinimum = 0 };

    private static ActionExecutionDelegate Next(ActionExecutingContext ctx, Action<ActionExecutedContext>? configure = null, Action? onCall = null)
    {
        return () =>
        {
            onCall?.Invoke();
            var executed = new ActionExecutedContext(ctx, new List<IFilterMetadata>(), new object());
            configure?.Invoke(executed);
            return Task.FromResult(executed);
        };
    }

    private static async Task<int> Run(DislikeQueryFilter filter, ActionExecutingContext ctx, Action<ActionExecutedContext>? configure = null)
    {
        var calls = 0;
        await filter.OnActionExecutionAsync(ctx, Next(ctx, configure, () => calls++));
        return calls;
    }

    [Theory]
    [InlineData("GetItems")]
    [InlineData("GetItemsByUserIdLegacy")]
    public async Task ItemQueryIsFilteredAfterTheActionAndExcludeItemIdsIsNotTouched(string action)
    {
        var (filter, store, _) = Create();
        var existing = new[] { G(99) };
        store.Snapshot = Containers(songs: Enumerable.Range(1, 20).ToArray()) with { LibrarySongCount = 30 };
        var args = RandomQuery();
        args["excludeItemIds"] = existing;
        var api = new FakeItems();
        var ctx = Executing(typeof(ItemsController), "Items", action, args, api);
        var result = await RunItems(filter, ctx);
        Assert.Same(existing, ctx.ActionArguments["excludeItemIds"]);
        Assert.Equal(10, result.Items.Count);
        Assert.All(Numbers(result), n => Assert.InRange(n, 21, 30));
        Assert.True(api.Calls[0].Limit > 10);
        Assert.Single(api.Calls);
    }

    [Fact]
    public async Task ExplicitUserIdArgumentWins()
    {
        var (filter, store, _) = Create();
        store.Ids = [Guid.NewGuid()];
        var args = RandomQuery();
        args["userId"] = Guid.NewGuid();
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args);
        await Run(filter, ctx);
        Assert.Equal(1, store.Calls);
        Assert.NotEqual(10, ctx.ActionArguments["limit"]);
    }

    [Fact]
    public async Task OtherControllersAssembliesAndActionsAreUntouched()
    {
        var (filter, store, _) = Create();
        store.Ids = [Guid.NewGuid()];
        foreach (var ctx in new[]
        {
            Executing(typeof(OtherController), "Other", "GetItems", RandomQuery()),
            Executing(typeof(ItemsController), "Items", "GetItem", RandomQuery()),
            Executing(typeof(ItemsController), "Items", "GetResumeItems", RandomQuery()),
        })
        {
            Assert.Equal(1, await Run(filter, ctx));
            Assert.Equal(10, ctx.ActionArguments["limit"]);
        }

        var (otherAssembly, otherStore, _) = Create(assembly: "Some.Other.Assembly");
        otherStore.Ids = [Guid.NewGuid()];
        var items = Executing(typeof(ItemsController), "Items", "GetItems", RandomQuery());
        Assert.Equal(1, await Run(otherAssembly, items));
        Assert.Equal(10, items.ActionArguments["limit"]);
        Assert.Equal(0, otherStore.Calls);
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task NoUserMeansNoFiltering()
    {
        var (filter, store, auth) = Create();
        store.Ids = [Guid.NewGuid()];
        auth.IsApiKey = true;
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", RandomQuery());
        Assert.Equal(1, await Run(filter, ctx));
        Assert.Equal(10, ctx.ActionArguments["limit"]);
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task EmptyDislikeListLeavesTheArgumentAlone()
    {
        var (filter, _, _) = Create();
        var existing = new[] { Guid.NewGuid() };
        var args = RandomQuery();
        args["excludeItemIds"] = existing;
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args);
        await Run(filter, ctx);
        Assert.Same(existing, ctx.ActionArguments["excludeItemIds"]);
        Assert.Equal(10, ctx.ActionArguments["limit"]);
    }

    [Fact]
    public async Task DisplayQueryDoesNotEvenReadTheStore()
    {
        var (filter, store, _) = Create();
        var args = new Dictionary<string, object?> { ["sortBy"] = new[] { ItemSortBy.SortName }, ["excludeItemIds"] = null };
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args);
        await Run(filter, ctx);
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task StoreFailureStillRunsTheActionOnce()
    {
        var (filter, store, _) = Create();
        store.Throws = true;
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", RandomQuery());
        Assert.Equal(1, await Run(filter, ctx));
        Assert.Equal(10, ctx.ActionArguments["limit"]);
    }

    private static QueryResult<BaseItemDto> Mix(params Guid[] ids) =>
        new() { Items = ids.Select(i => new BaseItemDto { Id = i }).ToList(), TotalRecordCount = ids.Length };

    [Fact]
    public async Task InstantMixClearsTheLimitAndFiltersTheResult()
    {
        var (filter, store, _) = Create();
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        store.Ids = [b];
        var args = new Dictionary<string, object?> { ["limit"] = 2, ["itemId"] = Guid.NewGuid(), ["userId"] = null };
        var ctx = Executing(typeof(InstantMixController), "InstantMix", "GetInstantMixFromItem", args);
        var result = Mix(a, b, c);
        object? limitSeenByAction = 99;
        await filter.OnActionExecutionAsync(ctx, () =>
        {
            limitSeenByAction = ctx.ActionArguments["limit"];
            var executed = new ActionExecutedContext(ctx, new List<IFilterMetadata>(), new object()) { Result = new OkObjectResult(result) };
            return Task.FromResult(executed);
        });
        Assert.Null(limitSeenByAction);
        Assert.Equal([a, c], result.Items.Select(i => i.Id));
        Assert.Equal(2, result.TotalRecordCount);
    }

    [Fact]
    public async Task InstantMixSwitchedOffIsUntouched()
    {
        var (filter, store, _) = Create(new PluginConfiguration { FilterInstantMix = false });
        var a = Guid.NewGuid();
        store.Ids = [a];
        var args = new Dictionary<string, object?> { ["limit"] = 5 };
        var ctx = Executing(typeof(InstantMixController), "InstantMix", "GetInstantMixFromItem", args);
        var result = Mix(a);
        await filter.OnActionExecutionAsync(ctx, () => Task.FromResult(new ActionExecutedContext(ctx, new List<IFilterMetadata>(), new object()) { Result = new OkObjectResult(result) }));
        Assert.Equal(5, ctx.ActionArguments["limit"]);
        Assert.Single(result.Items);
    }

    [Fact]
    public async Task InstantMixResultOfAnotherTypeIsLeftAlone()
    {
        var (filter, store, _) = Create();
        store.Ids = [Guid.NewGuid()];
        var ctx = Executing(typeof(InstantMixController), "InstantMix", "GetInstantMixFromItem", new Dictionary<string, object?> { ["limit"] = 5 });
        var other = new List<int> { 1, 2 };
        await filter.OnActionExecutionAsync(ctx, () => Task.FromResult(new ActionExecutedContext(ctx, new List<IFilterMetadata>(), new object()) { Result = new OkObjectResult(other) }));
        Assert.Equal(2, other.Count);
    }

    [Fact]
    public async Task InstantMixStoreFailureReturnsTheResultWithTheLimitApplied()
    {
        var (filter, store, _) = Create();
        store.Throws = true;
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        var ctx = Executing(typeof(InstantMixController), "InstantMix", "GetInstantMixFromItem", new Dictionary<string, object?> { ["limit"] = 3 });
        var result = Mix(ids);
        await filter.OnActionExecutionAsync(ctx, () => Task.FromResult(new ActionExecutedContext(ctx, new List<IFilterMetadata>(), new object()) { Result = new OkObjectResult(result) }));
        Assert.Equal(ids.Take(3), result.Items.Select(i => i.Id));
    }

    private static async Task<List<int>> Removed(DislikeQueryFilter filter, Dictionary<string, object?> args)
    {
        args["limit"] = 100;
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args, new FakeItems());
        var result = await RunItems(filter, ctx);
        return Enumerable.Range(1, 30).Except(Numbers(result)).ToList();
    }

    [Fact]
    public async Task AlbumAndArtistSongsAreRemoved()
    {
        var (filter, store, _) = Create();
        store.Snapshot = Containers(songs: [1], albums: new() { [100] = [2, 3] }, artists: new() { [200] = [3, 4] }, protectedIds: [4]);
        Assert.Equal([1, 2, 3], await Removed(filter, RandomQuery()));
    }

    [Fact]
    public async Task ParentIdThatIsAMusicAlbumKeepsOnlySongDislikes()
    {
        var (filter, store, _, kinds) = CreateWithKinds();
        store.Snapshot = Containers(songs: [1], albums: new() { [100] = [2, 3] });
        kinds.Albums.Add(G(100));
        var args = RandomQuery();
        args["parentId"] = G(100);
        Assert.Equal([1], await Removed(filter, args));
    }

    [Fact]
    public async Task ParentIdThatIsNotAnAlbumAppliesEverything()
    {
        var (filter, store, _, _) = CreateWithKinds();
        store.Snapshot = Containers(songs: [1], albums: new() { [100] = [2] });
        var args = RandomQuery();
        args["parentId"] = G(500);
        Assert.Equal([1, 2], await Removed(filter, args));
    }

    [Fact]
    public async Task AlbumIdsArgumentCountsAsExplicitAlbum()
    {
        var (filter, store, _, kinds) = CreateWithKinds();
        store.Snapshot = Containers(albums: new() { [100] = [2] });
        kinds.Albums.Add(G(100));
        var args = RandomQuery();
        args["albumIds"] = new[] { G(100) };
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args);
        await Run(filter, ctx);
        Assert.Equal(10, ctx.ActionArguments["limit"]);
    }

    [Fact]
    public async Task KindLookupIsNotCalledWithoutContainers()
    {
        var (filter, store, _, kinds) = CreateWithKinds();
        store.Ids = [G(1)];
        var args = RandomQuery();
        args["parentId"] = G(100);
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args);
        await Run(filter, ctx);
        Assert.Equal(0, kinds.Calls);
    }

    [Fact]
    public async Task ArtistIdsNamingADislikedArtistKeepItsSongs()
    {
        var (filter, store, _) = Create();
        store.Snapshot = Containers(
            albums: new() { [100] = [5] },
            artists: new() { [200] = [2, 3], [201] = [6] },
            twins: new() { [202] = 200 });
        foreach (var named in new[] { G(200), G(202) })
        {
            var args = RandomQuery();
            args["artistIds"] = new[] { named };
            Assert.Equal([5, 6], await Removed(filter, args));
        }
    }

    [Fact]
    public async Task ExplicitPlaySwitchedOffAppliesEverythingWithoutLookup()
    {
        var (filter, store, _, kinds) = CreateWithKinds(new PluginConfiguration { ExplicitPlayIgnoresAlbumArtistDislike = false });
        store.Snapshot = Containers(albums: new() { [100] = [2] }, artists: new() { [200] = [3] });
        kinds.Albums.Add(G(100));
        var args = RandomQuery();
        args["parentId"] = G(100);
        args["artistIds"] = new[] { G(200) };
        Assert.Equal([2, 3], await Removed(filter, args));
        Assert.Equal(0, kinds.Calls);
    }

    [Fact]
    public async Task KindLookupFailureRunsTheActionOnceUnfiltered()
    {
        var (filter, store, _, kinds) = CreateWithKinds();
        store.Snapshot = Containers(albums: new() { [100] = [2] });
        kinds.Throws = true;
        var args = RandomQuery();
        args["parentId"] = G(100);
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args);
        Assert.Equal(1, await Run(filter, ctx));
        Assert.Equal(10, ctx.ActionArguments["limit"]);
    }

    [Fact]
    public async Task ThousandsOfExcludedSongsAreNotCutAndNeverReachTheDatabase()
    {
        var (filter, store, _) = Create();
        store.Snapshot = Containers(songs: Enumerable.Range(1, 40_000).ToArray()) with { LibrarySongCount = 40_010 };
        var args = RandomQuery();
        var api = new FakeItems { Songs = 40_010 };
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args, api);
        var result = await RunItems(filter, ctx);
        Assert.Null(ctx.ActionArguments["excludeItemIds"]);
        Assert.All(Numbers(result), n => Assert.True(n > 40_000));
    }

    [Fact]
    public async Task RandomQueryFetchesFurtherRoundsUntilTheLimitIsFull()
    {
        // The snapshot claims a big library, so the first estimate is too small and a further round is needed.
        var (filter, store, _) = Create(NoMargin());
        store.Snapshot = Containers(songs: Enumerable.Range(1, 20).ToArray()) with { LibrarySongCount = 1000 };
        var args = RandomQuery();
        args["limit"] = 5;
        var api = new FakeItems();
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args, api);
        var result = await RunItems(filter, ctx);
        Assert.Equal(5, result.Items.Count);
        Assert.Equal(5, Numbers(result).Distinct().Count());
        Assert.All(Numbers(result), n => Assert.InRange(n, 21, 30));
        Assert.True(api.Calls.Count > 1);
        Assert.All(api.Calls.Skip(1), c => Assert.False(c.Total));
        Assert.All(api.Calls.Skip(1), c => Assert.Equal(0, c.Start ?? 0));
    }

    [Fact]
    public async Task OrderedQueryContinuesTheList()
    {
        var (filter, store, _) = Create(NoMargin());
        store.Snapshot = Containers(songs: Enumerable.Range(1, 20).ToArray()) with { LibrarySongCount = 1000 };
        var args = RandomQuery();
        args["sortBy"] = new[] { ItemSortBy.SortName };
        args["limit"] = 5;
        args["startIndex"] = null;
        var api = new FakeItems();
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args, api);
        // SortName is not a filtered query; use the queue signature instead.
        args["fields"] = new[] { ItemFields.MediaSources };
        args["enableTotalRecordCount"] = false;
        var result = await RunItems(filter, ctx);
        Assert.Equal([21, 22, 23, 24, 25], Numbers(result));
        Assert.True(api.Calls.Count > 1);
        Assert.Equal(api.Calls[0].Limit, api.Calls[1].Start);
    }

    [Fact]
    public async Task ExhaustedScopeReturnsWhatIsLeftWithAnExactTotal()
    {
        var (filter, store, _) = Create(NoMargin());
        store.Snapshot = Containers(songs: Enumerable.Range(1, 28).ToArray()) with { LibrarySongCount = 30 };
        var args = RandomQuery();
        args["sortBy"] = new[] { ItemSortBy.SortName };
        args["fields"] = new[] { ItemFields.MediaSources };
        args["enableTotalRecordCount"] = false;
        args["limit"] = 5;
        var api = new FakeItems();
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args, api);
        var result = await RunItems(filter, ctx);
        Assert.Equal([29, 30], Numbers(result));
    }

    [Fact]
    public async Task ErrorInAFurtherRoundReturnsWhatWasKept()
    {
        var (filter, store, _) = Create(NoMargin());
        store.Snapshot = Containers(songs: Enumerable.Range(1, 25).ToArray()) with { LibrarySongCount = 1000 };
        var args = RandomQuery();
        args["limit"] = 5;
        var api = new FakeItems { ThrowOnCall = 2 };
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args, api);
        var result = await RunItems(filter, ctx);
        Assert.All(Numbers(result), n => Assert.InRange(n, 26, 30));
        Assert.True(result.Items.Count <= 5);
    }

    [Fact]
    public async Task VideoQueryIsLeftUntouched()
    {
        var (filter, store, _) = Create();
        store.Ids = [G(1)];
        var args = RandomQuery();
        args["includeItemTypes"] = new[] { Jellyfin.Data.Enums.BaseItemKind.Movie };
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args);
        Assert.Equal(1, await Run(filter, ctx));
        Assert.Equal(10, ctx.ActionArguments["limit"]);
    }

    [Fact]
    public async Task QueryWithoutALimitRunsOnce()
    {
        var (filter, store, _) = Create();
        store.Ids = Enumerable.Range(1, 5).Select(G).ToList();
        var args = RandomQuery();
        args["limit"] = null;
        var api = new FakeItems();
        var ctx = Executing(typeof(ItemsController), "Items", "GetItems", args, api);
        var result = await RunItems(filter, ctx);
        Assert.Single(api.Calls);
        Assert.Equal(25, result.Items.Count);
    }

    [Fact]
    public async Task InstantMixHasNoUpperBound()
    {
        var (filter, store, _) = Create();
        store.Snapshot = Containers(songs: Enumerable.Range(1, 40_000).ToArray());
        var args = new Dictionary<string, object?> { ["limit"] = 10, ["itemId"] = G(50_000), ["userId"] = null };
        var ctx = Executing(typeof(InstantMixController), "InstantMix", "GetInstantMixFromItem", args);
        var result = Mix(G(39_999), G(40_000), G(40_001));
        await filter.OnActionExecutionAsync(ctx, () => Task.FromResult(new ActionExecutedContext(ctx, new List<IFilterMetadata>(), new object()) { Result = new OkObjectResult(result) }));
        Assert.Equal([G(40_001)], result.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task InstantMixRemovesContainerSongsAndKeepsASongSeed()
    {
        var (filter, store, _) = Create();
        store.Snapshot = Containers(songs: [9], albums: new() { [100] = [2] }, artists: new() { [200] = [3] }, protectedIds: [3]);
        var args = new Dictionary<string, object?> { ["limit"] = 10, ["itemId"] = G(2), ["userId"] = null };
        var ctx = Executing(typeof(InstantMixController), "InstantMix", "GetInstantMixFromItem", args);
        var result = Mix(G(2), G(1), G(3), G(9), G(4));
        await filter.OnActionExecutionAsync(ctx, () => Task.FromResult(new ActionExecutedContext(ctx, new List<IFilterMetadata>(), new object()) { Result = new OkObjectResult(result) }));
        Assert.Equal([G(2), G(1), G(3), G(4)], result.Items.Select(i => i.Id));
    }
}
