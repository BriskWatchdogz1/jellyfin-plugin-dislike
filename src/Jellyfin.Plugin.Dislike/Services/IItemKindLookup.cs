using System;

namespace Jellyfin.Plugin.Dislike.Services;

/// <summary>
/// Looks up what kind of item an id names.
/// </summary>
public interface IItemKindLookup
{
    /// <summary>
    /// Tells whether the id names a music album.
    /// </summary>
    /// <param name="itemId">Item id.</param>
    /// <returns>True for a music album.</returns>
    bool IsMusicAlbum(Guid itemId);
}
