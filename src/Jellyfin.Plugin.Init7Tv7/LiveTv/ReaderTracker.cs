using System.Collections.Generic;
using System.Threading;

namespace Jellyfin.Plugin.Init7Tv7.LiveTv;

/// <summary>
/// Counts the players that really read a live stream. Jellyfin's own consumer count can be too low
/// (for example when a phone loses its web socket and later also reports the stop), and then Jellyfin
/// closes a stream that another device still plays. The stream is only released once Jellyfin has
/// closed it and no reader is left, or the remaining readers have stopped reading.
/// </summary>
internal sealed class ReaderTracker
{
    private readonly object _lock = new();
    private readonly HashSet<Handle> _readers = new();
    private bool _closeRequested;
    private bool _released;

    /// <summary>Gets the number of open readers.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _readers.Count;
            }
        }
    }

    /// <summary>Gets a value indicating whether Jellyfin has closed the stream.</summary>
    public bool CloseRequested
    {
        get
        {
            lock (_lock)
            {
                return _closeRequested;
            }
        }
    }

    /// <summary>
    /// Registers a new reader.
    /// </summary>
    /// <param name="nowMs">The current time in milliseconds.</param>
    /// <returns>The reader's handle.</returns>
    public Handle Add(long nowMs)
    {
        var handle = new Handle(nowMs);
        lock (_lock)
        {
            _readers.Add(handle);
        }

        return handle;
    }

    /// <summary>
    /// Removes a reader that was closed.
    /// </summary>
    /// <param name="handle">The reader.</param>
    /// <returns>True if the stream should be released now.</returns>
    public bool Remove(Handle handle)
    {
        lock (_lock)
        {
            _readers.Remove(handle);
            return TryRelease();
        }
    }

    /// <summary>
    /// Records that Jellyfin closed the stream.
    /// </summary>
    /// <returns>True if the stream should be released now; false while readers are left.</returns>
    public bool RequestClose()
    {
        lock (_lock)
        {
            _closeRequested = true;
            return TryRelease();
        }
    }

    /// <summary>
    /// Forgets readers that have not read for a while, so a player that hangs does not keep the channel forever.
    /// </summary>
    /// <param name="nowMs">The current time in milliseconds.</param>
    /// <param name="maxIdleMs">How long a reader may go without reading.</param>
    /// <param name="dropped">The number of readers forgotten.</param>
    /// <returns>True if the stream should be released now.</returns>
    public bool ReleaseIdle(long nowMs, long maxIdleMs, out int dropped)
    {
        lock (_lock)
        {
            dropped = _readers.RemoveWhere(r => nowMs - r.LastReadMs > maxIdleMs);
            return TryRelease();
        }
    }

    private bool TryRelease()
    {
        if (_closeRequested && !_released && _readers.Count == 0)
        {
            _released = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// One reader; remembers when it last read.
    /// </summary>
    internal sealed class Handle
    {
        private long _lastReadMs;

        /// <summary>
        /// Initializes a new instance of the <see cref="Handle"/> class.
        /// </summary>
        /// <param name="nowMs">The current time in milliseconds.</param>
        public Handle(long nowMs)
        {
            _lastReadMs = nowMs;
        }

        /// <summary>Gets the time of the last read in milliseconds.</summary>
        public long LastReadMs => Volatile.Read(ref _lastReadMs);

        /// <summary>
        /// Records a read.
        /// </summary>
        /// <param name="nowMs">The current time in milliseconds.</param>
        public void Touch(long nowMs) => Volatile.Write(ref _lastReadMs, nowMs);
    }
}
