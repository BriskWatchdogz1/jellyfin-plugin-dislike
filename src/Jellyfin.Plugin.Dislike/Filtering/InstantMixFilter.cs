using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;

namespace Jellyfin.Plugin.Dislike.Filtering;

/// <summary>
/// Removes disliked songs from an Instant Mix result (decision D6).
/// </summary>
public static class InstantMixFilter
{
    /// <summary>
    /// Removes disliked entries, except a first entry equal to the seed (the user picked it), applies the limit
    /// afterwards and sets the total to the number of entries returned.
    /// </summary>
    /// <param name="result">The result, changed in place.</param>
    /// <param name="disliked">Ids the caller disliked.</param>
    /// <param name="seedId">Id of the item the mix was requested for, if any.</param>
    /// <param name="limit">The limit of the request, applied after filtering.</param>
    public static void Apply(QueryResult<BaseItemDto> result, ISet<Guid> disliked, Guid? seedId, int? limit)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(disliked);

        IEnumerable<BaseItemDto> items = result.Items ?? [];
        var kept = new List<BaseItemDto>();
        var first = true;
        foreach (var item in items)
        {
            var isSeed = first && seedId.HasValue && item.Id.Equals(seedId.Value);
            first = false;
            if (isSeed || !disliked.Contains(item.Id))
            {
                kept.Add(item);
            }
        }

        if (limit is > 0 && kept.Count > limit.Value)
        {
            kept = kept.Take(limit.Value).ToList();
        }

        result.Items = kept;
        result.TotalRecordCount = kept.Count;
    }
}
