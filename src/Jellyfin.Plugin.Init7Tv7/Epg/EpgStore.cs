using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Api;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Init7Tv7.Epg;

/// <summary>
/// Loads the programme guide of all channels in 12-hour blocks and serves it per channel.
/// Jellyfin asks once per channel, so the guide is fetched in bulk and kept in memory.
/// </summary>
public sealed class EpgStore
{
    private static readonly TimeSpan BlockLength = TimeSpan.FromHours(12);
    private static readonly TimeSpan BlockMaxAge = TimeSpan.FromHours(3);
    private static readonly TimeSpan KeepPast = TimeSpan.FromHours(24);

    private readonly Init7ApiClient _api;
    private readonly ILogger<EpgStore> _logger;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private readonly object _dataLock = new();
    private readonly Dictionary<string, EpgProgram> _byPk = new(StringComparer.Ordinal);
    private readonly Dictionary<DateTime, DateTime> _blocks = new();
    private Dictionary<string, List<EpgProgram>> _byKey = new(StringComparer.Ordinal);
    private bool _indexDirty = true;
    private DateTime _lastLoadUtc = DateTime.MinValue;

    /// <summary>
    /// Initializes a new instance of the <see cref="EpgStore"/> class.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="logger">The logger.</param>
    public EpgStore(Init7ApiClient api, ILogger<EpgStore> logger)
    {
        _api = api;
        _logger = logger;
    }

    /// <summary>Gets the number of programmes held.</summary>
    public int ProgramCount
    {
        get
        {
            lock (_dataLock)
            {
                return _byPk.Count;
            }
        }
    }

    /// <summary>Gets the time of the last successful load.</summary>
    public DateTime LastLoadUtc => _lastLoadUtc;

    /// <summary>
    /// Gets the programmes of a channel overlapping a range, loading what is missing.
    /// </summary>
    /// <param name="key">The channel key.</param>
    /// <param name="startUtc">Range start.</param>
    /// <param name="endUtc">Range end.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The programmes sorted by start.</returns>
    public async Task<IReadOnlyList<EpgProgram>> GetProgramsAsync(string key, DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken)
    {
        await EnsureLoadedAsync(startUtc, endUtc, cancellationToken).ConfigureAwait(false);
        lock (_dataLock)
        {
            if (_indexDirty)
            {
                _byKey = _byPk.Values
                    .GroupBy(p => p.Key, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.OrderBy(p => p.StartUtc).ToList(), StringComparer.Ordinal);
                _indexDirty = false;
            }

            if (!_byKey.TryGetValue(key, out var list))
            {
                return Array.Empty<EpgProgram>();
            }

            var start = startUtc.ToUniversalTime();
            var end = endUtc.ToUniversalTime();
            return list.Where(p => p.EndUtc > start && p.StartUtc < end).ToList();
        }
    }

    /// <summary>
    /// Drops everything so the next request loads fresh data.
    /// </summary>
    public void Clear()
    {
        lock (_dataLock)
        {
            _byPk.Clear();
            _blocks.Clear();
            _byKey = new Dictionary<string, List<EpgProgram>>(StringComparer.Ordinal);
            _indexDirty = true;
        }
    }

    /// <summary>
    /// Makes sure all blocks of a range are loaded and not older than three hours.
    /// </summary>
    /// <param name="startUtc">Range start.</param>
    /// <param name="endUtc">Range end.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task EnsureLoadedAsync(DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        int days = Math.Clamp(Plugin.Instance?.Configuration.EpgDays ?? 4, 1, 14);
        var start = Max(startUtc.ToUniversalTime(), now - TimeSpan.FromHours(6));
        var end = Min(endUtc.ToUniversalTime(), now + TimeSpan.FromDays(days));
        if (end <= start)
        {
            return;
        }

        var needed = BlocksFor(start, end).Where(b => !IsFresh(b, now)).ToList();
        if (needed.Count == 0)
        {
            return;
        }

        await _loadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int loaded = 0;
            int received = 0;
            foreach (var block in needed)
            {
                if (IsFresh(block, DateTime.UtcNow))
                {
                    continue;
                }

                received += await LoadBlockAsync(block, cancellationToken).ConfigureAwait(false);
                loaded++;
            }

            Trim();
            if (loaded > 0)
            {
                int programmes;
                int channels;
                lock (_dataLock)
                {
                    programmes = _byPk.Count;
                    channels = _byPk.Values.Select(p => p.Key).Distinct(StringComparer.Ordinal).Count();
                }

                if (received == 0)
                {
                    _logger.LogWarning("Init7 TV7: the guide API returned no usable programmes for {Blocks} blocks; is TV7 allowed for this connection?", loaded);
                }
                else
                {
                    _logger.LogInformation("Init7 TV7: guide updated, {Programmes} programmes for {Channels} channels", programmes, channels);
                }
            }
        }
        finally
        {
            _loadLock.Release();
        }
    }

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    private static IEnumerable<DateTime> BlocksFor(DateTime start, DateTime end)
    {
        var block = new DateTime(start.Year, start.Month, start.Day, start.Hour < 12 ? 0 : 12, 0, 0, DateTimeKind.Utc);
        for (; block < end; block += BlockLength)
        {
            yield return block;
        }
    }

    private bool IsFresh(DateTime block, DateTime now)
    {
        lock (_dataLock)
        {
            return _blocks.TryGetValue(block, out var loaded) && now - loaded < BlockMaxAge;
        }
    }

    private async Task<int> LoadBlockAsync(DateTime block, CancellationToken cancellationToken)
    {
        var blockEnd = block + BlockLength;
        List<ApiEpgItem> items;
        try
        {
            items = await _api.GetEpgAsync(block, blockEnd, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Init7 TV7: guide block {Block:u} could not be loaded", block);
            return 0;
        }

        var fresh = new Dictionary<string, EpgProgram>(StringComparer.Ordinal);
        int unusable = 0;
        foreach (var item in items)
        {
            var program = EpgProgram.FromApi(item);
            if (program is not null)
            {
                fresh[program.Pk] = program;
            }
            else
            {
                unusable++;
            }
        }

        if (unusable > 0 && fresh.Count == 0)
        {
            _logger.LogWarning("Init7 TV7: none of the {Count} programmes of guide block {Block:u} has a channel address and times", unusable, block);
        }

        lock (_dataLock)
        {
            if (fresh.Count > 0)
            {
                // Programmes of this block the API no longer returns were cancelled or moved.
                var stale = _byPk.Values
                    .Where(p => p.EndUtc > block && p.StartUtc < blockEnd && !fresh.ContainsKey(p.Pk))
                    .Select(p => p.Pk)
                    .ToList();
                foreach (var pk in stale)
                {
                    _byPk.Remove(pk);
                }
            }

            foreach (var (pk, program) in fresh)
            {
                _byPk[pk] = program;
            }

            _blocks[block] = DateTime.UtcNow;
            _indexDirty = true;
        }

        _lastLoadUtc = DateTime.UtcNow;
        _logger.LogDebug("Init7 TV7: guide block {Block:u} loaded ({Count} programmes)", block, fresh.Count);
        return fresh.Count;
    }

    private void Trim()
    {
        var limit = DateTime.UtcNow - KeepPast;
        lock (_dataLock)
        {
            var old = _byPk.Values.Where(p => p.EndUtc < limit).Select(p => p.Pk).ToList();
            foreach (var pk in old)
            {
                _byPk.Remove(pk);
            }

            foreach (var block in _blocks.Keys.Where(b => b + BlockLength < limit).ToList())
            {
                _blocks.Remove(block);
            }

            if (old.Count > 0)
            {
                _indexDirty = true;
            }
        }
    }
}
