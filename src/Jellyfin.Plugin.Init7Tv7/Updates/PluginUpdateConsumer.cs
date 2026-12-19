using System.Threading.Tasks;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Events.Updates;

namespace Jellyfin.Plugin.Init7Tv7.Updates;

/// <summary>
/// Receives Jellyfin's events about installed and updated plugins and passes them to the
/// <see cref="UpdateMonitor"/>.
/// </summary>
public sealed class PluginUpdateConsumer : IEventConsumer<PluginUpdatedEventArgs>, IEventConsumer<PluginInstalledEventArgs>
{
    private readonly UpdateMonitor _monitor;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginUpdateConsumer"/> class.
    /// </summary>
    /// <param name="monitor">The update monitor.</param>
    public PluginUpdateConsumer(UpdateMonitor monitor)
    {
        _monitor = monitor;
    }

    /// <inheritdoc />
    public Task OnEvent(PluginUpdatedEventArgs eventArgs)
        => _monitor.OnPluginInstalledAsync(eventArgs.Argument.Id, eventArgs.Argument.Version);

    /// <inheritdoc />
    public Task OnEvent(PluginInstalledEventArgs eventArgs)
        => _monitor.OnPluginInstalledAsync(eventArgs.Argument.Id, eventArgs.Argument.Version);
}
