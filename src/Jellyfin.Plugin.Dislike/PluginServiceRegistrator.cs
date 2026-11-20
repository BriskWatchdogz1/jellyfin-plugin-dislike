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
        serviceCollection.AddSingleton<IDislikeStore, UserDataDislikeStore>();
        serviceCollection.AddSingleton<DislikeQueryFilter>();

        // A global MVC filter: it sees every action of the server and returns at once for all but the item
        // queries and Instant Mix.
        serviceCollection.Configure<MvcOptions>(options => options.Filters.AddService<DislikeQueryFilter>());

        // Startup filters run before Jellyfin's own pipeline, so the middleware can wrap the
        // static file response for index.html without touching files on disk.
        serviceCollection.AddTransient<IStartupFilter, ScriptInjectionStartupFilter>();
    }
}
