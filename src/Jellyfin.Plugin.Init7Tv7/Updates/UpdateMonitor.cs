using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Streaming;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.Session;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Init7Tv7.Updates;

/// <summary>
/// Notices when a newer version of the plugin has been installed. Jellyfin can only load the new
/// version after a restart, so the monitor tells the administrators and, if enabled, restarts
/// Jellyfin as soon as nothing is playing, recording or running.
/// </summary>
public sealed class UpdateMonitor : IHostedService, IDisposable
{
    /// <summary>Checks needed in a row without activity before restarting.</summary>
    internal const int IdleChecksBeforeRestart = 3;

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RecordingLeadTime = TimeSpan.FromMinutes(10);

    private readonly IServiceProvider _services;
    private readonly ReceiverManager _receivers;
    private readonly ILogger<UpdateMonitor> _logger;
    private readonly object _sync = new();
    private Timer? _timer;
    private int _checking;
    private int _idleChecks;
    private bool _restarting;

    /// <summary>
    /// Initializes a new instance of the <see cref="UpdateMonitor"/> class.
    /// </summary>
    /// <param name="services">The service provider. Services are resolved on use, so there are no start-up cycles.</param>
    /// <param name="receivers">The receiver manager.</param>
    /// <param name="logger">The logger.</param>
    public UpdateMonitor(IServiceProvider services, ReceiverManager receivers, ILogger<UpdateMonitor> logger)
    {
        _services = services;
        _receivers = receivers;
        _logger = logger;
        RunningVersion = typeof(UpdateMonitor).Assembly.GetName().Version ?? new Version(0, 0, 0, 0);
    }

    /// <summary>Gets the version that is running now.</summary>
    public Version RunningVersion { get; }

    /// <summary>Gets the version that has been installed and waits for a restart.</summary>
    public Version? PendingVersion { get; private set; }

    /// <summary>Gets the time the pending version was noticed.</summary>
    public DateTime? PendingSinceUtc { get; private set; }

    /// <summary>Gets what currently prevents the automatic restart, if anything.</summary>
    public string? BusyReason { get; private set; }

    /// <summary>Gets a value indicating whether Jellyfin will restart by itself once it is idle.</summary>
    public bool RestartsWhenIdle => PendingVersion is not null && AutoRestartAllowed(PendingVersion);

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        CheckPreviousAutoRestart();
        _timer = new Timer(_ => _ = TickAsync(), null, CheckInterval, CheckInterval);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _timer?.Dispose();
    }

    /// <summary>
    /// Called when Jellyfin has installed or updated a plugin.
    /// </summary>
    /// <param name="pluginId">The id of the installed plugin.</param>
    /// <param name="version">The installed version.</param>
    /// <returns>A task.</returns>
    public async Task OnPluginInstalledAsync(Guid pluginId, Version? version)
    {
        if (!IsNewerVersionOfThisPlugin(pluginId, version) || !MarkPending(version!))
        {
            return;
        }

        try
        {
            var sessions = _services.GetService<ISessionManager>();
            if (sessions is not null)
            {
                await sessions.SendMessageToAdminSessions(SessionMessageType.GeneralCommand, CreateNotice(version!), CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Init7 TV7: could not notify the administrators about the update");
        }
    }

    /// <summary>
    /// Checks whether an installed plugin is a newer version of this one.
    /// </summary>
    /// <param name="pluginId">The plugin id.</param>
    /// <param name="version">The version.</param>
    /// <returns>True if it is newer than the running version.</returns>
    internal bool IsNewerVersionOfThisPlugin(Guid pluginId, Version? version)
        => pluginId == Guid.Parse(Plugin.PluginGuid) && version is not null && Normalize(version) > Normalize(RunningVersion);

    /// <summary>
    /// Builds the message shown to the administrators.
    /// </summary>
    /// <param name="version">The installed version.</param>
    /// <returns>The command.</returns>
    internal GeneralCommand CreateNotice(Version version)
    {
        var command = new GeneralCommand { Name = GeneralCommandType.DisplayMessage };
        command.Arguments["Header"] = "Init7 TV7";
        command.Arguments["Text"] = AutoRestartAllowed(version)
            ? string.Format(CultureInfo.InvariantCulture, "Version {0} ist installiert. Jellyfin startet automatisch neu, sobald nichts abgespielt, aufgenommen oder geplant ausgeführt wird. Bis dahin läuft {1}.", Format(version), Format(RunningVersion))
            : string.Format(CultureInfo.InvariantCulture, "Version {0} ist installiert, aktiv wird sie erst nach einem Neustart von Jellyfin (Dashboard → Neu starten). Bis dahin läuft {1}.", Format(version), Format(RunningVersion));
        command.Arguments["TimeoutMs"] = "15000";
        return command;
    }

    /// <summary>
    /// Formats a version the way the plugin catalog shows it.
    /// </summary>
    /// <param name="version">The version.</param>
    /// <returns>For example "1.0.2".</returns>
    internal static string Format(Version version)
        => version.Build >= 0
            ? string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}", version.Major, version.Minor, version.Build)
            : version.ToString();

    /// <summary>
    /// Records a pending version. Returns false if it was already known.
    /// </summary>
    /// <param name="version">The installed version.</param>
    /// <returns>True if it is new.</returns>
    internal bool MarkPending(Version version)
    {
        lock (_sync)
        {
            if (PendingVersion is not null && Normalize(PendingVersion) >= Normalize(version))
            {
                return false;
            }

            PendingVersion = version;
            PendingSinceUtc = DateTime.UtcNow;
            _idleChecks = 0;
        }

        _logger.LogWarning(
            "Init7 TV7: version {Version} has been installed, version {Running} keeps running until Jellyfin is restarted{Auto}",
            Format(version),
            Format(RunningVersion),
            AutoRestartAllowed(version) ? " (automatic restart as soon as Jellyfin is idle)" : string.Empty);
        return true;
    }

    /// <summary>
    /// Counts an idle or busy check and tells whether it is time to restart.
    /// </summary>
    /// <param name="busyReason">Why Jellyfin is busy, or null if it is idle.</param>
    /// <param name="nowUtc">The current time.</param>
    /// <returns>True if Jellyfin should restart now.</returns>
    internal bool RegisterCheck(string? busyReason, DateTime nowUtc)
    {
        lock (_sync)
        {
            BusyReason = busyReason;
            if (PendingVersion is null || _restarting || !AutoRestartAllowed(PendingVersion))
            {
                _idleChecks = 0;
                return false;
            }

            _idleChecks = busyReason is null ? _idleChecks + 1 : 0;
            return _idleChecks >= IdleChecksBeforeRestart
                && PendingSinceUtc is not null
                && nowUtc - PendingSinceUtc.Value >= TimeSpan.FromMinutes(2);
        }
    }

    /// <summary>
    /// Decides whether Jellyfin is busy.
    /// </summary>
    /// <param name="playing">Number of sessions that play something.</param>
    /// <param name="receiversInUse">Number of Init7 channels in use (watching or recording).</param>
    /// <param name="runningTask">Name of a scheduled task that runs, or null.</param>
    /// <param name="recording">Recording state: null if none is due, otherwise a description.</param>
    /// <returns>The reason, or null if idle.</returns>
    internal static string? DescribeBusy(int playing, int receiversInUse, string? runningTask, string? recording)
    {
        if (playing > 0)
        {
            return playing == 1 ? "1 Wiedergabe läuft" : playing.ToString(CultureInfo.InvariantCulture) + " Wiedergaben laufen";
        }

        if (receiversInUse > 0)
        {
            return "Init7-Sender in Gebrauch";
        }

        if (recording is not null)
        {
            return recording;
        }

        if (runningTask is not null)
        {
            return "geplante Aufgabe läuft: " + runningTask;
        }

        return null;
    }

    /// <summary>
    /// Checks timers for running recordings and ones that start soon.
    /// </summary>
    /// <param name="timers">The timers.</param>
    /// <param name="nowUtc">The current time.</param>
    /// <returns>A description, or null if no recording runs or is due.</returns>
    internal static string? DescribeRecordings(IEnumerable<TimerInfoDto> timers, DateTime nowUtc)
    {
        foreach (var timer in timers)
        {
            if (timer.Status == RecordingStatus.InProgress)
            {
                return "Aufnahme läuft";
            }

            if (timer.Status == RecordingStatus.New
                && timer.EndDate > nowUtc
                && timer.StartDate.AddSeconds(-Math.Max(0, timer.PrePaddingSeconds)) <= nowUtc + RecordingLeadTime)
            {
                return "Aufnahme beginnt gleich";
            }
        }

        return null;
    }

    private static Version Normalize(Version v)
        => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    private static bool AutoRestartEnabled()
        => Plugin.Instance?.Configuration.RestartWhenIdleAfterUpdate ?? true;

    /// <summary>
    /// Automatic restarts are off if disabled, and also for a version that did not become active after
    /// an automatic restart already (for example because it does not fit this Jellyfin version), so
    /// Jellyfin never restarts over and over.
    /// </summary>
    private static bool AutoRestartAllowed(Version version)
    {
        if (!AutoRestartEnabled())
        {
            return false;
        }

        var tried = Plugin.Instance?.Configuration.AutoRestartForVersion;
        return !(Version.TryParse(tried, out var triedVersion) && Normalize(triedVersion) >= Normalize(version));
    }

    private void CheckPreviousAutoRestart()
    {
        var plugin = Plugin.Instance;
        var tried = plugin?.Configuration.AutoRestartForVersion;
        if (plugin is null || string.IsNullOrEmpty(tried) || !Version.TryParse(tried, out var triedVersion))
        {
            return;
        }

        if (Normalize(RunningVersion) >= Normalize(triedVersion))
        {
            _logger.LogInformation("Init7 TV7: version {Version} is active after the automatic restart", Format(RunningVersion));
            plugin.Configuration.AutoRestartForVersion = null;
            plugin.SaveConfiguration();
        }
        else
        {
            _logger.LogWarning(
                "Init7 TV7: after the automatic restart version {Running} is still running instead of {Version}. Jellyfin did not load the new version, see the log above. There will be no further automatic restart for it",
                Format(RunningVersion),
                Format(triedVersion));
        }
    }

    private async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1)
        {
            return;
        }

        try
        {
            if (PendingVersion is null)
            {
                FindInstalledUpdate();
                if (PendingVersion is null)
                {
                    return;
                }
            }

            if (!AutoRestartAllowed(PendingVersion))
            {
                RegisterCheck(null, DateTime.UtcNow);
                return;
            }

            string? busy = await FindBusyReasonAsync().ConfigureAwait(false);
            if (RegisterCheck(busy, DateTime.UtcNow))
            {
                Restart();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Init7 TV7: update check failed");
        }
        finally
        {
            Interlocked.Exchange(ref _checking, 0);
        }
    }

    /// <summary>
    /// Finds an update that was installed without an event reaching the plugin, for example while the
    /// configuration page was busy. Only versions imported since the last start count, never a version
    /// that Jellyfin refused to load.
    /// </summary>
    private void FindInstalledUpdate()
    {
        var plugins = _services.GetService<IPluginManager>();
        if (plugins is null)
        {
            return;
        }

        var newest = plugins.Plugins
            .Where(p => p.RestartRequired && IsNewerVersionOfThisPlugin(p.Id, p.Version))
            .OrderByDescending(p => p.Version)
            .FirstOrDefault();
        if (newest is not null)
        {
            MarkPending(newest.Version);
        }
    }

    private async Task<string?> FindBusyReasonAsync()
    {
        int playing = _services.GetService<ISessionManager>()?.Sessions.Count(s => s.NowPlayingItem is not null) ?? 0;
        int inUse = _receivers.GetStatus().Count(r => r.Users > 0);

        string? runningTask = _services.GetService<ITaskManager>()?.ScheduledTasks
            .FirstOrDefault(t => t.State != TaskState.Idle)?.Name;

        string? recording;
        var liveTv = _services.GetService<ILiveTvManager>();
        if (liveTv is null)
        {
            recording = null;
        }
        else
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var timers = await liveTv.GetTimers(new TimerQuery(), cts.Token).ConfigureAwait(false);
                recording = DescribeRecordings(timers.Items, DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                // Without knowing about recordings, waiting is the safe choice.
                _logger.LogDebug(ex, "Init7 TV7: could not read the recording timers");
                recording = "Aufnahmen konnten nicht geprüft werden";
            }
        }

        return DescribeBusy(playing, inUse, runningTask, recording);
    }

    private void Restart()
    {
        var version = PendingVersion;
        if (version is null)
        {
            return;
        }

        // ISystemManager is registered per scope.
        using var scope = _services.CreateScope();
        var system = scope.ServiceProvider.GetService<ISystemManager>();
        if (system is null)
        {
            _logger.LogWarning("Init7 TV7: Jellyfin cannot be restarted automatically, please restart it to activate version {Version}", Format(version));
            return;
        }

        lock (_sync)
        {
            if (_restarting)
            {
                return;
            }

            _restarting = true;
        }

        // Remembered so a version that does not load is not restarted for again and again.
        var plugin = Plugin.Instance;
        if (plugin is not null)
        {
            plugin.Configuration.AutoRestartForVersion = Format(version);
            plugin.SaveConfiguration();
        }

        _logger.LogWarning("Init7 TV7: Jellyfin is idle, restarting now to activate version {Version}", Format(version));
        system.Restart();
    }
}
