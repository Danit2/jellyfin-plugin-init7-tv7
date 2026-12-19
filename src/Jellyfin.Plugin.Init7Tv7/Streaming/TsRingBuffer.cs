using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Streaming.Ts;

namespace Jellyfin.Plugin.Init7Tv7.Streaming;

/// <summary>
/// In-memory ring buffer of the processed transport stream. One writer (the receiver), any number of readers,
/// each with its own position. The writer never waits for readers: a reader that falls more than the buffer
/// size behind skips forward to the newest key frame instead of slowing down the reception.
/// </summary>
public sealed class TsRingBuffer : ITsSink
{
    private const int MaxRandomAccessPoints = 512;

    private readonly object _lock = new();
    private readonly byte[] _buffer;
    private readonly long[] _randomAccess = new long[MaxRandomAccessPoints];
    private int _raHead;
    private int _raCount;
    private long _writePosition;
    private bool _completed;
    private bool _waiting;
    private TaskCompletionSource _dataSignal = NewSignal();

    /// <summary>
    /// Initializes a new instance of the <see cref="TsRingBuffer"/> class.
    /// </summary>
    /// <param name="capacityBytes">Capacity in bytes; rounded down to whole TS packets.</param>
    public TsRingBuffer(int capacityBytes)
    {
        int packets = Math.Max(1024, capacityBytes / TsStreamProcessor.PacketSize);
        _buffer = new byte[packets * TsStreamProcessor.PacketSize];
    }

    /// <summary>Gets the capacity in bytes.</summary>
    public int Capacity => _buffer.Length;

    /// <inheritdoc />
    public long Position
    {
        get
        {
            lock (_lock)
            {
                return _writePosition;
            }
        }
    }

    /// <summary>Gets a value indicating whether the writer has finished.</summary>
    public bool IsCompleted
    {
        get
        {
            lock (_lock)
            {
                return _completed;
            }
        }
    }

    /// <summary>Gets the oldest position still held in the buffer.</summary>
    public long OldestPosition
    {
        get
        {
            lock (_lock)
            {
                return Math.Max(0, _writePosition - _buffer.Length);
            }
        }
    }

    /// <inheritdoc />
    public void Write(ReadOnlySpan<byte> packet)
    {
        TaskCompletionSource? signal = null;
        lock (_lock)
        {
            if (_completed)
            {
                return;
            }

            int offset = (int)(_writePosition % _buffer.Length);
            int first = Math.Min(packet.Length, _buffer.Length - offset);
            packet.Slice(0, first).CopyTo(_buffer.AsSpan(offset));
            if (first < packet.Length)
            {
                packet.Slice(first).CopyTo(_buffer);
            }

            _writePosition += packet.Length;
            if (_waiting)
            {
                signal = _dataSignal;
                _dataSignal = NewSignal();
                _waiting = false;
            }
        }

        signal?.TrySetResult();
    }

    /// <inheritdoc />
    public void MarkRandomAccess(long position)
    {
        lock (_lock)
        {
            _randomAccess[_raHead] = position;
            _raHead = (_raHead + 1) % MaxRandomAccessPoints;
            _raCount = Math.Min(_raCount + 1, MaxRandomAccessPoints);
        }
    }

    /// <summary>
    /// Gets the newest random access position that is still in the buffer, or -1.
    /// </summary>
    /// <returns>The position.</returns>
    public long GetLatestRandomAccess()
    {
        lock (_lock)
        {
            return LatestRandomAccessLocked(0);
        }
    }

    /// <summary>
    /// Gets the newest random access position at or before <paramref name="position"/> that is still in the buffer, or -1.
    /// </summary>
    /// <param name="position">The position.</param>
    /// <returns>The random access position.</returns>
    public long GetRandomAccessAtOrBefore(long position)
    {
        lock (_lock)
        {
            long oldest = Math.Max(0, _writePosition - _buffer.Length);
            for (int k = 1; k <= _raCount; k++)
            {
                long pos = _randomAccess[(_raHead - k + MaxRandomAccessPoints) % MaxRandomAccessPoints];
                if (pos < oldest)
                {
                    break;
                }

                if (pos <= position)
                {
                    return pos;
                }
            }

            return -1;
        }
    }

    /// <summary>
    /// Gets the oldest random access position that is still in the buffer, or -1.
    /// </summary>
    /// <returns>The position.</returns>
    public long GetOldestRandomAccess()
    {
        lock (_lock)
        {
            long oldest = Math.Max(0, _writePosition - _buffer.Length);
            for (int k = _raCount; k >= 1; k--)
            {
                long pos = _randomAccess[(_raHead - k + MaxRandomAccessPoints) % MaxRandomAccessPoints];
                if (pos >= oldest)
                {
                    return pos;
                }
            }

            return -1;
        }
    }

    /// <summary>
    /// Copies bytes from <paramref name="position"/> into <paramref name="destination"/>.
    /// </summary>
    /// <param name="position">The reader position.</param>
    /// <param name="destination">Destination buffer.</param>
    /// <param name="newPosition">The position after the copy (moved forward on an overrun).</param>
    /// <param name="skipped">Whether the reader was too far behind and was moved forward.</param>
    /// <returns>Bytes copied; 0 if no new data is available.</returns>
    public int Read(long position, Span<byte> destination, out long newPosition, out bool skipped)
    {
        lock (_lock)
        {
            skipped = false;
            long oldest = Math.Max(0, _writePosition - _buffer.Length);
            if (position < oldest)
            {
                // Too far behind: continue at the newest key frame to stay close to live.
                long ra = LatestRandomAccessLocked(oldest);
                position = ra >= 0 ? ra : _writePosition - (_writePosition % TsStreamProcessor.PacketSize);
                skipped = true;
            }

            long available = _writePosition - position;
            int count = (int)Math.Min(available, destination.Length);
            if (count <= 0)
            {
                newPosition = position;
                return 0;
            }

            int offset = (int)(position % _buffer.Length);
            int first = Math.Min(count, _buffer.Length - offset);
            _buffer.AsSpan(offset, first).CopyTo(destination);
            if (first < count)
            {
                _buffer.AsSpan(0, count - first).CopyTo(destination.Slice(first));
            }

            newPosition = position + count;
            return count;
        }
    }

    /// <summary>
    /// Waits until data beyond <paramref name="position"/> is available, the buffer completes, or the timeout passes.
    /// </summary>
    /// <param name="position">The reader position.</param>
    /// <param name="timeout">The timeout.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task WaitForDataAsync(long position, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Task signal;
        lock (_lock)
        {
            if (_completed || _writePosition > position)
            {
                return;
            }

            _waiting = true;
            signal = _dataSignal.Task;
        }

        try
        {
            await signal.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
    }

    /// <summary>
    /// Marks the buffer as finished; readers get the remaining data and then end of stream.
    /// </summary>
    public void Complete()
    {
        TaskCompletionSource signal;
        lock (_lock)
        {
            _completed = true;
            signal = _dataSignal;
        }

        signal.TrySetResult();
    }

    /// <summary>
    /// Writes the bytes between two positions to a stream (used for probing).
    /// </summary>
    /// <param name="from">Start position.</param>
    /// <param name="to">End position.</param>
    /// <param name="output">The output stream.</param>
    /// <returns>Bytes written.</returns>
    public long CopyRange(long from, long to, Stream output)
    {
        var chunk = new byte[256 * 1024];
        long position = from;
        long written = 0;
        while (position < to)
        {
            int want = (int)Math.Min(chunk.Length, to - position);
            int n = Read(position, chunk.AsSpan(0, want), out long next, out bool skipped);
            if (n <= 0 || skipped)
            {
                break;
            }

            output.Write(chunk, 0, n);
            written += n;
            position = next;
        }

        return written;
    }

    /// <summary>
    /// Creates a reader stream starting at the newest key frame (or the oldest data if none is marked).
    /// </summary>
    /// <param name="onSkip">Called when the reader had to skip forward.</param>
    /// <returns>The stream.</returns>
    public Stream CreateReader(Action? onSkip = null)
    {
        long start = GetLatestRandomAccess();
        if (start < 0)
        {
            start = OldestPosition;
            start -= start % TsStreamProcessor.PacketSize;
        }

        return new ReaderStream(this, start, onSkip);
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private long LatestRandomAccessLocked(long notBefore)
    {
        long oldest = Math.Max(notBefore, Math.Max(0, _writePosition - _buffer.Length));
        for (int k = 1; k <= _raCount; k++)
        {
            long pos = _randomAccess[(_raHead - k + MaxRandomAccessPoints) % MaxRandomAccessPoints];
            if (pos >= oldest && pos <= _writePosition)
            {
                return pos;
            }
        }

        return -1;
    }

    private sealed class ReaderStream : Stream
    {
        private static readonly TimeSpan WaitSlice = TimeSpan.FromSeconds(2);

        private readonly TsRingBuffer _owner;
        private readonly Action? _onSkip;
        private long _position;
        private bool _disposed;

        public ReaderStream(TsRingBuffer owner, long start, Action? onSkip)
        {
            _owner = owner;
            _position = start;
            _onSkip = onSkip;
        }

        public override bool CanRead => !_disposed;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
            => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var array = new byte[buffer.Length];
            int n = ReadAsync(array.AsMemory(), CancellationToken.None).AsTask().GetAwaiter().GetResult();
            array.AsSpan(0, n).CopyTo(buffer);
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_disposed || buffer.IsEmpty)
            {
                return 0;
            }

            int n = TryRead(buffer.Span);
            if (n > 0 || _owner.IsCompleted)
            {
                return n;
            }

            // Wait for the next packets; give up after a short while so the caller can decide to keep waiting.
            await _owner.WaitForDataAsync(_position, WaitSlice, cancellationToken).ConfigureAwait(false);
            return TryRead(buffer.Span);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _disposed = true;
            base.Dispose(disposing);
        }

        private int TryRead(Span<byte> destination)
        {
            int n = _owner.Read(_position, destination, out long next, out bool skipped);
            if (skipped)
            {
                _onSkip?.Invoke();
            }

            _position = next;
            return n;
        }
    }
}
