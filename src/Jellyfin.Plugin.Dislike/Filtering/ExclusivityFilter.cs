using System;
using System.Threading.Tasks;
using Jellyfin.Plugin.Dislike.Services;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Dislike.Filtering;

/// <summary>
/// Global MVC action filter: favourite and dislike of an item (song, album or artist) exclude each other (decision D12). It sees the
/// stock endpoints every client uses (heart, rating, user data; new and legacy routes) and, before the action
/// runs, removes the opposite mark of the same user, so the action's own response is already consistent.
/// Fail open: an error is logged and the request runs as it is.
/// </summary>
public class ExclusivityFilter : IAsyncActionFilter
{
    private readonly IUserDataEditor _editor;
    private readonly IAuthorizationContext _authorizationContext;
    private readonly ILogger<ExclusivityFilter> _logger;
    private readonly string _apiAssembly;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExclusivityFilter"/> class.
    /// </summary>
    /// <param name="editor">User data editor.</param>
    /// <param name="authorizationContext">Authorization context.</param>
    /// <param name="logger">Logger.</param>
    public ExclusivityFilter(IUserDataEditor editor, IAuthorizationContext authorizationContext, ILogger<ExclusivityFilter> logger)
        : this(editor, authorizationContext, logger, DislikeQueryFilter.ServerApiAssembly)
    {
    }

    internal ExclusivityFilter(IUserDataEditor editor, IAuthorizationContext authorizationContext, ILogger<ExclusivityFilter> logger, string apiAssembly)
    {
        _editor = editor;
        _authorizationContext = authorizationContext;
        _logger = logger;
        _apiAssembly = apiAssembly;
    }

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        if (context.ActionDescriptor is ControllerActionDescriptor action
            && string.Equals(action.ControllerTypeInfo.Assembly.GetName().Name, _apiAssembly, StringComparison.Ordinal))
        {
            await ApplyAsync(context, action.ActionName).ConfigureAwait(false);
        }

        await next().ConfigureAwait(false);
    }

    private async Task ApplyAsync(ActionExecutingContext context, string actionName)
    {
        try
        {
            var decision = ExclusivityRule.Decide(actionName, context.ActionArguments);
            if (decision.Kind == ExclusivityKind.None)
            {
                return;
            }

            // Only the caller's own data: a named user must be the caller (an admin editing someone else is left alone).
            var info = await _authorizationContext.GetAuthorizationInfo(context.HttpContext).ConfigureAwait(false);
            if (info.IsApiKey || info.UserId == Guid.Empty || (decision.UserId is not null && decision.UserId != info.UserId))
            {
                return;
            }

            var token = context.HttpContext.RequestAborted;
            if (decision.Kind == ExclusivityKind.ClearRating)
            {
                await _editor.ClearRatingAsync(info.UserId, decision.ItemId, token).ConfigureAwait(false);
            }
            else
            {
                await _editor.ClearFavoriteAsync(info.UserId, decision.ItemId, token).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // Fail open: the request runs as it is.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Dislike: could not remove the opposite mark; the request runs as it is");
        }
    }
}
