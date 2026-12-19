using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Catalog;
using Jellyfin.Plugin.Init7Tv7.Epg;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.LiveTv;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Init7Tv7.LiveTv;

/// <summary>
/// Guide data straight from the Init7 API, without XMLTV. Channel IDs are the tuner's, so channels map by themselves.
/// </summary>
public sealed class Init7GuideProvider : IListingsProvider
{
    /// <summary>The listings provider type.</summary>
    public const string ProviderType = "init7tv7";

    private readonly ChannelCatalog _catalog;
    private readonly EpgStore _epg;
    private readonly PictureStore _pictures;
    private readonly ILogger<Init7GuideProvider> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="Init7GuideProvider"/> class.
    /// </summary>
    /// <param name="catalog">The channel catalog.</param>
    /// <param name="epg">The guide store.</param>
    /// <param name="pictures">The programme pictures from an optional XMLTV source.</param>
    /// <param name="logger">The logger.</param>
    public Init7GuideProvider(ChannelCatalog catalog, EpgStore epg, PictureStore pictures, ILogger<Init7GuideProvider> logger)
    {
        _catalog = catalog;
        _epg = epg;
        _pictures = pictures;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Init7 TV7";

    /// <inheritdoc />
    public string Type => ProviderType;

    /// <inheritdoc />
    public async Task<IEnumerable<ProgramInfo>> GetProgramsAsync(ListingsProviderInfo info, string channelId, DateTime startDateUtc, DateTime endDateUtc, CancellationToken cancellationToken)
    {
        var channel = await _catalog.FindAsync(channelId, cancellationToken).ConfigureAwait(false);
        if (channel is null)
        {
            return Enumerable.Empty<ProgramInfo>();
        }

        var config = Plugin.Instance?.Configuration;
        var programs = await _epg.GetProgramsAsync(channel.Key, startDateUtc, endDateUtc, cancellationToken).ConfigureAwait(false);
        bool images = config?.ProgramImages ?? true;
        if (images)
        {
            await _pictures.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        }

        return programs
            .Select(p => ProgramMapper.ToProgramInfo(
                p,
                channelId,
                config?.AllProgramsAsSeries ?? true,
                config?.ExtendedDescriptions ?? true,
                images,
                images && p.ImageUrl is null ? _pictures.Find(p.Key, p.StartUtc, p.Title) : null))
            .ToList();
    }

    /// <inheritdoc />
    public Task Validate(ListingsProviderInfo info, bool validateLogin, bool validateListings) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<List<NameIdPair>> GetLineups(ListingsProviderInfo info, string country, string location)
        => Task.FromResult(new List<NameIdPair> { new() { Name = "Init7 TV7", Id = "init7" } });

    /// <inheritdoc />
    public async Task<List<ChannelInfo>> GetChannels(ListingsProviderInfo info, CancellationToken cancellationToken)
    {
        var channels = await _catalog.GetChannelsAsync(false, cancellationToken).ConfigureAwait(false);
        _logger.LogDebug("Init7 TV7: guide channel list requested ({Count} channels)", channels.Count);
        return channels.Select(c => new ChannelInfo
        {
            Id = c.Id,
            Name = c.Name,
            Number = c.Number,
            ImageUrl = c.Logo,
            HasImage = !string.IsNullOrEmpty(c.Logo),
            ChannelType = c.IsRadio ? ChannelType.Radio : ChannelType.TV,
        }).ToList();
    }
}
