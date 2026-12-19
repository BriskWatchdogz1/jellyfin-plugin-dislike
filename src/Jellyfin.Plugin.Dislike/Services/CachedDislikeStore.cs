using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Dislike.Configuration;

namespace Jellyfin.Plugin.Dislike.Services;

/// <summary>
/// The store the plugin uses: a per-user snapshot cache in front of the database reader.
/// </summary>
public class CachedDislikeStore : IDislikeStore
{
    private readonly SnapshotCache _cache;
    private readonly ISnapshotReader _reader;
    private readonly Func<PluginConfiguration> _config;

    /// <summary>
    /// Initializes a new instance of the <see cref="CachedDislikeStore"/> class.
    /// </summary>
    /// <param name="cache">Snapshot cache.</param>
    /// <param name="reader">Database reader.</param>
    /// <param name="invalidator">Taken so that it exists, and therefore subscribes to the server's events, as soon as the store is used.</param>
    public CachedDislikeStore(SnapshotCache cache, ISnapshotReader reader, CacheInvalidator invalidator)
        : this(cache, reader, () => Plugin.Instance?.Configuration ?? new PluginConfiguration())
    {
        ArgumentNullException.ThrowIfNull(invalidator);
    }

    internal CachedDislikeStore(SnapshotCache cache, ISnapshotReader reader, Func<PluginConfiguration> config)
    {
        _cache = cache;
        _reader = reader;
        _config = config;
    }

    /// <inheritdoc />
    public async Task<DislikeSnapshot> GetSnapshotAsync(Guid userId, CancellationToken cancellationToken)
    {
        var config = _config();
        var scope = ArtistDislikeScopes.Parse(config.ArtistDislikeScope).ToString();
        var containers = config.DislikeAlbumsAndArtists;
        var maxAge = TimeSpan.FromSeconds(Math.Max(0, config.SnapshotCacheSeconds));
        if (_cache.TryGet(userId, maxAge, scope, containers, out var cached))
        {
            return cached;
        }

        var generation = _cache.Generation;
        var snapshot = await _reader.ReadAsync(userId, scope, containers, cancellationToken).ConfigureAwait(false);
        _cache.Store(userId, snapshot, generation);
        return snapshot;
    }
}
