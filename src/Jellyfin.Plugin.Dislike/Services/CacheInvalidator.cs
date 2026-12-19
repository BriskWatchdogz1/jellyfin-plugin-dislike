using System;
using Jellyfin.Plugin.Dislike.Services;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Dislike.Services;

/// <summary>
/// Throws the snapshots away when a rating or the library changes. Subscribes in the constructor, unsubscribes in
/// <see cref="Dispose"/>. Handlers never throw.
/// </summary>
public sealed class CacheInvalidator : IDisposable
{
    private readonly SnapshotCache _cache;
    private readonly IUserDataManager _userDataManager;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<CacheInvalidator> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="CacheInvalidator"/> class.
    /// </summary>
    /// <param name="cache">The cache.</param>
    /// <param name="userDataManager">Server's user data manager.</param>
    /// <param name="libraryManager">Server's library manager.</param>
    /// <param name="logger">Logger.</param>
    public CacheInvalidator(SnapshotCache cache, IUserDataManager userDataManager, ILibraryManager libraryManager, ILogger<CacheInvalidator> logger)
    {
        _cache = cache;
        _userDataManager = userDataManager;
        _libraryManager = libraryManager;
        _logger = logger;
        _userDataManager.UserDataSaved += OnUserDataSaved;
        _libraryManager.ItemAdded += OnLibraryChanged;
        _libraryManager.ItemUpdated += OnLibraryChanged;
        _libraryManager.ItemRemoved += OnLibraryChanged;
    }

    /// <summary>
    /// Tells whether a user data save can change a snapshot.
    /// </summary>
    /// <param name="reason">Why the data was saved.</param>
    /// <param name="itemType">Runtime type of the item.</param>
    /// <returns>True when the snapshot of that user must go.</returns>
    public static bool IsRelevant(UserDataSaveReason reason, Type? itemType)
    {
        return reason is UserDataSaveReason.UpdateUserRating or UserDataSaveReason.UpdateUserData or UserDataSaveReason.Import
            && IsRelevantType(itemType);
    }

    /// <summary>
    /// Tells whether an item of this type can change a snapshot (song, album or artist, or derived).
    /// </summary>
    /// <param name="itemType">Runtime type of the item.</param>
    /// <returns>True when relevant.</returns>
    public static bool IsRelevantType(Type? itemType)
    {
        return itemType is not null
            && (typeof(Audio).IsAssignableFrom(itemType)
                || typeof(MusicAlbum).IsAssignableFrom(itemType)
                || typeof(MusicArtist).IsAssignableFrom(itemType));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _userDataManager.UserDataSaved -= OnUserDataSaved;
        _libraryManager.ItemAdded -= OnLibraryChanged;
        _libraryManager.ItemUpdated -= OnLibraryChanged;
        _libraryManager.ItemRemoved -= OnLibraryChanged;
    }

    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e)
    {
        try
        {
            if (IsRelevant(e.SaveReason, e.Item?.GetType()))
            {
                _cache.InvalidateUser(e.UserId);
            }
        }
#pragma warning disable CA1031 // Never throw into the server's event.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogDebug(ex, "Dislike: could not invalidate the snapshot after a user data save");
        }
    }

    private void OnLibraryChanged(object? sender, ItemChangeEventArgs e)
    {
        try
        {
            if (IsRelevantType(e.Item?.GetType()))
            {
                _cache.InvalidateAll();
            }
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogDebug(ex, "Dislike: could not invalidate the snapshots after a library change");
        }
    }
}
