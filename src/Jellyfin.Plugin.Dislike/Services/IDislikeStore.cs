using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Dislike.Services;

/// <summary>
/// Reads what a user disliked. Jellyfin's per-user rating is the only stored truth; the store keeps a short-lived
/// per-user snapshot in memory.
/// </summary>
public interface IDislikeStore
{
    /// <summary>
    /// Gets the user's dislikes: songs, albums and artists with the songs they cover.
    /// </summary>
    /// <param name="userId">User id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The snapshot.</returns>
    Task<DislikeSnapshot> GetSnapshotAsync(Guid userId, CancellationToken cancellationToken);
}
