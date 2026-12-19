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
/// <remarks>
/// The properties <see cref="ParentId"/>, <see cref="AlbumIds"/> and <see cref="ArtistIds"/> tell which album or
/// artist a request names itself (rule X5).
/// </remarks>
public sealed record ItemsQueryFacts(
    bool HasIds,
    bool HasSearchTerm,
    bool SortsRandom,
    bool WantsMediaSources,
    bool EnableTotalRecordCount,
    string? Client)
{
    /// <summary>Gets the argument <c>parentId</c>.</summary>
    public Guid? ParentId { get; init; }

    /// <summary>Gets a value indicating whether <c>includeItemTypes</c> or <c>mediaTypes</c> is set without songs (video, books).</summary>
    public bool ExcludesSongs { get; init; }

    /// <summary>Gets the argument <c>limit</c>.</summary>
    public int? Limit { get; init; }

    /// <summary>Gets the argument <c>startIndex</c> (0 when not set).</summary>
    public int StartIndex { get; init; }

    /// <summary>Gets the argument <c>albumIds</c>.</summary>
    public IReadOnlyList<Guid> AlbumIds { get; init; } = [];

    /// <summary>Gets the union of the arguments <c>artistIds</c>, <c>albumArtistIds</c> and <c>contributingArtistIds</c>.</summary>
    public IReadOnlyList<Guid> ArtistIds { get; init; } = [];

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
            Client: client)
        {
            ExcludesSongs = ExcludesAudio(Get<BaseItemKind[]>(args, "includeItemTypes"), Get<MediaType[]>(args, "mediaTypes")),
            Limit = args.TryGetValue("limit", out var limit) && limit is int l ? l : null,
            StartIndex = args.TryGetValue("startIndex", out var start) && start is int s && s > 0 ? s : 0,
            ParentId = args.TryGetValue("parentId", out var parent) && parent is Guid parentId && parentId != Guid.Empty ? parentId : null,
            AlbumIds = Get<Guid[]>(args, "albumIds") ?? [],
            ArtistIds = (Get<Guid[]>(args, "artistIds") ?? [])
                .Concat(Get<Guid[]>(args, "albumArtistIds") ?? [])
                .Concat(Get<Guid[]>(args, "contributingArtistIds") ?? [])
                .Distinct()
                .ToArray()
        };
    }

    private static bool ExcludesAudio(BaseItemKind[]? types, MediaType[]? mediaTypes)
    {
        return (types is { Length: > 0 } && !types.Contains(BaseItemKind.Audio))
            || (mediaTypes is { Length: > 0 } && !mediaTypes.Contains(MediaType.Audio));
    }

    private static T? Get<T>(IDictionary<string, object?> args, string name)
        where T : class
    {
        return args.TryGetValue(name, out var value) ? value as T : null;
    }
}
