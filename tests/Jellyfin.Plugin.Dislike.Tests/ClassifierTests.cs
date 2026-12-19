using System;
using System.Collections.Generic;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.Dislike.Configuration;
using Jellyfin.Plugin.Dislike.Filtering;
using MediaBrowser.Model.Querying;
using Xunit;

namespace Jellyfin.Plugin.Dislike.Tests;

public class ClassifierTests
{
    private static readonly ItemsQueryFacts _none = new(false, false, false, false, true, "Jellyfin Web");
    private static readonly ItemsQueryFacts _queue = _none with { WantsMediaSources = true, EnableTotalRecordCount = false };
    private static readonly ItemsQueryFacts _random = _none with { SortsRandom = true };

    [Fact]
    public void DisplayQueryIsNotFiltered() => Assert.False(QueryClassifier.ShouldExclude(_none, new PluginConfiguration()));

    [Fact]
    public void IdsAndSearchNeverFilter()
    {
        var config = new PluginConfiguration();
        Assert.False(QueryClassifier.ShouldExclude(_random with { HasIds = true }, config));
        Assert.False(QueryClassifier.ShouldExclude(_random with { HasSearchTerm = true }, config));
        Assert.False(QueryClassifier.ShouldExclude(_queue with { HasIds = true }, config));
        Assert.False(QueryClassifier.ShouldExclude(_queue with { HasSearchTerm = true }, config));
    }

    [Fact]
    public void RandomSortFiltersForEveryClientUnlessSwitchedOff()
    {
        Assert.True(QueryClassifier.ShouldExclude(_random, new PluginConfiguration()));
        Assert.True(QueryClassifier.ShouldExclude(_random with { Client = null }, new PluginConfiguration()));
        Assert.True(QueryClassifier.ShouldExclude(_random with { Client = "Finamp" }, new PluginConfiguration()));
        Assert.False(QueryClassifier.ShouldExclude(_random, new PluginConfiguration { FilterRandomQueries = false }));
    }

    [Theory]
    [InlineData("Jellyfin Web", true)]
    [InlineData("jellyfin web", true)]
    [InlineData("Finamp", false)]
    [InlineData(null, false)]
    public void QueueSignatureMatchesConfiguredClientsOnly(string? client, bool expected)
    {
        Assert.Equal(expected, QueryClassifier.ShouldExclude(_queue with { Client = client }, new PluginConfiguration()));
    }

    [Fact]
    public void EmptyClientListMatchesEveryClient()
    {
        var config = new PluginConfiguration { QueueQueryClients = [] };
        Assert.True(QueryClassifier.ShouldExclude(_queue with { Client = "Finamp" }, config));
        Assert.True(QueryClassifier.ShouldExclude(_queue with { Client = null }, config));
    }

    [Fact]
    public void QueueSignatureNeedsMediaSourcesAndNoTotal()
    {
        var config = new PluginConfiguration();
        Assert.False(QueryClassifier.ShouldExclude(_queue with { EnableTotalRecordCount = true }, config));
        Assert.False(QueryClassifier.ShouldExclude(_queue with { WantsMediaSources = false }, config));
        Assert.False(QueryClassifier.ShouldExclude(_queue, new PluginConfiguration { FilterQueueQueries = false }));
    }

    [Fact]
    public void FactsFromArguments()
    {
        var id = Guid.NewGuid();
        var args = new Dictionary<string, object?>
        {
            ["ids"] = new[] { id },
            ["searchTerm"] = "x",
            ["sortBy"] = new[] { ItemSortBy.SortName, ItemSortBy.Random },
            ["fields"] = new[] { ItemFields.Chapters, ItemFields.MediaSources },
            ["enableTotalRecordCount"] = false
        };
        var facts = ItemsQueryFacts.FromActionArguments(args, "C");
        Assert.True(facts.HasIds);
        Assert.True(facts.HasSearchTerm);
        Assert.True(facts.SortsRandom);
        Assert.True(facts.WantsMediaSources);
        Assert.False(facts.EnableTotalRecordCount);
        Assert.Equal("C", facts.Client);
    }

    [Fact]
    public void FactsFromMissingNullAndWronglyTypedArguments()
    {
        var empty = ItemsQueryFacts.FromActionArguments(new Dictionary<string, object?>(), null);
        Assert.Equal(new ItemsQueryFacts(false, false, false, false, true, null), empty);

        var odd = ItemsQueryFacts.FromActionArguments(new Dictionary<string, object?>
        {
            ["ids"] = null,
            ["searchTerm"] = 5,
            ["sortBy"] = "Random",
            ["fields"] = new[] { 1, 2 },
            ["enableTotalRecordCount"] = "false"
        }, "C");
        Assert.Equal(new ItemsQueryFacts(false, false, false, false, true, "C"), odd);

        var blank = ItemsQueryFacts.FromActionArguments(new Dictionary<string, object?> { ["ids"] = Array.Empty<Guid>(), ["searchTerm"] = "  " }, null);
        Assert.False(blank.HasIds);
        Assert.False(blank.HasSearchTerm);
    }

    [Fact]
    public void FactsReadLimitStartIndexAndWhetherSongsAreOutOfScope()
    {
        var plain = ItemsQueryFacts.FromActionArguments(new Dictionary<string, object?> { ["limit"] = 30, ["startIndex"] = 4 }, null);
        Assert.Equal(30, plain.Limit);
        Assert.Equal(4, plain.StartIndex);
        Assert.False(plain.ExcludesSongs);
        var none = ItemsQueryFacts.FromActionArguments(new Dictionary<string, object?> { ["limit"] = null }, null);
        Assert.Null(none.Limit);
        Assert.Equal(0, none.StartIndex);
        var video = ItemsQueryFacts.FromActionArguments(new Dictionary<string, object?> { ["includeItemTypes"] = new[] { Jellyfin.Data.Enums.BaseItemKind.Movie } }, null);
        Assert.True(video.ExcludesSongs);
        var audio = ItemsQueryFacts.FromActionArguments(new Dictionary<string, object?> { ["mediaTypes"] = new[] { Jellyfin.Data.Enums.MediaType.Audio } }, null);
        Assert.False(audio.ExcludesSongs);
        var videoMedia = ItemsQueryFacts.FromActionArguments(new Dictionary<string, object?> { ["mediaTypes"] = new[] { Jellyfin.Data.Enums.MediaType.Video } }, null);
        Assert.True(videoMedia.ExcludesSongs);
    }

    [Fact]
    public void FactsReadParentAlbumsAndTheUnionOfArtistArguments()
    {
        Guid parent = Guid.NewGuid(), album = Guid.NewGuid(), a1 = Guid.NewGuid(), a2 = Guid.NewGuid(), a3 = Guid.NewGuid();
        var args = new Dictionary<string, object?>
        {
            ["parentId"] = parent,
            ["albumIds"] = new[] { album },
            ["artistIds"] = new[] { a1, a2 },
            ["albumArtistIds"] = new[] { a2 },
            ["contributingArtistIds"] = new[] { a3 }
        };
        var facts = ItemsQueryFacts.FromActionArguments(args, "x");
        Assert.Equal(parent, facts.ParentId);
        Assert.Equal([album], facts.AlbumIds);
        Assert.Equal([a1, a2, a3], facts.ArtistIds);
    }

    [Fact]
    public void MissingOrWronglyTypedContainerArgumentsAreEmpty()
    {
        var facts = ItemsQueryFacts.FromActionArguments(new Dictionary<string, object?> { ["parentId"] = "x", ["albumIds"] = 5, ["artistIds"] = null }, null);
        Assert.Null(facts.ParentId);
        Assert.Empty(facts.AlbumIds);
        Assert.Empty(facts.ArtistIds);
        Assert.Null(ItemsQueryFacts.FromActionArguments(new Dictionary<string, object?> { ["parentId"] = Guid.Empty }, null).ParentId);
    }
}
