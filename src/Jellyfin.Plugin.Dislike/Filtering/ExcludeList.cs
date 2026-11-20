using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.Dislike.Filtering;

/// <summary>
/// Combines the query's own excluded ids with the disliked ids.
/// </summary>
public static class ExcludeList
{
    /// <summary>
    /// Builds the union without duplicates; existing entries come first.
    /// </summary>
    /// <param name="existing">The excluded ids the request already carries.</param>
    /// <param name="disliked">The disliked ids.</param>
    /// <returns>The merged array.</returns>
    public static Guid[] Merge(Guid[]? existing, IReadOnlyList<Guid> disliked)
    {
        ArgumentNullException.ThrowIfNull(disliked);
        return (existing ?? []).Concat(disliked).Distinct().ToArray();
    }
}
