using Jellyfin.Plugin.Init7Tv7.LiveTv;
using Xunit;

namespace Jellyfin.Plugin.Init7Tv7.Tests;

public class ReaderTrackerTests
{
    [Fact]
    public void ClosingWithoutReadersReleasesAtOnce()
    {
        var tracker = new ReaderTracker();

        Assert.True(tracker.RequestClose());
        Assert.False(tracker.RequestClose());
    }

    [Fact]
    public void ReadersKeepTheStreamAfterJellyfinClosedIt()
    {
        var tracker = new ReaderTracker();
        var first = tracker.Add(0);
        var second = tracker.Add(0);

        Assert.False(tracker.RequestClose());
        Assert.False(tracker.Remove(first));
        Assert.Equal(1, tracker.Count);
        Assert.True(tracker.Remove(second));
        Assert.False(tracker.Remove(second));
    }

    [Fact]
    public void ReadersClosingBeforeJellyfinDoNotRelease()
    {
        var tracker = new ReaderTracker();
        var reader = tracker.Add(0);

        Assert.False(tracker.Remove(reader));
        Assert.False(tracker.CloseRequested);
        Assert.True(tracker.RequestClose());
    }

    [Fact]
    public void HungReadersAreDroppedAfterTheIdleTime()
    {
        var tracker = new ReaderTracker();
        var hung = tracker.Add(0);
        var active = tracker.Add(0);
        Assert.False(tracker.RequestClose());

        active.Touch(55_000);
        Assert.False(tracker.ReleaseIdle(61_000, 60_000, out int dropped));
        Assert.Equal(1, dropped);

        Assert.True(tracker.ReleaseIdle(120_000, 60_000, out dropped));
        Assert.Equal(1, dropped);
        Assert.False(tracker.Remove(hung));
    }

    [Fact]
    public void IdleReadersDoNotReleaseBeforeJellyfinCloses()
    {
        var tracker = new ReaderTracker();
        tracker.Add(0);

        Assert.False(tracker.ReleaseIdle(600_000, 60_000, out int dropped));
        Assert.Equal(1, dropped);
        Assert.True(tracker.RequestClose());
    }
}
