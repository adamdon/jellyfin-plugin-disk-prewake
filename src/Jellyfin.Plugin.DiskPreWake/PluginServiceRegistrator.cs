using Jellyfin.Plugin.DiskPreWake.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.DiskPreWake;

/// <summary>
/// Registers Disk Pre-Wake services into Jellyfin's dependency injection container.
/// </summary>
public sealed class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton(TimeProvider.System);
        serviceCollection.AddSingleton<IDiskWakeReader, LinuxDiskWakeReader>();
        serviceCollection.AddSingleton<DiskWakeCoordinator>();
        serviceCollection.AddHostedService<DiskPreWakeHostedService>();
    }
}
