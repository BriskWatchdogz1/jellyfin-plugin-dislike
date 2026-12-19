using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Querying;

namespace Jellyfin.Plugin.Dislike.Filtering;

/// <summary>
/// Fetches one more round of a filtered query: the rows from <c>StartIndex</c> on, at most <c>Limit</c> of them.
/// Returns null when the round cannot be fetched.
/// </summary>
/// <param name="StartIndex">The start index of the round.</param>
/// <param name="Limit">The limit of the round.</param>
/// <returns>The result of the round, or null.</returns>
public delegate Task<QueryResult<BaseItemDto>?> RefillFetch(int StartIndex, int Limit);

/// <summary>
/// What a filtered query returns.
/// </summary>
/// <param name="Items">The kept items, cut to the requested limit.</param>
/// <param name="Total">The total to report, or null to leave the server's value.</param>
/// <param name="Rounds">Number of fetch rounds the query needed, the first included.</param>
public sealed record RefillOutcome(IReadOnlyList<BaseItemDto> Items, int? Total, int Rounds);

/// <summary>
/// The pure logic of the filter after the query (decision D24): sizes of the rounds, when to stop, the total.
/// </summary>
public static class RefillRunner
{
    /// <summary>
    /// Size of the first round: the requested limit, a margin, and the share of excluded songs the library has.
    /// </summary>
    /// <param name="limit">The requested limit.</param>
    /// <param name="excludedCount">Number of excluded songs.</param>
    /// <param name="librarySongs">Number of songs in the library (0 when unknown).</param>
    /// <param name="settings">The settings.</param>
    /// <returns>The limit to ask the server for.</returns>
    public static int FirstLimit(int limit, int excludedCount, int librarySongs, RefillSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var share = librarySongs > 0 ? Math.Min((double)excludedCount / librarySongs, settings.MaxExcludedShare) : 0.0;
        return Cap(Math.Ceiling(Math.Round(limit * (1.0 + (settings.MarginPercent / 100.0)) / (1.0 - share), 6)) + settings.MarginMinimum);
    }

    /// <summary>
    /// Size of a further round: what is missing, divided by the share kept so far, with the margin.
    /// </summary>
    /// <param name="missing">Songs still missing.</param>
    /// <param name="fetched">Items fetched so far.</param>
    /// <param name="kept">Items kept so far.</param>
    /// <param name="previousSize">Size of the previous round.</param>
    /// <param name="settings">The settings.</param>
    /// <returns>The limit to ask the server for.</returns>
    public static int NextLimit(int missing, int fetched, int kept, int previousSize, RefillSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (kept <= 0 || fetched <= 0)
        {
            return Cap(2.0 * Math.Max(previousSize, 1));
        }

        var share = (double)kept / fetched;
        return Cap(Math.Ceiling(Math.Round(missing / share * (1.0 + (settings.MarginPercent / 100.0)), 6)) + settings.MarginMinimum);
    }

    /// <summary>
    /// Removes the excluded songs from the first round and fetches further rounds while songs are missing.
    /// Never throws: when a further round fails or returns nothing usable, the items kept so far are returned.
    /// </summary>
    /// <param name="first">The result of the first round.</param>
    /// <param name="askedFirst">The limit the first round was asked for (null: no limit).</param>
    /// <param name="limit">The limit the client asked for (null: no limit).</param>
    /// <param name="startIndex">The start index the client asked for.</param>
    /// <param name="wantTotal">Whether the client asked for the total.</param>
    /// <param name="random">Whether the order is random.</param>
    /// <param name="excluded">The excluded song ids.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="fetch">Fetches a further round.</param>
    /// <returns>The kept items and the total.</returns>
    public static async Task<RefillOutcome> RunAsync(
        QueryResult<BaseItemDto> first,
        int? askedFirst,
        int? limit,
        int startIndex,
        bool wantTotal,
        bool random,
        ISet<Guid> excluded,
        RefillSettings settings,
        RefillFetch fetch)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(excluded);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(fetch);

        var kept = new List<BaseItemDto>();
        var seen = new HashSet<Guid>();
        var removedIds = new HashSet<Guid>();
        var fetched = 0;

        void Take(IReadOnlyList<BaseItemDto>? items)
        {
            foreach (var item in items ?? [])
            {
                fetched++;
                if (excluded.Contains(item.Id))
                {
                    removedIds.Add(item.Id);
                }
                else if (!random || seen.Add(item.Id))
                {
                    kept.Add(item);
                }
            }
        }

        Take(first.Items);
        var exhausted = askedFirst is null || fetched < askedFirst.Value;
        var round = 1;
        var previousSize = askedFirst ?? 0;
        while (limit is { } wanted && kept.Count < wanted && !exhausted && round < settings.MaxRounds)
        {
            round++;
            var size = NextLimit(wanted - kept.Count, fetched, kept.Count, previousSize, settings);
            var next = random ? startIndex : startIndex + fetched;
            QueryResult<BaseItemDto>? result;
            try
            {
                result = await fetch(next, size).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // A failing further round returns what was kept so far.
            catch (Exception)
#pragma warning restore CA1031
            {
                result = null;
            }

            if (result?.Items is null)
            {
                break;
            }

            var before = fetched;
            Take(result.Items);
            exhausted = fetched - before < size;
            previousSize = size;
        }

        var keptAll = kept.Count;
        if (limit is { } cut && kept.Count > cut)
        {
            kept = kept.GetRange(0, cut);
        }

        int? total = null;
        if (wantTotal)
        {
            total = !random && exhausted
                ? startIndex + keptAll
                : Math.Max(first.TotalRecordCount - removedIds.Count, startIndex + kept.Count);
        }

        return new RefillOutcome(kept, total, round);
    }

    private static int Cap(double value) => value >= int.MaxValue / 2 ? int.MaxValue / 2 : (int)value;
}
