using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Dislike.Services;

/// <summary>
/// <see cref="IUserDataEditor"/> on top of <see cref="IUserDataManager"/>.
/// </summary>
public class UserDataEditor : IUserDataEditor
{
    private readonly IUserManager _userManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserDataManager _userDataManager;
    private readonly ILogger<UserDataEditor> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserDataEditor"/> class.
    /// </summary>
    /// <param name="userManager">User manager.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="userDataManager">User data manager.</param>
    /// <param name="logger">Logger.</param>
    public UserDataEditor(IUserManager userManager, ILibraryManager libraryManager, IUserDataManager userDataManager, ILogger<UserDataEditor> logger)
    {
        _userManager = userManager;
        _libraryManager = libraryManager;
        _userDataManager = userDataManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<bool> ClearRatingAsync(Guid userId, Guid itemId, CancellationToken cancellationToken)
    {
        return Task.FromResult(Edit(userId, itemId, data =>
        {
            if (data.Rating is null)
            {
                return false;
            }

            data.Rating = null;
            return true;
        }, cancellationToken));
    }

    /// <inheritdoc />
    public Task<bool> ClearFavoriteAsync(Guid userId, Guid itemId, CancellationToken cancellationToken)
    {
        return Task.FromResult(Edit(userId, itemId, data =>
        {
            if (!data.IsFavorite)
            {
                return false;
            }

            data.IsFavorite = false;
            return true;
        }, cancellationToken));
    }

    private bool Edit(Guid userId, Guid itemId, Func<UserItemData, bool> change, CancellationToken cancellationToken)
    {
        var user = _userManager.GetUserById(userId);
        var item = _libraryManager.GetItemById(itemId);
        if (user is null || item is null)
        {
            return false;
        }

        var data = _userDataManager.GetUserData(user, item);
        if (data is null || !change(data))
        {
            return false;
        }

        _userDataManager.SaveUserData(user, item, data, UserDataSaveReason.UpdateUserRating, cancellationToken);
        _logger.LogDebug("Dislike: removed the opposite mark of an item for a user (favourite and dislike exclude each other)");
        return true;
    }
}
