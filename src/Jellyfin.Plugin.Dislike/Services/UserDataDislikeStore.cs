using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Dislike.Configuration;
using Jellyfin.Plugin.Dislike.Filtering;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Dislike.Services;

/// <summary>
/// Reads the dislikes from Jellyfin's tables (read only). A <c>UserData</c> row with a rating below
/// <see cref="UserItemData.MinLikeValue"/> is a dislike; for albums and artists the songs they cover are found through
/// <c>AncestorIds</c> and <c>ItemValuesMap</c> (decisions D16, D17). No cache; <see cref="CachedDislikeStore"/> adds it.
/// </summary>
public class UserDataDislikeStore : ISnapshotReader
{
    // Technical constant: ids and names are passed to the database in chunks, so no statement grows with the
    // number of dislikes (SQLite accepts at most 32766 variables per statement).
    private const int ChunkSize = 500;

    private static readonly string _audioType = typeof(Audio).FullName!;
    private static readonly string _albumType = typeof(MusicAlbum).FullName!;
    private static readonly string _artistType = typeof(MusicArtist).FullName!;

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
    public async Task<DislikeSnapshot> ReadAsync(Guid userId, string scope, bool includeContainers, CancellationToken cancellationToken)
    {
        var scopeValue = ArtistDislikeScopes.Parse(scope);
        scope = scopeValue.ToString();
        var db = await _dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            // 1. The marks.
            var types = includeContainers ? new[] { _audioType, _albumType, _artistType } : new[] { _audioType };
            var marks = await db.UserData
                .AsNoTracking()
                .Where(d => d.UserId == userId && d.Rating != null && d.Rating < UserItemData.MinLikeValue && types.Contains(d.Item!.Type))
                .Select(d => new { d.ItemId, d.Item!.Type })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var songIds = marks.Where(m => m.Type == _audioType).Select(m => m.ItemId).Distinct().ToList();
            var albumIds = marks.Where(m => m.Type == _albumType).Select(m => m.ItemId).Distinct().ToList();
            var artistIds = marks.Where(m => m.Type == _artistType).Select(m => m.ItemId).Distinct().ToList();

            var albumSongs = new Dictionary<Guid, IReadOnlyCollection<Guid>>();
            var artistSongs = new Dictionary<Guid, IReadOnlyCollection<Guid>>();
            var twins = new Dictionary<Guid, Guid>();

            // 2. The songs of the disliked albums: every ancestor row of a song that names the album.
            if (albumIds.Count > 0)
            {
                var perAlbum = albumIds.ToDictionary(id => id, _ => new HashSet<Guid>());
                foreach (var chunk in albumIds.Chunk(ChunkSize))
                {
                    var rows = await db.AncestorIds
                        .AsNoTracking()
                        .Where(a => chunk.Contains(a.ParentItemId) && a.Item.Type == _audioType)
                        .Select(a => new { a.ParentItemId, a.ItemId })
                        .ToListAsync(cancellationToken)
                        .ConfigureAwait(false);
                    foreach (var row in rows)
                    {
                        perAlbum[row.ParentItemId].Add(row.ItemId);
                    }
                }

                foreach (var (id, songs) in perAlbum)
                {
                    albumSongs[id] = songs;
                }
            }

            // 3. The songs of the disliked artists, matched by clean name like the server's artist filter.
            if (artistIds.Count > 0)
            {
                await ReadArtistsAsync(db, artistIds, scopeValue, artistSongs, twins, cancellationToken).ConfigureAwait(false);
            }

            // 4. Favourites among the songs of containers are protected.
            var protectedIds = new HashSet<Guid>();
            if (albumSongs.Values.Any(s => s.Count > 0) || artistSongs.Values.Any(s => s.Count > 0))
            {
                var favourites = await db.UserData
                    .AsNoTracking()
                    .Where(d => d.UserId == userId && d.IsFavorite && d.Item!.Type == _audioType)
                    .Select(d => d.ItemId)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                var covered = albumSongs.Values.SelectMany(s => s).Concat(artistSongs.Values.SelectMany(s => s)).ToHashSet();
                protectedIds = favourites.Where(covered.Contains).ToHashSet();
            }

            // 5. The number of songs in the library: the filter plans its fetch size with the share of excluded songs.
            var librarySongs = await db.BaseItems
                .AsNoTracking()
                .CountAsync(e => e.Type == _audioType, cancellationToken)
                .ConfigureAwait(false);

            _logger.LogDebug(
                "Dislike: snapshot of {User}: {Songs} songs, {Albums} albums, {Artists} artists, {Protected} protected",
                userId,
                songIds.Count,
                albumSongs.Count,
                artistSongs.Count,
                protectedIds.Count);
            return new DislikeSnapshot(songIds, albumSongs, artistSongs, twins, protectedIds, scope, includeContainers) { LibrarySongCount = librarySongs };
        }
    }

    private static async Task ReadArtistsAsync(
        JellyfinDbContext db,
        List<Guid> artistIds,
        ArtistDislikeScope scope,
        Dictionary<Guid, IReadOnlyCollection<Guid>> artistSongs,
        Dictionary<Guid, Guid> twins,
        CancellationToken cancellationToken)
    {
        // a. Clean name of every rated artist.
        var rated = new List<(Guid Id, string Clean)>();
        foreach (var chunk in artistIds.Chunk(ChunkSize))
        {
            var rows = await db.BaseItems
                .AsNoTracking()
                .Where(e => chunk.Contains(e.Id))
                .Select(e => new { e.Id, e.CleanName })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            rated.AddRange(rows.Where(r => !string.IsNullOrEmpty(r.CleanName)).Select(r => (r.Id, r.CleanName!)));
        }

        if (rated.Count == 0)
        {
            return;
        }

        var ratedByName = rated.GroupBy(r => r.Clean, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(r => r.Id).OrderBy(id => id).ToList(), StringComparer.Ordinal);
        var cleanNames = ratedByName.Keys.ToList();
        var ratedSet = rated.Select(r => r.Id).ToHashSet();
        foreach (var (id, _) in rated)
        {
            artistSongs[id] = new HashSet<Guid>();
        }

        // b. Other artist items with the same names are twins of the rated one (the smallest id when several are rated).
        foreach (var chunk in cleanNames.Chunk(ChunkSize))
        {
            var rows = await db.BaseItems
                .AsNoTracking()
                .Where(e => e.Type == _artistType && chunk.Contains(e.CleanName!))
                .Select(e => new { e.Id, e.CleanName })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            foreach (var row in rows.Where(r => !ratedSet.Contains(r.Id) && r.CleanName is not null && ratedByName.ContainsKey(r.CleanName)))
            {
                twins[row.Id] = ratedByName[row.CleanName!][0];
            }
        }

        // c. Songs with an album artist or track artist value of that name.
        var anyTrackArtist = scope != ArtistDislikeScope.AlbumArtist;
        foreach (var chunk in cleanNames.Chunk(ChunkSize))
        {
            var rows = await db.ItemValuesMap
                .AsNoTracking()
                .Where(m => chunk.Contains(m.ItemValue.CleanValue)
                    && (m.ItemValue.Type == ItemValueType.AlbumArtist || (anyTrackArtist && m.ItemValue.Type == ItemValueType.Artist))
                    && m.Item.Type == _audioType)
                .Select(m => new { m.ItemId, m.ItemValue.Type, m.ItemValue.CleanValue, m.Item.Artists })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            // d. Decide in memory; the item values carry no order, the Artists column does.
            foreach (var row in rows)
            {
                if (!ArtistRule.Counts(row.Type == ItemValueType.AlbumArtist, row.CleanValue, row.Artists, scope))
                {
                    continue;
                }

                foreach (var id in ratedByName[row.CleanValue])
                {
                    ((HashSet<Guid>)artistSongs[id]).Add(row.ItemId);
                }
            }
        }
    }
}
