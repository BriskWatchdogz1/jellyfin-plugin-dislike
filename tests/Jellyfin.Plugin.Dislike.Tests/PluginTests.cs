using Xunit;

namespace Jellyfin.Plugin.Dislike.Tests;

public class PluginTests
{
    [Fact]
    public void PluginIdAndNameAreStable()
    {
        Assert.Equal("968212e9-28f7-4d40-bbfa-6333d8e1cfac", Plugin.PluginId);
        var type = typeof(Plugin);
        Assert.Equal("Jellyfin.Plugin.Dislike", type.Namespace);
        Assert.Equal("Jellyfin.Plugin.Dislike", type.Assembly.GetName().Name);
    }
}
