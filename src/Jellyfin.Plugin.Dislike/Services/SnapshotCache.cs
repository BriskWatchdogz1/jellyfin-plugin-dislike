using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Dislike.Services;

/// <summary>
/// Per-user cache of <see cref="DislikeSnapshot"/>. Pure: the clock is injected. A global generation counter lets a
/// read that raced with an invalidation be used once but not kept.
/// </summary>
public class SnapshotCache
{
    private readonly object _lock = new();
    private readonly Dictionary<Guid, (DislikeSnapshot Snapshot, DateTime LoadedAt)> _entries = [];
    private readonly Func<DateTime> _now;
    private long _generation;

    /// <summary>
    /// Initializes a new instance of the <see cref="SnapshotCache"/> class.
    /// </summary>
    public SnapshotCache()
        : this(() => DateTime.UtcNow)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SnapshotCache"/> class.
    /// </summary>
    /// <param name="now">Clock.</param>
    public SnapshotCache(Func<DateTime> now)
    {
        _now = now;
    }

    /// <summary>
    /// Gets the generation, raised by every invalidation.
    /// </summary>
    public long Generation
    {
        get
        {
            lock (_lock)
            {
                return _generation;
            }
        }
    }

    /// <summary>
    /// Looks up a snapshot younger than <paramref name="maxAge"/> that was built with the same settings.
    /// </summary>
    /// <param name="userId">User id.</param>
    /// <param name="maxAge">Maximum age; zero or less never hits.</param>
    /// <param name="scope">Current scope setting.</param>
    /// <param name="includeContainers">Current container switch.</param>
    /// <param name="snapshot">The snapshot on a hit.</param>
    /// <returns>True on a hit.</returns>
    public bool TryGet(Guid userId, TimeSpan maxAge, string scope, bool includeContainers, out DislikeSnapshot snapshot)
    {
        snapshot = null!;
        if (maxAge <= TimeSpan.Zero)
        {
            return false;
        }

        lock (_lock)
        {
            if (_entries.TryGetValue(userId, out var entry)
                && _now() - entry.LoadedAt < maxAge
                && string.Equals(entry.Snapshot.Scope, scope, StringComparison.Ordinal)
                && entry.Snapshot.IncludesContainers == includeContainers)
            {
                snapshot = entry.Snapshot;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Keeps a snapshot, unless an invalidation happened since the read started.
    /// </summary>
    /// <param name="userId">User id.</param>
    /// <param name="snapshot">The snapshot.</param>
    /// <param name="generationAtStart">The generation seen before the read began.</param>
    public void Store(Guid userId, DislikeSnapshot snapshot, long generationAtStart)
    {
        lock (_lock)
        {
            if (generationAtStart == _generation)
            {
                _entries[userId] = (snapshot, _now());
            }
        }
    }

    /// <summary>
    /// Forgets the snapshot of one user.
    /// </summary>
    /// <param name="userId">User id.</param>
    public void InvalidateUser(Guid userId)
    {
        lock (_lock)
        {
            _entries.Remove(userId);
            _generation++;
        }
    }

    /// <summary>
    /// Forgets every snapshot.
    /// </summary>
    public void InvalidateAll()
    {
        lock (_lock)
        {
            _entries.Clear();
            _generation++;
        }
    }
}
