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
    public void MergeKeepsExistingAndRemovesDuplicates()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        Assert.Equal([a, b, c], ExcludeList.Merge([a, b], [b, c, c]));
        Assert.Equal([b], ExcludeList.Merge(null, [b, b]));
        Assert.Empty(ExcludeList.Merge(null, []));
    }
}
