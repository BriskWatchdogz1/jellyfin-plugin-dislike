using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Dislike.Services;

/// <summary>
/// Builds a <see cref="DislikeSnapshot"/> from the server's database, without any cache.
/// </summary>
public interface ISnapshotReader
{
    /// <summary>
    /// Reads the snapshot.
    /// </summary>
    /// <param name="userId">User id.</param>
    /// <param name="scope">Artist scope setting (a name of <c>ArtistDislikeScope</c>).</param>
    /// <param name="includeContainers">Whether album and artist dislikes are read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The snapshot.</returns>
    Task<DislikeSnapshot> ReadAsync(Guid userId, string scope, bool includeContainers, CancellationToken cancellationToken);
}
