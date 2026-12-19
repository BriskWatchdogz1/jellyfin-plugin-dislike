using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Dislike.Services;

/// <summary>
/// What a user disliked at one point in time, in the small form the filter and the web client need.
/// </summary>
/// <param name="SongIds">Songs disliked one by one, distinct.</param>
/// <param name="AlbumSongs">Disliked album to its songs (the entry may be empty).</param>
/// <param name="ArtistSongs">Disliked artist (the rated item) to the songs it counts for.</param>
/// <param name="ArtistTwins">Other artist item with the same clean name to the rated artist id.</param>
/// <param name="ProtectedIds">Favourite songs that are in <paramref name="AlbumSongs"/> or <paramref name="ArtistSongs"/>.</param>
/// <param name="Scope">The artist scope setting the snapshot was built with.</param>
/// <param name="IncludesContainers">Whether album and artist dislikes were read at all.</param>
public sealed record DislikeSnapshot(
    IReadOnlyList<Guid> SongIds,
    IReadOnlyDictionary<Guid, IReadOnlyCollection<Guid>> AlbumSongs,
    IReadOnlyDictionary<Guid, IReadOnlyCollection<Guid>> ArtistSongs,
    IReadOnlyDictionary<Guid, Guid> ArtistTwins,
    IReadOnlySet<Guid> ProtectedIds,
    string Scope,
    bool IncludesContainers)
{
    /// <summary>
    /// Creates a snapshot without any dislike.
    /// </summary>
    /// <param name="scope">Scope setting.</param>
    /// <param name="includesContainers">Container switch.</param>
    /// <returns>The empty snapshot.</returns>
    public static DislikeSnapshot Empty(string scope, bool includesContainers) => new(
        [],
        new Dictionary<Guid, IReadOnlyCollection<Guid>>(),
        new Dictionary<Guid, IReadOnlyCollection<Guid>>(),
        new Dictionary<Guid, Guid>(),
        new HashSet<Guid>(),
        scope,
        includesContainers);

    /// <summary>Gets the number of songs in the library when the snapshot was built (0 when unknown).</summary>
    public int LibrarySongCount { get; init; }

    /// <summary>Gets a value indicating whether an album or an artist is disliked.</summary>
    public bool HasContainers => AlbumSongs.Count > 0 || ArtistSongs.Count > 0;
}
