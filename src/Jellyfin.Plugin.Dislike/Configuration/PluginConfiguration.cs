using System;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Dislike.Configuration;

/// <summary>
/// Plugin configuration. Every tunable lives here; nothing is hard-coded elsewhere.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets a value indicating whether the web client script is injected into index.html.
    /// </summary>
    public bool InjectClientScript { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether item queries sorted by "Random" leave out disliked songs (rule R1).
    /// </summary>
    public bool FilterRandomQueries { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the web player's queue requests leave out disliked songs (rule R2).
    /// </summary>
    public bool FilterQueueQueries { get; set; } = true;

    /// <summary>
    /// Gets or sets the client names rule R2 applies to. An empty list matches every client.
    /// </summary>
    public string[] QueueQueryClients { get; set; } = ["Jellyfin Web"];

    /// <summary>
    /// Gets or sets a value indicating whether Instant Mix results leave out disliked songs.
    /// </summary>
    public bool FilterInstantMix { get; set; } = true;

    /// <summary>
    /// Gets or sets the upper bound of ids added to one query.
    /// </summary>
    public int MaxExcludedItems { get; set; } = 5000;

    /// <summary>
    /// Gets or sets a value indicating whether the thumbs-down button is shown next to the heart.
    /// </summary>
    public bool ShowButtons { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the context menu gets a dislike entry.
    /// </summary>
    public bool ShowMenuEntry { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the web client removes a disliked next entry from the queue.
    /// </summary>
    public bool EnableQueueGuard { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether disliking the playing track skips to the next one.
    /// </summary>
    public bool SkipCurrentOnDislike { get; set; } = true;
}
