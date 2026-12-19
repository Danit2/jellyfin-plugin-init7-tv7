using Jellyfin.Plugin.Init7Tv7.Api;
using Jellyfin.Plugin.Init7Tv7.Catalog;
using Jellyfin.Plugin.Init7Tv7.Epg;
using Jellyfin.Plugin.Init7Tv7.LiveTv;
using Jellyfin.Plugin.Init7Tv7.Streaming;
using Jellyfin.Plugin.Init7Tv7.Updates;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Events.Updates;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Init7Tv7;

/// <summary>
/// Registers the plugin's services with Jellyfin.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<Init7ApiClient>();
        serviceCollection.AddSingleton<ChannelCatalog>();
        serviceCollection.AddSingleton<EpgStore>();
        serviceCollection.AddSingleton<PictureStore>();
        serviceCollection.AddSingleton<ReceiverManager>();
        serviceCollection.AddSingleton<MediaInfoService>();

        serviceCollection.AddSingleton<ITunerHost, Init7TunerHost>();
        serviceCollection.AddSingleton<IListingsProvider, Init7GuideProvider>();

        serviceCollection.AddSingleton<LiveTvSetupService>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<LiveTvSetupService>());

        // Jellyfin needs a restart to load a new plugin version; this tells the administrators and can restart when idle.
        serviceCollection.AddSingleton<UpdateMonitor>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<UpdateMonitor>());
        serviceCollection.AddScoped<IEventConsumer<PluginUpdatedEventArgs>, PluginUpdateConsumer>();
        serviceCollection.AddScoped<IEventConsumer<PluginInstalledEventArgs>, PluginUpdateConsumer>();
    }
}
