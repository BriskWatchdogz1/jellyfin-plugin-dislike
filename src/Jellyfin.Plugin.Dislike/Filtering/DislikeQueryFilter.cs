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
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Dislike.Filtering;

/// <summary>
/// Global MVC action filter. For the server's item queries it removes the caller's disliked songs, and the songs of
/// disliked albums and artists, from the result after the action ran (decisions D4, D5, D15, D24); for Instant Mix
/// it removes them from the result (D6).
/// Everything the plugin does here is fail-open (D8): an error is logged and the request runs unfiltered.
/// </summary>
public class DislikeQueryFilter : IAsyncActionFilter
{
    /// <summary>
    /// Name of the assembly that holds the server's controllers.
    /// </summary>
    internal const string ServerApiAssembly = "Jellyfin.Api";

    private readonly IDislikeStore _store;
    private readonly IItemKindLookup _kinds;
    private readonly IAuthorizationContext _authorizationContext;
    private readonly ILogger<DislikeQueryFilter> _logger;
    private readonly string _apiAssembly;
    private readonly Func<PluginConfiguration> _config;

    /// <summary>
    /// Initializes a new instance of the <see cref="DislikeQueryFilter"/> class.
    /// </summary>
    /// <param name="store">Dislike store.</param>
    /// <param name="kinds">Item kind lookup.</param>
    /// <param name="authorizationContext">Authorization context.</param>
    /// <param name="logger">Logger.</param>
    public DislikeQueryFilter(IDislikeStore store, IItemKindLookup kinds, IAuthorizationContext authorizationContext, ILogger<DislikeQueryFilter> logger)
        : this(store, kinds, authorizationContext, logger, ServerApiAssembly, () => Plugin.Instance?.Configuration ?? new PluginConfiguration())
    {
    }

    internal DislikeQueryFilter(
        IDislikeStore store,
        IItemKindLookup kinds,
        IAuthorizationContext authorizationContext,
        ILogger<DislikeQueryFilter> logger,
        string apiAssembly,
        Func<PluginConfiguration> config)
    {
        _store = store;
        _kinds = kinds;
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
            var plan = await PrepareItemsAsync(context).ConfigureAwait(false);
            var ran = await next().ConfigureAwait(false);
            if (plan is not null)
            {
                await FinishItemsAsync(context, ran, plan).ConfigureAwait(false);
            }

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

    private async Task<ItemsPlan?> PrepareItemsAsync(ActionExecutingContext context)
    {
        try
        {
            var config = _config();
            var resolved = await ResolveUserAsync(context).ConfigureAwait(false);
            if (resolved is null)
            {
                return null;
            }

            var facts = ItemsQueryFacts.FromActionArguments(context.ActionArguments, resolved.Value.Client);
            if (facts.ExcludesSongs || !QueryClassifier.ShouldExclude(facts, config))
            {
                return null;
            }

            var snapshot = await _store.GetSnapshotAsync(resolved.Value.UserId, context.HttpContext.RequestAborted).ConfigureAwait(false);
            var named = ExplicitContainers.None;
            if (config.ExplicitPlayIgnoresAlbumArtistDislike && snapshot.HasContainers)
            {
                var isAlbum = (facts.ParentId is { } parent && _kinds.IsMusicAlbum(parent)) || facts.AlbumIds.Any(_kinds.IsMusicAlbum);
                named = new ExplicitContainers(isAlbum, facts.ArtistIds);
            }

            var excluded = ExclusionCalculator.Excluded(snapshot, named).Ids;
            if (excluded.Count == 0)
            {
                return null;
            }

            var settings = RefillSettings.From(config);
            int? asked = null;
            if (facts.Limit is { } limit && limit > 0)
            {
                asked = RefillRunner.FirstLimit(limit, excluded.Count, snapshot.LibrarySongCount, settings);
                context.ActionArguments["limit"] = asked;
            }

            _logger.LogDebug("Dislike: filtering {Count} songs out of an item query", excluded.Count);
            return new ItemsPlan(excluded.ToHashSet(), facts.Limit is > 0 ? facts.Limit : null, asked, facts.StartIndex, facts.EnableTotalRecordCount, facts.SortsRandom, settings);
        }
#pragma warning disable CA1031 // Fail open: the request runs unfiltered.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Dislike: could not prepare the filter of an item query; the request runs unfiltered");
            return null;
        }
    }

    private async Task FinishItemsAsync(ActionExecutingContext context, ActionExecutedContext executed, ItemsPlan plan)
    {
        if (executed.Exception is not null || executed.Result is not ObjectResult { Value: QueryResult<BaseItemDto> result })
        {
            return;
        }

        try
        {
            var outcome = await RefillRunner.RunAsync(
                    result,
                    plan.Asked,
                    plan.Limit,
                    plan.StartIndex,
                    plan.WantTotal,
                    plan.Random,
                    plan.Excluded,
                    plan.Settings,
                    (start, limit) => FetchRoundAsync(context, start, limit))
                .ConfigureAwait(false);
            result.Items = outcome.Items;
            // Diagnostic for the measurements: how many fetch rounds the request needed.
            executed.HttpContext.Response.Headers["X-Dislike-Rounds"] = outcome.Rounds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (outcome.Total is { } total)
            {
                result.TotalRecordCount = total;
            }
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // The action ran with a larger limit and the filter failed: still keep the promise of the limit, and never
            // return an excluded song.
            _logger.LogError(ex, "Dislike: could not filter the result of an item query");
            var items = (result.Items ?? []).Where(i => !plan.Excluded.Contains(i.Id));
            result.Items = (plan.Limit is { } cap ? items.Take(cap) : items).ToList();
        }
    }

    /// <summary>
    /// Runs the action method of the request once more with another start index and limit and without a total. The
    /// arguments come from the request by parameter name; a parameter the request did not carry gets its default.
    /// </summary>
    private async Task<QueryResult<BaseItemDto>?> FetchRoundAsync(ActionExecutingContext context, int startIndex, int limit)
    {
        try
        {
            if (context.ActionDescriptor is not ControllerActionDescriptor { MethodInfo: { } method } || context.Controller is null)
            {
                return null;
            }

            var parameters = method.GetParameters();
            if (!parameters.Any(p => p.Name == "startIndex") || !parameters.Any(p => p.Name == "limit"))
            {
                return null;
            }

            var args = new object?[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                var p = parameters[i];
                object? value = p.Name switch
                {
                    "startIndex" => startIndex,
                    "limit" => limit,
                    "enableTotalRecordCount" => false,
                    _ => context.ActionArguments.TryGetValue(p.Name ?? string.Empty, out var given) ? given : DefaultOf(p)
                };
                args[i] = value;
            }

            var returned = method.Invoke(context.Controller, args);
            if (returned is Task task)
            {
                await task.ConfigureAwait(false);
                returned = task.GetType().GetProperty("Result")?.GetValue(task);
            }

            if (returned is IConvertToActionResult convertible)
            {
                returned = convertible.Convert();
            }

            return returned is ObjectResult { Value: QueryResult<BaseItemDto> round } ? round : null;
        }
#pragma warning disable CA1031 // Any error in a further round: the caller keeps what it has.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Dislike: a further fetch round of an item query failed; returning what was kept so far");
            return null;
        }
    }

    private static object? DefaultOf(System.Reflection.ParameterInfo parameter)
    {
        if (parameter.HasDefaultValue && parameter.DefaultValue is not DBNull)
        {
            return parameter.DefaultValue;
        }

        return parameter.ParameterType.IsValueType && Nullable.GetUnderlyingType(parameter.ParameterType) is null
            ? Activator.CreateInstance(parameter.ParameterType)
            : null;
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

            return new InstantMixState(resolved.Value.UserId, limit, GuidArgument(context.ActionArguments, "itemId"));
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

            var snapshot = await _store.GetSnapshotAsync(state.UserId, executed.HttpContext.RequestAborted).ConfigureAwait(false);
            var excluded = ExclusionCalculator.Excluded(snapshot, ExplicitContainers.None);
            if (excluded.Ids.Count == 0 && state.Limit is null)
            {
                return;
            }

            InstantMixFilter.Apply(result, excluded.Ids.ToHashSet(), state.SeedId, state.Limit);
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

    private sealed record InstantMixState(Guid UserId, int? Limit, Guid? SeedId);

    private sealed record ItemsPlan(ISet<Guid> Excluded, int? Limit, int? Asked, int StartIndex, bool WantTotal, bool Random, RefillSettings Settings);
}
