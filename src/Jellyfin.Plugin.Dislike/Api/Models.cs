using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Dislike.Api;

/// <summary>
/// Settings the web client needs.
/// </summary>
public class ClientConfigDto
{
    /// <summary>Gets or sets the plugin version.</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether buttons are shown.</summary>
    public bool ShowButtons { get; set; }

    /// <summary>Gets or sets a value indicating whether the menu entry is shown.</summary>
    public bool ShowMenuEntry { get; set; }

    /// <summary>Gets or sets a value indicating whether the queue guard is active.</summary>
    public bool EnableQueueGuard { get; set; }

    /// <summary>Gets or sets a value indicating whether disliking the playing track skips it.</summary>
    public bool SkipCurrentOnDislike { get; set; }
}

/// <summary>
/// The songs a user disliked.
/// </summary>
public class DislikedItemsDto
{
    /// <summary>Gets or sets the song ids.</summary>
    public IReadOnlyList<Guid> ItemIds { get; set; } = [];
}
