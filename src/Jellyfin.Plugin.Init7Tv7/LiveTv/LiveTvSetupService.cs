using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Catalog;
using Jellyfin.Plugin.Init7Tv7.Configuration;
using Jellyfin.Plugin.Init7Tv7.Epg;
using Jellyfin.Plugin.Init7Tv7.Streaming;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Init7Tv7.LiveTv;

/// <summary>
/// Adds the Init7 tuner and guide source to Live TV, loads the channel list at startup and leaves all
/// multicast groups on shutdown.
/// </summary>
public sealed class LiveTvSetupService : IHostedService
{
    private const string LiveTvConfigKey = "livetv";
    private const string RefreshGuideTaskKey = "RefreshGuide";

    private readonly ITunerHostManager _tunerHostManager;
    private readonly IConfigurationManager _config;
    private readonly ITaskManager _taskManager;
    private readonly ChannelCatalog _catalog;
    private readonly ReceiverManager _receivers;
    private readonly PictureStore _pictures;
    private readonly ILogger<LiveTvSetupService> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private string? _pictureSettings;

    /// <summary>
    /// Initializes a new instance of the <see cref="LiveTvSetupService"/> class.
    /// </summary>
    /// <param name="tunerHostManager">The tuner host manager.</param>
    /// <param name="config">The configuration manager.</param>
    /// <param name="taskManager">The task manager.</param>
    /// <param name="catalog">The channel catalog.</param>
    /// <param name="receivers">The receiver manager.</param>
    /// <param name="pictures">The programme pictures.</param>
    /// <param name="logger">The logger.</param>
    public LiveTvSetupService(
        ITunerHostManager tunerHostManager,
        IConfigurationManager config,
        ITaskManager taskManager,
        ChannelCatalog catalog,
        ReceiverManager receivers,
        PictureStore pictures,
        ILogger<LiveTvSetupService> logger)
    {
        _tunerHostManager = tunerHostManager;
        _config = config;
        _taskManager = taskManager;
        _catalog = catalog;
        _receivers = receivers;
        _pictures = pictures;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is not null)
        {
            _pictureSettings = PictureSettings(plugin.Configuration);
            plugin.ConfigurationChanged += OnConfigurationChanged;
        }

        _ = Task.Run(
            async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), _stopping.Token).ConfigureAwait(false);
                    await _catalog.GetChannelsAsync(false, _stopping.Token).ConfigureAwait(false);

                    // After an update the guide is reloaded once, so fixes to it show without waiting for the daily refresh.
                    bool updated = MarkVersionStarted();
                    if (Plugin.Instance?.Configuration.AutoSetup ?? true)
                    {
                        await EnsureSetupAsync(updated, _stopping.Token).ConfigureAwait(false);
                    }
                    else if (updated)
                    {
                        QueueGuideRefresh();
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Init7 TV7: automatic setup failed");
                }
            },
            CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Remembers the running plugin version.
    /// </summary>
    /// <returns>True if this version runs for the first time.</returns>
    private bool MarkVersionStarted()
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return false;
        }

        var version = typeof(LiveTvSetupService).Assembly.GetName().Version?.ToString() ?? string.Empty;
        if (string.Equals(plugin.Configuration.LastStartedVersion, version, StringComparison.Ordinal))
        {
            return false;
        }

        _logger.LogInformation("Init7 TV7: version {Version} started for the first time, the guide will be reloaded", version);
        var config = plugin.Configuration;

        // Defaults that changed in 1.0.2, only taken over if the old default was still set.
        // Until 1.0.1 the group was joined again after 5 s; 2 s (with spaced retries) recovers sooner.
        if (!Version.TryParse(config.LastStartedVersion, out var previous) || previous < new Version(1, 0, 2))
        {
            if (config.RejoinAfterSeconds == 5)
            {
                config.RejoinAfterSeconds = 2;
            }

            // The stream info is checked against the stream on every start anyway, so it can be kept much longer.
            if (config.ProbeCacheHours == 72)
            {
                config.ProbeCacheHours = 720;
            }
        }

        config.LastStartedVersion = version;
        plugin.SaveConfiguration();
        return true;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        _stopping.Cancel();
        _receivers.StopAll();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Makes sure the tuner and guide entries exist and are linked.
    /// </summary>
    /// <param name="queueRefresh">Whether to refresh the guide even if nothing changed.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A text describing what was done.</returns>
    public async Task<string> EnsureSetupAsync(bool queueRefresh, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool changed = false;
            var options = _config.GetConfiguration<LiveTvOptions>(LiveTvConfigKey);
            var tuner = options.TunerHosts?.FirstOrDefault(t => string.Equals(t.Type, Init7TunerHost.TunerType, StringComparison.OrdinalIgnoreCase));
            if (tuner is null)
            {
                tuner = await _tunerHostManager.SaveTunerHost(
                    new TunerHostInfo
                    {
                        Type = Init7TunerHost.TunerType,
                        FriendlyName = "Init7 TV7",
                        Url = "https://api.init7.net/tvchannels.m3u",
                        AllowStreamSharing = true,
                        AllowFmp4TranscodingContainer = true,
                        AllowHWTranscoding = true,
                        ReadAtNativeFramerate = false,
                        TunerCount = 0,
                    },
                    false).ConfigureAwait(false);
                changed = true;
                _logger.LogInformation("Init7 TV7: tuner added under Live TV");
            }

            options = _config.GetConfiguration<LiveTvOptions>(LiveTvConfigKey);
            var providers = options.ListingProviders ?? Array.Empty<ListingsProviderInfo>();
            var guide = providers.FirstOrDefault(p => string.Equals(p.Type, Init7GuideProvider.ProviderType, StringComparison.OrdinalIgnoreCase));
            if (guide is null)
            {
                guide = new ListingsProviderInfo
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Type = Init7GuideProvider.ProviderType,
                    ListingsId = "init7",
                    Path = "init7",
                    EnableAllTuners = false,
                    EnabledTuners = new[] { tuner.Id },
                };
                options.ListingProviders = providers.Append(guide).ToArray();
                _config.SaveConfiguration(LiveTvConfigKey, options);
                changed = true;
                _logger.LogInformation("Init7 TV7: guide source added under Live TV");
            }
            else if (!guide.EnableAllTuners && !(guide.EnabledTuners ?? Array.Empty<string>()).Contains(tuner.Id, StringComparer.OrdinalIgnoreCase))
            {
                guide.EnabledTuners = (guide.EnabledTuners ?? Array.Empty<string>()).Append(tuner.Id).ToArray();
                _config.SaveConfiguration(LiveTvConfigKey, options);
                changed = true;
            }

            if (changed || queueRefresh)
            {
                QueueGuideRefresh();
            }

            return changed ? "Tuner und Programmführer wurden eingerichtet, der Programmführer wird aktualisiert." : "Tuner und Programmführer sind bereits eingerichtet.";
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Queues Jellyfin's guide refresh.
    /// </summary>
    /// <returns><c>true</c> if queued.</returns>
    public bool QueueGuideRefresh()
    {
        var task = _taskManager.ScheduledTasks.FirstOrDefault(t => string.Equals(t.ScheduledTask.Key, RefreshGuideTaskKey, StringComparison.Ordinal));
        if (task is null)
        {
            return false;
        }

        _taskManager.QueueScheduledTask(task.ScheduledTask, new TaskOptions());
        _logger.LogInformation("Init7 TV7: guide refresh queued");
        return true;
    }

    private static string PictureSettings(PluginConfiguration config)
        => config.ProgramImages + "|" + (config.PictureXmltvUrl ?? string.Empty).Trim();

    /// <summary>
    /// Pictures only reach Jellyfin with a guide refresh, so a changed picture setting starts one.
    /// </summary>
    private void OnConfigurationChanged(object? sender, BasePluginConfiguration e)
    {
        if (e is not PluginConfiguration config)
        {
            return;
        }

        var settings = PictureSettings(config);
        if (string.Equals(settings, _pictureSettings, StringComparison.Ordinal))
        {
            return;
        }

        _pictureSettings = settings;
        _pictures.Invalidate();
        _logger.LogInformation("Init7 TV7: picture settings changed, the guide will be refreshed");
        QueueGuideRefresh();
    }
}
