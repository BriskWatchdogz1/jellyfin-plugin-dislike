using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Dislike.Services;

namespace Jellyfin.Plugin.Dislike.Filtering;

/// <summary>
/// The song ids a request leaves out.
/// </summary>
/// <param name="Ids">Every excluded song id, distinct (no upper bound, decision D24).</param>
public sealed record ExclusionResult(IReadOnlyList<Guid> Ids);

/// <summary>
/// Applies rules X1 to X5 to a snapshot.
/// </summary>
public static class ExclusionCalculator
{
    /// <summary>
    /// Calculates the excluded song ids. Order: songs disliked one by one, album songs, artist songs.
    /// </summary>
    /// <param name="snapshot">The user's dislikes.</param>
    /// <param name="explicitContainers">Albums and artists the request names itself.</param>
    /// <returns>The result.</returns>
    public static ExclusionResult Excluded(DislikeSnapshot snapshot, ExplicitContainers explicitContainers)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(explicitContainers);

        var seen = new HashSet<Guid>();
        var ids = new List<Guid>();

        void Add(Guid id)
        {
            if (seen.Add(id))
            {
                ids.Add(id);
            }
        }

        foreach (var id in snapshot.SongIds)
        {
            Add(id);
        }

        if (explicitContainers.IsAlbum)
        {
            return new ExclusionResult(ids);
        }

        foreach (var album in snapshot.AlbumSongs.OrderBy(a => a.Key))
        {
            foreach (var id in album.Value.Where(s => !snapshot.ProtectedIds.Contains(s)))
            {
                Add(id);
            }
        }

        foreach (var artist in snapshot.ArtistSongs.OrderBy(a => a.Key))
        {
            if (IsNamed(snapshot, explicitContainers, artist.Key))
            {
                continue;
            }

            foreach (var id in artist.Value.Where(s => !snapshot.ProtectedIds.Contains(s)))
            {
                Add(id);
            }
        }

        return new ExclusionResult(ids);
    }

    private static bool IsNamed(DislikeSnapshot snapshot, ExplicitContainers named, Guid ratedArtist)
    {
        if (named.ArtistIds.Count == 0)
        {
            return false;
        }

        return named.ArtistIds.Any(id => id == ratedArtist
            || (snapshot.ArtistTwins.TryGetValue(id, out var rated) && rated == ratedArtist));
    }
}
