using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Api;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Init7Tv7.Catalog;

/// <summary>
/// Holds the channel lineup. Refreshes it from Init7 and keeps the last good copy on disk, so the channels
/// are there after a restart even when Init7 cannot be reached.
/// </summary>
public sealed class ChannelCatalog
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(6);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private readonly Init7ApiClient _api;
    private readonly ILogger<ChannelCatalog> _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private volatile IReadOnlyList<Init7Channel> _channels = Array.Empty<Init7Channel>();
    private Dictionary<string, Init7Channel> _byId = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _loadedUtc = DateTime.MinValue;
    private string _optionsKey = string.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="ChannelCatalog"/> class.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="logger">The logger.</param>
    public ChannelCatalog(Init7ApiClient api, ILogger<ChannelCatalog> logger)
    {
        _api = api;
        _logger = logger;
    }

    /// <summary>Gets the time of the last successful refresh.</summary>
    public DateTime LoadedUtc => _loadedUtc;

    /// <summary>Gets the current channels without loading.</summary>
    public IReadOnlyList<Init7Channel> Current => _channels;

    private static string CachePath => Path.Combine(Plugin.Instance?.DataFolderPath ?? Path.GetTempPath(), "channels.json");

    /// <summary>
    /// Gets the channels, refreshing them if they are old.
    /// </summary>
    /// <param name="forceRefresh">Whether to refresh now.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The channels.</returns>
    public async Task<IReadOnlyList<Init7Channel>> GetChannelsAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        var optionsKey = CurrentOptionsKey();
        if (!forceRefresh && _channels.Count > 0 && DateTime.UtcNow - _loadedUtc < MaxAge && optionsKey == _optionsKey)
        {
            return _channels;
        }

        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _channels.Count > 0 && DateTime.UtcNow - _loadedUtc < MaxAge && optionsKey == _optionsKey)
            {
                return _channels;
            }

            await RefreshAsync(optionsKey, cancellationToken).ConfigureAwait(false);
            return _channels;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>
    /// Finds a channel by its Jellyfin ID, loading the lineup if needed.
    /// </summary>
    /// <param name="id">The channel ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The channel or null.</returns>
    public async Task<Init7Channel?> FindAsync(string id, CancellationToken cancellationToken)
    {
        if (_byId.TryGetValue(id, out var channel))
        {
            return channel;
        }

        await GetChannelsAsync(false, cancellationToken).ConfigureAwait(false);
        return _byId.TryGetValue(id, out channel) ? channel : null;
    }

    /// <summary>
    /// Finds a channel by its ID without loading.
    /// </summary>
    /// <param name="id">The ID.</param>
    /// <returns>The channel or null.</returns>
    public Init7Channel? Find(string id) => _byId.TryGetValue(id, out var c) ? c : null;

    private static string CurrentOptionsKey()
    {
        var c = Plugin.Instance?.Configuration;
        return c is null ? string.Empty : string.Join('|', c.FhdMode, c.LanguageOrder, c.HiddenGroups, c.M3uUrl, c.FhdM3uUrl, c.ApiBaseUrl);
    }

    private async Task RefreshAsync(string optionsKey, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        var options = LineupOptions.From(config?.FhdMode, config?.LanguageOrder, config?.HiddenGroups);

        string m3u = string.Empty;
        string fhd = string.Empty;
        List<ApiChannel> apiChannels = new();

        var m3uTask = SafeText(config?.M3uUrl ?? "https://api.init7.net/tvchannels.m3u", cancellationToken);
        var fhdTask = options.Fhd == FhdMode.Off
            ? Task.FromResult(string.Empty)
            : SafeText(config?.FhdM3uUrl ?? "https://www.init7.net/files/srg-fhd-mc.m3u", cancellationToken);
        var apiTask = SafeChannels(cancellationToken);
        await Task.WhenAll(m3uTask, fhdTask, apiTask).ConfigureAwait(false);
        m3u = m3uTask.Result;
        fhd = fhdTask.Result;
        apiChannels = apiTask.Result;

        var lineup = LineupBuilder.Build(m3u, apiChannels, fhd, options);
        if (lineup.Count > 0)
        {
            SetChannels(lineup, optionsKey);
            await SaveCacheAsync(lineup).ConfigureAwait(false);
            _logger.LogInformation(
                "Init7 TV7: {Count} channels loaded ({Fhd} in Full HD)",
                lineup.Count,
                lineup.Count(c => c.IsFhd));
            return;
        }

        if (_channels.Count == 0)
        {
            var cached = await LoadCacheAsync().ConfigureAwait(false);
            if (cached.Count > 0)
            {
                SetChannels(cached, optionsKey, keepAge: true);
                _logger.LogWarning("Init7 TV7: channel list could not be loaded, using the saved list ({Count} channels)", cached.Count);
                return;
            }
        }

        if (_channels.Count > 0)
        {
            // Keep the list we have and try again in ten minutes.
            _loadedUtc = DateTime.UtcNow - MaxAge + TimeSpan.FromMinutes(10);
        }

        _logger.LogWarning("Init7 TV7: channel list could not be loaded");
    }

    private void SetChannels(IReadOnlyList<Init7Channel> channels, string optionsKey, bool keepAge = false)
    {
        _byId = channels.GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        _channels = channels;
        _optionsKey = optionsKey;
        _loadedUtc = keepAge ? DateTime.UtcNow - MaxAge + TimeSpan.FromMinutes(10) : DateTime.UtcNow;
    }

    private async Task<string> SafeText(string url, CancellationToken cancellationToken)
    {
        try
        {
            return await _api.GetTextAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Init7 TV7: could not load {Url}", url);
            return string.Empty;
        }
    }

    private async Task<List<ApiChannel>> SafeChannels(CancellationToken cancellationToken)
    {
        try
        {
            return await _api.GetChannelsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Init7 TV7: could not load the channel API");
            return new List<ApiChannel>();
        }
    }

    private async Task SaveCacheAsync(IReadOnlyList<Init7Channel> channels)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            var stream = File.Create(CachePath);
            await using (stream.ConfigureAwait(false))
            {
                await JsonSerializer.SerializeAsync(stream, channels, JsonOptions).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Init7 TV7: could not save the channel list");
        }
    }

    private async Task<List<Init7Channel>> LoadCacheAsync()
    {
        try
        {
            if (!File.Exists(CachePath))
            {
                return new List<Init7Channel>();
            }

            var stream = File.OpenRead(CachePath);
            await using (stream.ConfigureAwait(false))
            {
                return await JsonSerializer.DeserializeAsync<List<Init7Channel>>(stream, JsonOptions).ConfigureAwait(false) ?? new List<Init7Channel>();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogDebug(ex, "Init7 TV7: could not read the saved channel list");
            return new List<Init7Channel>();
        }
    }
}
