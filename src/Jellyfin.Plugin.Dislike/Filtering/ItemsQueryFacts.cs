using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using MediaBrowser.Model.Querying;

namespace Jellyfin.Plugin.Dislike.Filtering;

/// <summary>
/// What the classifier needs to know about an item query.
/// </summary>
/// <param name="HasIds">The query names explicit item ids.</param>
/// <param name="HasSearchTerm">The query has a search term.</param>
/// <param name="SortsRandom">Random is among the sort keys.</param>
/// <param name="WantsMediaSources">The fields include MediaSources.</param>
/// <param name="EnableTotalRecordCount">The query asks for a total (the server default is true).</param>
/// <param name="Client">The client name of the caller.</param>
public sealed record ItemsQueryFacts(
    bool HasIds,
    bool HasSearchTerm,
    bool SortsRandom,
    bool WantsMediaSources,
    bool EnableTotalRecordCount,
    string? Client)
{
    /// <summary>
    /// Reads the facts from the arguments of an MVC action. A missing or differently typed argument counts as "not set".
    /// </summary>
    /// <param name="args">Action arguments by parameter name.</param>
    /// <param name="client">Client name of the caller.</param>
    /// <returns>The facts.</returns>
    public static ItemsQueryFacts FromActionArguments(IDictionary<string, object?> args, string? client)
    {
        ArgumentNullException.ThrowIfNull(args);

        var ids = Get<Guid[]>(args, "ids");
        var searchTerm = Get<string>(args, "searchTerm");
        var sortBy = Get<ItemSortBy[]>(args, "sortBy");
        var fields = Get<ItemFields[]>(args, "fields");
        return new ItemsQueryFacts(
            HasIds: ids is { Length: > 0 },
            HasSearchTerm: !string.IsNullOrWhiteSpace(searchTerm),
            SortsRandom: sortBy is not null && sortBy.Contains(ItemSortBy.Random),
            WantsMediaSources: fields is not null && fields.Contains(ItemFields.MediaSources),
            EnableTotalRecordCount: args.TryGetValue("enableTotalRecordCount", out var total) && total is bool flag ? flag : true,
            Client: client);
    }

    private static T? Get<T>(IDictionary<string, object?> args, string name)
        where T : class
    {
        return args.TryGetValue(name, out var value) ? value as T : null;
    }
}
