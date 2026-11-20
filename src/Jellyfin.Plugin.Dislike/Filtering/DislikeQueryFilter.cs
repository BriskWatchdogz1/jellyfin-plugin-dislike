using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Plugin.Dislike.Configuration;
using Jellyfin.Plugin.Dislike.Services;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Dislike.Filtering;

/// <summary>
/// Global MVC action filter. For the server's item queries it adds the caller's disliked songs to
/// <c>excludeItemIds</c> (decisions D4, D5); for Instant Mix it removes them from the result (D6).
/// Everything the plugin does here is fail-open (D8): an error is logged and the request runs unfiltered.
/// </summary>
public class DislikeQueryFilter : IAsyncActionFilter
{
    /// <summary>
    /// Name of the assembly that holds the server's controllers.
    /// </summary>
    internal const string ServerApiAssembly = "Jellyfin.Api";

    private readonly IDislikeStore _store;
    private readonly IAuthorizationContext _authorizationContext;
    private readonly ILogger<DislikeQueryFilter> _logger;
    private readonly string _apiAssembly;
    private readonly Func<PluginConfiguration> _config;

    /// <summary>
    /// Initializes a new instance of the <see cref="DislikeQueryFilter"/> class.
    /// </summary>
    /// <param name="store">Dislike store.</param>
    /// <param name="authorizationContext">Authorization context.</param>
    /// <param name="logger">Logger.</param>
    public DislikeQueryFilter(IDislikeStore store, IAuthorizationContext authorizationContext, ILogger<DislikeQueryFilter> logger)
        : this(store, authorizationContext, logger, ServerApiAssembly, () => Plugin.Instance?.Configuration ?? new PluginConfiguration())
    {
    }

    internal DislikeQueryFilter(
        IDislikeStore store,
        IAuthorizationContext authorizationContext,
        ILogger<DislikeQueryFilter> logger,
        string apiAssembly,
        Func<PluginConfiguration> config)
    {
        _store = store;
        _authorizationContext = authorizationContext;
        _logger = logger;
        _apiAssembly = apiAssembly;
        _config = config;
    }

    private enum Target
    {
        None,
        Items,
        InstantMix
    }

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        // Cheap early exit: this runs for every action of the server.
        var target = Classify(context.ActionDescriptor);
        if (target == Target.None)
        {
            await next().ConfigureAwait(false);
            return;
        }

        if (target == Target.Items)
        {
            await PrepareItemsAsync(context).ConfigureAwait(false);
            await next().ConfigureAwait(false);
            return;
        }

        var state = await PrepareInstantMixAsync(context).ConfigureAwait(false);
        var executed = await next().ConfigureAwait(false);
        if (state is not null)
        {
            await FinishInstantMixAsync(executed, state).ConfigureAwait(false);
        }
    }

    private static Guid? GuidArgument(IDictionary<string, object?> args, string name)
    {
        return args.TryGetValue(name, out var value) && value is Guid id && id != Guid.Empty ? id : null;
    }

    private Target Classify(Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor descriptor)
    {
        if (descriptor is not ControllerActionDescriptor action
            || !string.Equals(action.ControllerTypeInfo.Assembly.GetName().Name, _apiAssembly, StringComparison.Ordinal))
        {
            return Target.None;
        }

        if (string.Equals(action.ControllerName, "InstantMix", StringComparison.Ordinal))
        {
            return Target.InstantMix;
        }

        if (string.Equals(action.ControllerName, "Items", StringComparison.Ordinal)
            && (string.Equals(action.ActionName, "GetItems", StringComparison.Ordinal)
                || string.Equals(action.ActionName, "GetItemsByUserIdLegacy", StringComparison.Ordinal)))
        {
            return Target.Items;
        }

        return Target.None;
    }

    private async Task<(Guid UserId, string? Client)?> ResolveUserAsync(ActionExecutingContext context)
    {
        var info = await _authorizationContext.GetAuthorizationInfo(context.HttpContext).ConfigureAwait(false);
        var userId = GuidArgument(context.ActionArguments, "userId");
        if (userId is null && !info.IsApiKey && info.UserId != Guid.Empty)
        {
            userId = info.UserId;
        }

        return userId is null ? null : (userId.Value, info.Client);
    }

    private async Task PrepareItemsAsync(ActionExecutingContext context)
    {
        try
        {
            var config = _config();
            var resolved = await ResolveUserAsync(context).ConfigureAwait(false);
            if (resolved is null)
            {
                return;
            }

            var facts = ItemsQueryFacts.FromActionArguments(context.ActionArguments, resolved.Value.Client);
            if (!QueryClassifier.ShouldExclude(facts, config))
            {
                return;
            }

            var disliked = await _store.GetDislikedItemIdsAsync(resolved.Value.UserId, Math.Max(1, config.MaxExcludedItems), context.HttpContext.RequestAborted).ConfigureAwait(false);
            if (disliked.Count == 0)
            {
                return;
            }

            var existing = context.ActionArguments.TryGetValue("excludeItemIds", out var value) ? value as Guid[] : null;
            context.ActionArguments["excludeItemIds"] = ExcludeList.Merge(existing, disliked);
            _logger.LogDebug("Dislike: excluded {Count} songs from an item query", disliked.Count);
        }
#pragma warning disable CA1031 // Fail open: the request runs unfiltered.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Dislike: could not exclude disliked songs from an item query; the request runs unfiltered");
        }
    }

    private async Task<InstantMixState?> PrepareInstantMixAsync(ActionExecutingContext context)
    {
        try
        {
            var config = _config();
            if (!config.FilterInstantMix)
            {
                return null;
            }

            var resolved = await ResolveUserAsync(context).ConfigureAwait(false);
            if (resolved is null)
            {
                return null;
            }

            int? limit = null;
            if (context.ActionArguments.TryGetValue("limit", out var value))
            {
                limit = value as int?;
                // The limit is applied after filtering, so a short mix stays full.
                context.ActionArguments["limit"] = null;
            }

            return new InstantMixState(resolved.Value.UserId, limit, GuidArgument(context.ActionArguments, "itemId"), Math.Max(1, config.MaxExcludedItems));
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Dislike: could not prepare an Instant Mix request; it runs unfiltered");
            return null;
        }
    }

    private async Task FinishInstantMixAsync(ActionExecutedContext executed, InstantMixState state)
    {
        try
        {
            if (executed.Result is not ObjectResult { Value: QueryResult<BaseItemDto> result })
            {
                return;
            }

            var disliked = await _store.GetDislikedItemIdsAsync(state.UserId, state.Max, executed.HttpContext.RequestAborted).ConfigureAwait(false);
            if (disliked.Count == 0 && state.Limit is null)
            {
                return;
            }

            InstantMixFilter.Apply(result, disliked.ToHashSet(), state.SeedId, state.Limit);
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Dislike: could not filter an Instant Mix result; it is returned unfiltered");
            ApplyLimitOnly(executed, state.Limit);
        }
    }

    private static void ApplyLimitOnly(ActionExecutedContext executed, int? limit)
    {
        // The limit argument was cleared before the action ran; keep its promise even when filtering failed.
        if (limit is > 0 && executed.Result is ObjectResult { Value: QueryResult<BaseItemDto> result } && result.Items is { Count: > 0 } items && items.Count > limit.Value)
        {
            result.Items = items.Take(limit.Value).ToList();
        }
    }

    private sealed record InstantMixState(Guid UserId, int? Limit, Guid? SeedId, int Max);
}
