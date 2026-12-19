using Jellyfin.Plugin.Dislike.Filtering;
using Jellyfin.Plugin.Dislike.Services;
using Jellyfin.Plugin.Dislike.Web;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Dislike;

/// <summary>
/// Registers the plugin's services with the server's DI container.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<SnapshotCache>();
        serviceCollection.AddSingleton<CacheInvalidator>();
        serviceCollection.AddSingleton<ISnapshotReader, UserDataDislikeStore>();
        serviceCollection.AddSingleton<IDislikeStore, CachedDislikeStore>();
        serviceCollection.AddSingleton<IItemKindLookup, LibraryItemKindLookup>();
        serviceCollection.AddSingleton<DislikeQueryFilter>();
        serviceCollection.AddSingleton<IUserDataEditor, UserDataEditor>();
        serviceCollection.AddSingleton<ExclusivityFilter>();

        // Global MVC filters: they see every action of the server and return at once for all but the item
        // queries, Instant Mix and the favourite/rating/user data endpoints.
        serviceCollection.Configure<MvcOptions>(options =>
        {
            options.Filters.AddService<DislikeQueryFilter>();
            options.Filters.AddService<ExclusivityFilter>();
        });

        // Startup filters run before Jellyfin's own pipeline, so the middleware can wrap the
        // static file response for index.html without touching files on disk.
        serviceCollection.AddTransient<IStartupFilter, ScriptInjectionStartupFilter>();
    }
}
