using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Streaming;
using Jellyfin.Plugin.Init7Tv7.Updates;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Init7Tv7.Tests;

public class UpdateMonitorTests
{
    private static readonly Guid PluginId = Guid.Parse(Plugin.PluginGuid);

    [Fact]
    public void RecognisesNewerVersionOfThisPluginOnly()
    {
        using var monitor = Create(out _);
        var running = monitor.RunningVersion;

        Assert.True(monitor.IsNewerVersionOfThisPlugin(PluginId, Next(running)));
        Assert.False(monitor.IsNewerVersionOfThisPlugin(PluginId, running));
        Assert.False(monitor.IsNewerVersionOfThisPlugin(PluginId, new Version(running.Major, running.Minor, Math.Max(0, running.Build))));
        Assert.False(monitor.IsNewerVersionOfThisPlugin(Guid.NewGuid(), Next(running)));
        Assert.False(monitor.IsNewerVersionOfThisPlugin(PluginId, null));
    }

    [Fact]
    public async Task UpdateNotifiesAdministratorsOnce()
    {
        using var monitor = Create(out var sessions);
        var next = Next(monitor.RunningVersion);

        await monitor.OnPluginInstalledAsync(PluginId, next);
        await monitor.OnPluginInstalledAsync(PluginId, next);
        await monitor.OnPluginInstalledAsync(Guid.NewGuid(), Next(next));

        Assert.Equal(next, monitor.PendingVersion);
        var message = Assert.Single(sessions.Sent);
        Assert.Equal(SessionMessageType.GeneralCommand, message.Type);
        var command = (GeneralCommand)message.Data!;
        Assert.Equal(GeneralCommandType.DisplayMessage, command.Name);
        Assert.True(command.Arguments.ContainsKey("TimeoutMs"), "a toast needs TimeoutMs, otherwise a dialog blocks the screen");
        Assert.Contains(UpdateMonitor.Format(next), command.Arguments["Text"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task SameVersionIsNoUpdate()
    {
        using var monitor = Create(out var sessions);

        await monitor.OnPluginInstalledAsync(PluginId, monitor.RunningVersion);

        Assert.Null(monitor.PendingVersion);
        Assert.Empty(sessions.Sent);
    }

    [Fact]
    public void RestartsOnlyAfterSeveralIdleChecks()
    {
        using var monitor = Create(out _);
        var start = DateTime.UtcNow;

        Assert.False(monitor.RegisterCheck(null, start.AddMinutes(10)), "nothing pending");

        monitor.MarkPending(Next(monitor.RunningVersion));
        var later = start.AddMinutes(5);
        Assert.False(monitor.RegisterCheck(null, later));
        Assert.False(monitor.RegisterCheck(null, later));
        Assert.False(monitor.RegisterCheck("1 Wiedergabe läuft", later), "playback resets the count");
        Assert.Equal("1 Wiedergabe läuft", monitor.BusyReason);
        Assert.False(monitor.RegisterCheck(null, later));
        Assert.False(monitor.RegisterCheck(null, later));
        Assert.True(monitor.RegisterCheck(null, later));
        Assert.Null(monitor.BusyReason);
    }

    [Fact]
    public void WaitsAFewMinutesAfterTheUpdate()
    {
        using var monitor = Create(out _);
        monitor.MarkPending(Next(monitor.RunningVersion));
        var now = DateTime.UtcNow;

        for (int i = 0; i < UpdateMonitor.IdleChecksBeforeRestart + 2; i++)
        {
            Assert.False(monitor.RegisterCheck(null, now));
        }

        Assert.True(monitor.RegisterCheck(null, now.AddMinutes(3)));
    }

    [Fact]
    public void BusyReasonsInOrder()
    {
        Assert.Null(UpdateMonitor.DescribeBusy(0, 0, null, null));
        Assert.Equal("2 Wiedergaben laufen", UpdateMonitor.DescribeBusy(2, 1, "Scan", "Aufnahme läuft"));
        Assert.Equal("Init7-Sender in Gebrauch", UpdateMonitor.DescribeBusy(0, 1, "Scan", null));
        Assert.Equal("Aufnahme läuft", UpdateMonitor.DescribeBusy(0, 0, "Scan", "Aufnahme läuft"));
        Assert.Equal("geplante Aufgabe läuft: Scan", UpdateMonitor.DescribeBusy(0, 0, "Scan", null));
    }

    [Fact]
    public void RecordingsBlockTheRestart()
    {
        var now = new DateTime(2026, 12, 19, 20, 0, 0, DateTimeKind.Utc);

        Assert.Null(UpdateMonitor.DescribeRecordings(Array.Empty<TimerInfoDto>(), now));
        Assert.Equal("Aufnahme läuft", UpdateMonitor.DescribeRecordings(new[] { Timer(RecordingStatus.InProgress, now.AddMinutes(-5), 0) }, now));
        Assert.Equal("Aufnahme beginnt gleich", UpdateMonitor.DescribeRecordings(new[] { Timer(RecordingStatus.New, now.AddMinutes(8), 0) }, now));
        Assert.Equal("Aufnahme beginnt gleich", UpdateMonitor.DescribeRecordings(new[] { Timer(RecordingStatus.New, now.AddMinutes(20), 15 * 60) }, now));
        Assert.Null(UpdateMonitor.DescribeRecordings(new[] { Timer(RecordingStatus.New, now.AddHours(2), 60) }, now));
        Assert.Null(UpdateMonitor.DescribeRecordings(new[] { Timer(RecordingStatus.Completed, now.AddMinutes(-30), 0) }, now));
    }

    [Fact]
    public void FormatsVersionsLikeTheCatalog()
    {
        Assert.Equal("1.0.2", UpdateMonitor.Format(new Version(1, 0, 2, 0)));
        Assert.Equal("1.1", UpdateMonitor.Format(new Version(1, 1)));
    }

    private static Version Next(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build) + 1, 0);

    private static TimerInfoDto Timer(RecordingStatus status, DateTime start, int prePadding) => new()
    {
        Status = status,
        StartDate = start,
        EndDate = start.AddMinutes(30),
        PrePaddingSeconds = prePadding,
    };

    private static UpdateMonitor Create(out SessionRecorder sessions)
    {
        var proxy = DispatchProxy.Create<ISessionManager, SessionRecorder>();
        sessions = (SessionRecorder)(object)proxy;
        var services = new FakeServices(proxy);
        return new UpdateMonitor(services, new ReceiverManager(NullLoggerFactory.Instance), NullLogger<UpdateMonitor>.Instance);
    }

    private sealed class FakeServices : IServiceProvider
    {
        private readonly Dictionary<Type, object> _services = new();

        public FakeServices(ISessionManager sessions)
        {
            _services[typeof(ISessionManager)] = sessions;
        }

        public object? GetService(Type serviceType) => _services.TryGetValue(serviceType, out var s) ? s : null;
    }

    /// <summary>
    /// Stands in for Jellyfin's session manager: records messages to administrators, has no sessions.
    /// A proxy keeps the test independent of the many other members of the interface.
    /// </summary>
    public class SessionRecorder : DispatchProxy
    {
        public List<(SessionMessageType Type, object? Data)> Sent { get; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(ISessionManager.SendMessageToAdminSessions):
                    Sent.Add(((SessionMessageType)args![0]!, args[1]));
                    return Task.CompletedTask;
                case "get_" + nameof(ISessionManager.Sessions):
                    return Enumerable.Empty<SessionInfo>();
                default:
                    var type = targetMethod?.ReturnType;
                    if (type is null || type == typeof(void))
                    {
                        return null;
                    }

                    if (type == typeof(Task))
                    {
                        return Task.CompletedTask;
                    }

                    return type.IsValueType ? Activator.CreateInstance(type) : null;
            }
        }
    }
}
