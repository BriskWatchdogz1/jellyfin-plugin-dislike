using System;

namespace Jellyfin.Plugin.Dislike.Configuration;

/// <summary>
/// Which songs a disliked artist covers.
/// </summary>
public enum ArtistDislikeScope
{
    /// <summary>The artist is one of the song's album artists.</summary>
    AlbumArtist,

    /// <summary>The artist is one of the album artists, or the first track artist (the main artist).</summary>
    AlbumOrMainArtist,

    /// <summary>The artist is an album artist or any track artist, guests included.</summary>
    AnyArtist
}

/// <summary>
/// Helpers for <see cref="ArtistDislikeScope"/>. The setting itself is a string so that the settings page and the
/// configuration API need no enum conversion.
/// </summary>
public static class ArtistDislikeScopes
{
    /// <summary>
    /// Parses a setting value; unknown or empty values give <see cref="ArtistDislikeScope.AlbumOrMainArtist"/>.
    /// </summary>
    /// <param name="value">The stored value.</param>
    /// <returns>The scope.</returns>
    public static ArtistDislikeScope Parse(string? value)
    {
        return Enum.TryParse<ArtistDislikeScope>(value?.Trim(), true, out var scope) && Enum.IsDefined(scope)
            ? scope
            : ArtistDislikeScope.AlbumOrMainArtist;
    }
}
