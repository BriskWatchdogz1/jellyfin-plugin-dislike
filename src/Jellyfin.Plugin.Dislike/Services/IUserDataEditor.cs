using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Dislike.Services;

/// <summary>
/// Changes one flag of a user's data for an item (song, album or artist), through the server's own user data manager (so the
/// server raises its usual events and the clients are told).
/// </summary>
public interface IUserDataEditor
{
    /// <summary>
    /// Removes the rating (the dislike) of the user for the item. Does nothing when there is none.
    /// </summary>
    /// <param name="userId">User id.</param>
    /// <param name="itemId">Item id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True when something was removed.</returns>
    Task<bool> ClearRatingAsync(Guid userId, Guid itemId, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the favourite mark of the user for the item. Does nothing when there is none.
    /// </summary>
    /// <param name="userId">User id.</param>
    /// <param name="itemId">Item id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True when something was removed.</returns>
    Task<bool> ClearFavoriteAsync(Guid userId, Guid itemId, CancellationToken cancellationToken);
}
