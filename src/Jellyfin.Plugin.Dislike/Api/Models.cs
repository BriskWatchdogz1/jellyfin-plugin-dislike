using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Dislike.Api;

/// <summary>
/// Settings the web client needs.
/// </summary>
public class ClientConfigDto
{
    /// <summary>Gets or sets the plugin version.</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether buttons are shown.</summary>
    public bool ShowButtons { get; set; }

    /// <summary>Gets or sets a value indicating whether the menu entry is shown.</summary>
    public bool ShowMenuEntry { get; set; }

    /// <summary>Gets or sets a value indicating whether the queue guard is active.</summary>
    public bool EnableQueueGuard { get; set; }

    /// <summary>Gets or sets a value indicating whether disliking the playing track skips it.</summary>
    public bool SkipCurrentOnDislike { get; set; }

    /// <summary>Gets or sets a value indicating whether album and artist dislikes take effect.</summary>
    public bool DislikeAlbumsAndArtists { get; set; }

    /// <summary>Gets or sets the artist scope (name of the parsed value).</summary>
    public string ArtistDislikeScope { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether playing a disliked album or artist on purpose plays it.</summary>
    public bool ExplicitPlayIgnoresAlbumArtistDislike { get; set; }
}

/// <summary>
/// Another artist item with the same name as a rated one.
/// </summary>
public class ArtistTwinDto
{
    /// <summary>Gets or sets the id of the other item.</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the id of the rated artist.</summary>
    public Guid RatedId { get; set; }
}

/// <summary>
/// What a user disliked.
/// </summary>
public class DislikedItemsDto
{
    /// <summary>Gets or sets the songs disliked one by one (complete).</summary>
    public IReadOnlyList<Guid> ItemIds { get; set; } = [];

    /// <summary>Gets or sets the disliked albums.</summary>
    public IReadOnlyList<Guid> AlbumIds { get; set; } = [];

    /// <summary>Gets or sets the disliked artists (the rated items).</summary>
    public IReadOnlyList<Guid> ArtistIds { get; set; } = [];

    /// <summary>Gets or sets the other artist items that share a name with a disliked artist.</summary>
    public IReadOnlyList<ArtistTwinDto> ArtistTwins { get; set; } = [];

    /// <summary>Gets or sets the favourite songs that are covered by a disliked album or artist and therefore play.</summary>
    public IReadOnlyList<Guid> ProtectedIds { get; set; } = [];

    /// <summary>Gets or sets every song id the server leaves out of a random query; set only on request.</summary>
    public IReadOnlyList<Guid>? ExcludedIds { get; set; }

    /// <summary>
    /// Gets or sets a value that is always false since 1.2.0.0: there is no upper bound, the lists are complete. The
    /// field stays so that clients written for 1.1.x keep working.
    /// </summary>
    public bool Truncated { get; set; }
}
