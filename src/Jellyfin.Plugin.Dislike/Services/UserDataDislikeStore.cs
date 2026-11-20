using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using MediaBrowser.Controller.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Dislike.Services;

/// <summary>
/// Reads the dislikes from Jellyfin's <c>UserData</c> table (read only): a row with a rating below
/// <see cref="UserItemData.MinLikeValue"/> on a song is a dislike. No cache, one query per use.
/// </summary>
public class UserDataDislikeStore : IDislikeStore
{
    private static readonly string _audioTypeName = typeof(MediaBrowser.Controller.Entities.Audio.Audio).FullName!;

    private readonly IDbContextFactory<JellyfinDbContext> _dbFactory;
    private readonly ILogger<UserDataDislikeStore> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserDataDislikeStore"/> class.
    /// </summary>
    /// <param name="dbFactory">Database context factory of the server.</param>
    /// <param name="logger">Logger.</param>
    public UserDataDislikeStore(IDbContextFactory<JellyfinDbContext> dbFactory, ILogger<UserDataDislikeStore> logger)
    {
        _dbFactory = dbFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> GetDislikedItemIdsAsync(Guid userId, int max, CancellationToken cancellationToken)
    {
        if (max <= 0)
        {
            return [];
        }

        var db = await _dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var ids = await db.UserData
                .AsNoTracking()
                .Where(d => d.UserId == userId && d.Rating != null && d.Rating < UserItemData.MinLikeValue && d.Item!.Type == _audioTypeName)
                .Select(d => d.ItemId)
                .Distinct()
                .Take(max)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (ids.Count >= max)
            {
                _logger.LogWarning("A user has at least {Max} disliked songs; only that many are excluded per query (setting MaxExcludedItems)", max);
            }

            return ids;
        }
    }
}
