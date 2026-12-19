using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Streaming;
using Jellyfin.Plugin.Init7Tv7.Streaming.Ts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Init7Tv7.Tests;

public class StreamingTests
{
    private static byte[] Packet(byte marker)
    {
        var p = new byte[188];
        Array.Fill(p, marker);
        p[0] = 0x47;
        return p;
    }

    [Fact]
    public async Task ReaderStartsAtNewestKeyframe()
    {
        var buffer = new TsRingBuffer(1024 * 188);
        for (int i = 0; i < 10; i++)
        {
            if (i == 3 || i == 7)
            {
                buffer.MarkRandomAccess(buffer.Position);
            }

            buffer.Write(Packet((byte)i));
        }

        using var reader = buffer.CreateReader();
        var data = new byte[188 * 10];
        int n = await reader.ReadAsync(data, 0, data.Length);

        Assert.Equal(3 * 188, n);
        Assert.Equal(7, data[1]);
    }

    [Fact]
    public async Task SlowReaderSkipsToNewestKeyframe()
    {
        var buffer = new TsRingBuffer(1024 * 188);
        buffer.MarkRandomAccess(0);
        buffer.Write(Packet(0));
        int skips = 0;
        using var reader = buffer.CreateReader(() => skips++);

        for (int i = 1; i < 3000; i++)
        {
            if (i % 100 == 0)
            {
                buffer.MarkRandomAccess(buffer.Position);
            }

            buffer.Write(Packet((byte)(i % 200)));
        }

        var data = new byte[188];
        int n = await reader.ReadAsync(data, 0, data.Length);

        Assert.Equal(188, n);
        Assert.Equal(1, skips);
        Assert.Equal((byte)(2900 % 200), data[1]);
    }

    [Fact]
    public async Task ReaderWaitsForDataAndEndsWhenCompleted()
    {
        var buffer = new TsRingBuffer(1024 * 188);
        buffer.MarkRandomAccess(0);
        using var reader = buffer.CreateReader();
        var data = new byte[188];

        var pending = reader.ReadAsync(data, 0, data.Length);
        await Task.Delay(50);
        Assert.False(pending.IsCompleted);
        buffer.Write(Packet(9));
        Assert.Equal(188, await pending);

        buffer.Complete();
        Assert.Equal(0, await reader.ReadAsync(data, 0, data.Length));
    }

    [Fact]
    public async Task ReceiverDeliversCleanStreamOverUdp()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
        probe.Dispose();

        var options = new ReceiverOptions { RingBufferBytes = 16 * 1024 * 1024, SocketBufferBytes = 1024 * 1024 };
        using var receiver = new MulticastReceiver("127.0.0.1:" + port, "Test", new IPEndPoint(IPAddress.Loopback, port), options, NullLogger.Instance);
        receiver.Start();

        using var sender = new UdpClient();
        var stream = TsTestStream.Typical(80);
        var sending = Task.Run(async () =>
        {
            foreach (var datagram in stream.Datagrams())
            {
                await sender.SendAsync(datagram, datagram.Length, new IPEndPoint(IPAddress.Loopback, port));
                await Task.Delay(1);
            }
        });

        Assert.True(await receiver.WaitUntilStartedAsync(TimeSpan.FromSeconds(10), CancellationToken.None));
        await sending;
        await Task.Delay(200);

        using var reader = receiver.CreateReader();
        var data = new byte[188 * 4];
        int n = await reader.ReadAsync(data, 0, data.Length);

        Assert.True(n >= 188 * 2);
        Assert.Equal(0x47, data[0]);
        Assert.Equal(0, ((data[1] & 0x1F) << 8) | data[2]); // PAT first
        Assert.Equal(0, receiver.Processor.Stats.ContinuityErrors);
        Assert.NotNull(receiver.Processor.Fingerprint);
    }

    [Fact]
    public void ManagerSharesAndKeepsReceiversWarm()
    {
        using var manager = new ReceiverManager(NullLoggerFactory.Instance);
        var options = new ReceiverOptions { RingBufferBytes = 16 * 1024 * 1024 };

        var a = manager.Acquire("127.0.0.1:45123", "A", options);
        var b = manager.Acquire("127.0.0.1:45123", "A", options);
        Assert.Same(a, b);

        manager.Release(a, keepAliveSeconds: 30, maxWarm: 1);
        Assert.False(a.IsStopped);
        manager.Release(b, keepAliveSeconds: 30, maxWarm: 1);
        Assert.False(a.IsStopped);
        Assert.True(manager.GetStatus().Single().Warm);

        var c = manager.Acquire("127.0.0.1:45124", "C", options);
        manager.Release(c, keepAliveSeconds: 30, maxWarm: 1);

        // Only one channel may stay warm: the older one is left.
        Assert.True(a.IsStopped);
        Assert.False(c.IsStopped);

        var again = manager.Acquire("127.0.0.1:45124", "C", options);
        Assert.Same(c, again);
        manager.Release(again, keepAliveSeconds: 0, maxWarm: 1);
        Assert.True(c.IsStopped);
    }
}
