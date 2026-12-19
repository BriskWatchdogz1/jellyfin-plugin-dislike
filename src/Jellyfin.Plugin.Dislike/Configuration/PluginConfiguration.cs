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
    /// Gets or sets how many percent more songs than requested a filtered query fetches (clamped to 0..1000 in code).
    /// </summary>
    public int FetchMarginPercent { get; set; } = 10;

    /// <summary>
    /// Gets or sets how many songs are added to the number a filtered query fetches (clamped to 0..10000 in code).
    /// </summary>
    public int FetchMarginMinimum { get; set; } = 10;

    /// <summary>
    /// Gets or sets the maximum number of fetch rounds of one filtered query (clamped to 1..10 in code).
    /// </summary>
    public int MaxFetchRounds { get; set; } = 4;

    /// <summary>
    /// Gets or sets the largest share of excluded songs the first fetch plans for (clamped to 0..0.99 in code).
    /// </summary>
    public double MaxExpectedExcludedShare { get; set; } = 0.9;

    /// <summary>
    /// Gets or sets a value indicating whether dislikes of albums and artists take effect.
    /// </summary>
    public bool DislikeAlbumsAndArtists { get; set; } = true;

    /// <summary>
    /// Gets or sets which songs a disliked artist covers: AlbumArtist, AlbumOrMainArtist or AnyArtist.
    /// </summary>
    public string ArtistDislikeScope { get; set; } = "AlbumOrMainArtist";

    /// <summary>
    /// Gets or sets a value indicating whether playing a disliked album or artist on purpose (play, shuffle, queue on
    /// its own page, card or menu) plays it; songs disliked one by one stay out.
    /// </summary>
    public bool ExplicitPlayIgnoresAlbumArtistDislike { get; set; } = true;

    /// <summary>
    /// Gets or sets the maximum age in seconds of the per-user snapshot of dislikes; 0 reads on every use.
    /// </summary>
    public int SnapshotCacheSeconds { get; set; } = 300;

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
