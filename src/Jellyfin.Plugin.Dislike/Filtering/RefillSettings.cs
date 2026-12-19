using System;
using Jellyfin.Plugin.Dislike.Configuration;

namespace Jellyfin.Plugin.Dislike.Filtering;

/// <summary>
/// The tunables of the filter after the query, clamped to sensible ranges (decision D24).
/// </summary>
/// <param name="MarginPercent">Percent more songs than needed.</param>
/// <param name="MarginMinimum">Songs added to the number fetched.</param>
/// <param name="MaxRounds">Maximum number of fetch rounds, the first included.</param>
/// <param name="MaxExcludedShare">Largest share of excluded songs the first fetch plans for.</param>
public sealed record RefillSettings(int MarginPercent, int MarginMinimum, int MaxRounds, double MaxExcludedShare)
{
    /// <summary>
    /// Reads the settings and clamps them.
    /// </summary>
    /// <param name="config">Plugin configuration.</param>
    /// <returns>The clamped settings.</returns>
    public static RefillSettings From(PluginConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var share = double.IsNaN(config.MaxExpectedExcludedShare) ? 0.9 : config.MaxExpectedExcludedShare;
        return new RefillSettings(
            Math.Clamp(config.FetchMarginPercent, 0, 1000),
            Math.Clamp(config.FetchMarginMinimum, 0, 10000),
            Math.Clamp(config.MaxFetchRounds, 1, 10),
            Math.Clamp(share, 0.0, 0.99));
    }
}
