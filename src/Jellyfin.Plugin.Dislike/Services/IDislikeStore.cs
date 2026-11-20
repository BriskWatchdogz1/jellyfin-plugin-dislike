using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Dislike.Services;

/// <summary>
/// Reads which songs a user has disliked. Jellyfin's per-user rating is the only stored truth.
/// </summary>
public interface IDislikeStore
{
    /// <summary>
    /// Gets the ids of the songs the user disliked.
    /// </summary>
    /// <param name="userId">User id.</param>
    /// <param name="max">Upper bound of returned ids.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The song ids, at most <paramref name="max"/>.</returns>
    Task<IReadOnlyList<Guid>> GetDislikedItemIdsAsync(Guid userId, int max, CancellationToken cancellationToken);
}
