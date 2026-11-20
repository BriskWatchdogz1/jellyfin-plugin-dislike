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

        public bool Throws { get; set; }

        public int Calls { get; private set; }

        public Task<IReadOnlyList<Guid>> GetDislikedItemIdsAsync(Guid userId, int max, CancellationToken cancellationToken)
        {
            Calls++;
            if (Throws)
            {
                throw new InvalidOperationException("db down");
            }

            return Task.FromResult<IReadOnlyList<Guid>>(Ids.Take(max).ToList());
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
        var store = new FakeStore();
        var auth = new FakeAuth();
        config ??= new PluginConfiguration();
        return (new DislikeQueryFilter(store, auth, NullLogger<DislikeQueryFilter>.Instance, assembly ?? _assembly, () => config), store, auth);
    }

    private static ActionExecutingContext Executing(Type controller, string controllerName, string actionName, Dictionary<string, object?> args)
    {
        var descriptor = new ControllerActionDescriptor
        {
            ControllerTypeInfo = controller.GetTypeInfo(),
            ControllerName = controllerName,
            ActionName = actionName
        };
        var actionContext = new ActionContext(new DefaultHttpContext(), new RouteData(), descriptor);
        return new ActionExecutingContext(actionContext, new List<IFilterMetadata>(), args, new object());
    }

    private static Dictionary<string, object?> RandomQuery() => new()
    {
        ["sortBy"] = new[] { ItemSortBy.Random },
        ["excludeItemIds"] = null,
        ["userId"] = null
    };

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
    public async Task ItemQueryGetsTheDislikedIdsMergedIntoExcludeItemIds(string action)
    {
        var (filter, store, _) = Create();
        var existing = Guid.NewGuid();
        var disliked = Guid.NewGuid();
        store.Ids = [disliked];
        var args = RandomQuery();
        args["excludeItemIds"] = new[] { existing };
        var ctx = Executing(typeof(ItemsController), "Items", action, args);
        Assert.Equal(1, await Run(filter, ctx));
        Assert.Equal([existing, disliked], (Guid[])ctx.ActionArguments["excludeItemIds"]!);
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
        Assert.NotNull(ctx.ActionArguments["excludeItemIds"]);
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
            Assert.Null(ctx.ActionArguments["excludeItemIds"]);
        }

        var (otherAssembly, otherStore, _) = Create(assembly: "Some.Other.Assembly");
        otherStore.Ids = [Guid.NewGuid()];
        var items = Executing(typeof(ItemsController), "Items", "GetItems", RandomQuery());
        Assert.Equal(1, await Run(otherAssembly, items));
        Assert.Null(items.ActionArguments["excludeItemIds"]);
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
        Assert.Null(ctx.ActionArguments["excludeItemIds"]);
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
        Assert.Null(ctx.ActionArguments["excludeItemIds"]);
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
}
