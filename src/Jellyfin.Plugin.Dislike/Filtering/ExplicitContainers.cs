using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Dislike.Filtering;

/// <summary>
/// The albums and artists a request names itself (rule X5): their dislike does not apply to that request.
/// </summary>
/// <param name="IsAlbum">The request is for the songs of one album.</param>
/// <param name="ArtistIds">Artist ids the request names.</param>
public sealed record ExplicitContainers(bool IsAlbum, IReadOnlyCollection<Guid> ArtistIds)
{
    /// <summary>Nothing is named: every dislike applies.</summary>
    public static readonly ExplicitContainers None = new(false, []);
}
