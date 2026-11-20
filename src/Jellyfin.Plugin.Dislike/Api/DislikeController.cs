using System.Net.Mime;
using System.Threading.Tasks;
using Jellyfin.Plugin.Dislike.Configuration;
using Jellyfin.Plugin.Dislike.Services;
using Jellyfin.Plugin.Dislike.Web;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Dislike.Api;

/// <summary>
/// Dislike API: the client script, the settings the script needs and the caller's disliked songs.
/// Disliking itself uses the server's stock rating endpoints.
/// </summary>
[ApiController]
[Authorize]
[Route("Dislike")]
[Produces(MediaTypeNames.Application.Json)]
public class DislikeController : ControllerBase
{
    private readonly IDislikeStore _store;
    private readonly IAuthorizationContext _authorizationContext;

    /// <summary>
    /// Initializes a new instance of the <see cref="DislikeController"/> class.
    /// </summary>
    /// <param name="store">Dislike store.</param>
    /// <param name="authorizationContext">Authorization context.</param>
    public DislikeController(IDislikeStore store, IAuthorizationContext authorizationContext)
    {
        _store = store;
        _authorizationContext = authorizationContext;
    }

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    /// <summary>
    /// Serves the web client script that the injection middleware references.
    /// </summary>
    /// <returns>JavaScript.</returns>
    [HttpGet("ClientScript")]
    [AllowAnonymous]
    public ActionResult GetClientScript()
    {
        // The URL carries a hash of the script, so a cached copy can never be stale.
        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        return File(ClientScript.Content, "application/javascript; charset=utf-8");
    }

    /// <summary>
    /// Gets the settings the web client needs.
    /// </summary>
    /// <returns>Settings.</returns>
    [HttpGet("Config")]
    public async Task<ActionResult<ClientConfigDto>> GetConfig()
    {
        if (await GetCallerId().ConfigureAwait(false) is null)
        {
            return Forbid();
        }

        var config = Config;
        return new ClientConfigDto
        {
            Version = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? string.Empty,
            ShowButtons = config.ShowButtons,
            ShowMenuEntry = config.ShowMenuEntry,
            EnableQueueGuard = config.EnableQueueGuard,
            SkipCurrentOnDislike = config.SkipCurrentOnDislike
        };
    }

    /// <summary>
    /// Gets the ids of the songs the caller disliked.
    /// </summary>
    /// <returns>Song ids.</returns>
    [HttpGet("Items")]
    public async Task<ActionResult<DislikedItemsDto>> GetItems()
    {
        var userId = await GetCallerId().ConfigureAwait(false);
        if (userId is null)
        {
            return Forbid();
        }

        var ids = await _store.GetDislikedItemIdsAsync(userId.Value, System.Math.Max(1, Config.MaxExcludedItems), HttpContext.RequestAborted).ConfigureAwait(false);
        return new DislikedItemsDto { ItemIds = ids };
    }

    private async Task<System.Guid?> GetCallerId()
    {
        var info = await _authorizationContext.GetAuthorizationInfo(HttpContext).ConfigureAwait(false);
        return info.IsApiKey || info.UserId.Equals(System.Guid.Empty) ? null : info.UserId;
    }
}
