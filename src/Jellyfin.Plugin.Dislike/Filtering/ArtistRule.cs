using Jellyfin.Extensions;
using Jellyfin.Plugin.Dislike.Configuration;

namespace Jellyfin.Plugin.Dislike.Filtering;

/// <summary>
/// Decides which artist of a song counts for an artist dislike (rule X4). Names are compared as clean names, exactly
/// like the server's own artist filter.
/// </summary>
public static class ArtistRule
{
    /// <summary>
    /// Gets the clean name of the main artist: the first non-empty part of the <c>Artists</c> column (parts are joined with <c>|</c>).
    /// </summary>
    /// <param name="artistsColumn">The stored column.</param>
    /// <returns>The clean name, or null when there is no artist.</returns>
    public static string? MainArtistClean(string? artistsColumn)
    {
        if (string.IsNullOrEmpty(artistsColumn))
        {
            return null;
        }

        foreach (var part in artistsColumn.Split('|'))
        {
            var clean = part.Trim().GetCleanValue();
            if (!string.IsNullOrEmpty(clean))
            {
                return clean;
            }
        }

        return null;
    }

    /// <summary>
    /// Tells whether an item value of a song makes a disliked artist count.
    /// </summary>
    /// <param name="isAlbumArtistValue">True for an album artist value, false for a track artist value.</param>
    /// <param name="cleanValue">The clean name of the value.</param>
    /// <param name="artistsColumn">The song's <c>Artists</c> column.</param>
    /// <param name="scope">The setting.</param>
    /// <returns>True when the disliked artist covers the song.</returns>
    public static bool Counts(bool isAlbumArtistValue, string cleanValue, string? artistsColumn, ArtistDislikeScope scope)
    {
        if (isAlbumArtistValue)
        {
            return true;
        }

        return scope switch
        {
            ArtistDislikeScope.AnyArtist => true,
            ArtistDislikeScope.AlbumOrMainArtist => string.Equals(MainArtistClean(artistsColumn), cleanValue, System.StringComparison.Ordinal),
            _ => false
        };
    }
}
