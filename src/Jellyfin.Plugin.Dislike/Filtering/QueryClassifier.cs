using System;
using System.Linq;
using Jellyfin.Plugin.Dislike.Configuration;

namespace Jellyfin.Plugin.Dislike.Filtering;

/// <summary>
/// Decides which item queries leave out the caller's disliked songs (decision D5).
/// </summary>
public static class QueryClassifier
{
    /// <summary>
    /// Never for explicit picks (ids) or searches. R1: a random sort order, for every client.
    /// R2: the signature of the web player's queue requests (MediaSources requested, no total) from a configured client.
    /// </summary>
    /// <param name="facts">Facts of the query.</param>
    /// <param name="config">Plugin settings.</param>
    /// <returns>True when disliked songs must be excluded.</returns>
    public static bool ShouldExclude(ItemsQueryFacts facts, PluginConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(config);

        if (facts.HasIds || facts.HasSearchTerm)
        {
            return false;
        }

        if (config.FilterRandomQueries && facts.SortsRandom)
        {
            return true;
        }

        if (config.FilterQueueQueries && facts.WantsMediaSources && !facts.EnableTotalRecordCount)
        {
            var clients = config.QueueQueryClients ?? [];
            return clients.Length == 0
                || (facts.Client is not null && clients.Any(c => string.Equals(c, facts.Client, StringComparison.OrdinalIgnoreCase)));
        }

        return false;
    }
}
