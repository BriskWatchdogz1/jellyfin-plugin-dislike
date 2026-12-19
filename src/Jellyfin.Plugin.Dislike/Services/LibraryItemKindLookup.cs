using System;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.Dislike.Services;

/// <summary>
/// Answers from the server's library manager.
/// </summary>
public class LibraryItemKindLookup : IItemKindLookup
{
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryItemKindLookup"/> class.
    /// </summary>
    /// <param name="libraryManager">Library manager.</param>
    public LibraryItemKindLookup(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    /// <inheritdoc />
    public bool IsMusicAlbum(Guid itemId) => _libraryManager.GetItemById(itemId) is MusicAlbum;
}
