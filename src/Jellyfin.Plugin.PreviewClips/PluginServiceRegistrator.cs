using Jellyfin.Plugin.PreviewClips.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.PreviewClips;

/// <summary>Registers the plugin's services with Jellyfin.</summary>
public sealed class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<MovieStore>();
        serviceCollection.AddSingleton<MovieLibrary>();
        serviceCollection.AddSingleton<ClipService>();
        serviceCollection.AddSingleton<PreviewService>();
        serviceCollection.AddHostedService<NewMovieWatcher>();
    }
}
