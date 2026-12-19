using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Init7Tv7.Api;
using Jellyfin.Plugin.Init7Tv7.Catalog;
using Jellyfin.Plugin.Init7Tv7.Epg;
using Jellyfin.Plugin.Init7Tv7.LiveTv;
using Jellyfin.Plugin.Init7Tv7.Streaming;
using Jellyfin.Plugin.Init7Tv7.Updates;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Init7Tv7.Controllers;

/// <summary>
/// Status and actions for the plugin settings page.
/// </summary>
[ApiController]
[Route("Init7Tv7")]
[Authorize(Policy = Policies.RequiresElevation)]
public class Init7Tv7Controller : ControllerBase
{
    private readonly Init7ApiClient _api;
    private readonly ChannelCatalog _catalog;
    private readonly EpgStore _epg;
    private readonly PictureStore _pictures;
    private readonly ReceiverManager _receivers;
    private readonly MediaInfoService _mediaInfo;
    private readonly LiveTvSetupService _setup;
    private readonly UpdateMonitor _updates;

    /// <summary>
    /// Initializes a new instance of the <see cref="Init7Tv7Controller"/> class.
    /// </summary>
    /// <param name="api">The API client.</param>
    /// <param name="catalog">The channel catalog.</param>
    /// <param name="epg">The guide store.</param>
    /// <param name="pictures">The programme pictures.</param>
    /// <param name="receivers">The receiver manager.</param>
    /// <param name="mediaInfo">The media info service.</param>
    /// <param name="setup">The setup service.</param>
    /// <param name="updates">The update monitor.</param>
    public Init7Tv7Controller(
        Init7ApiClient api,
        ChannelCatalog catalog,
        EpgStore epg,
        PictureStore pictures,
        ReceiverManager receivers,
        MediaInfoService mediaInfo,
        LiveTvSetupService setup,
        UpdateMonitor updates)
    {
        _api = api;
        _catalog = catalog;
        _epg = epg;
        _pictures = pictures;
        _receivers = receivers;
        _mediaInfo = mediaInfo;
        _setup = setup;
        _updates = updates;
    }

    /// <summary>
    /// Gets the plugin status.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The status.</returns>
    [HttpGet("Status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<StatusDto>> GetStatus(CancellationToken cancellationToken)
    {
        var allowed = await _api.GetAllowedAsync(cancellationToken).ConfigureAwait(false);
        var channels = _catalog.Current;
        return new StatusDto
        {
            ApiReachable = allowed is not null,
            Allowed = allowed?.Allowed ?? false,
            Ip = allowed?.Ip,
            Channels = channels.Count,
            FhdChannels = channels.Count(c => c.IsFhd),
            ChannelsLoadedUtc = _catalog.LoadedUtc == DateTime.MinValue ? null : _catalog.LoadedUtc,
            GuidePrograms = _epg.ProgramCount,
            GuideLoadedUtc = _epg.LastLoadUtc == DateTime.MinValue ? null : _epg.LastLoadUtc,
            CachedMediaInfo = _mediaInfo.CachedCount,
            PictureSource = !string.IsNullOrWhiteSpace(Plugin.Instance?.Configuration.PictureXmltvUrl),
            PicturePrograms = _pictures.Index.Count,
            PictureChannels = _pictures.Index.Channels,
            PicturesLoadedUtc = _pictures.LoadedUtc == DateTime.MinValue ? null : _pictures.LoadedUtc,
            PictureError = _pictures.Error,
            Receivers = _receivers.GetStatus().ToList(),
            Version = UpdateMonitor.Format(_updates.RunningVersion),
            PendingVersion = _updates.PendingVersion is null ? null : UpdateMonitor.Format(_updates.PendingVersion),
            RestartsWhenIdle = _updates.RestartsWhenIdle,
            RestartWaitsFor = _updates.BusyReason,
        };
    }

    /// <summary>
    /// Adds the tuner and the guide source to Live TV.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A message.</returns>
    [HttpPost("Setup")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<MessageDto>> Setup(CancellationToken cancellationToken)
    {
        var message = await _setup.EnsureSetupAsync(true, cancellationToken).ConfigureAwait(false);
        return new MessageDto { Message = message };
    }

    /// <summary>
    /// Reloads channels and guide and refreshes Jellyfin's guide.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A message.</returns>
    [HttpPost("Refresh")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<MessageDto>> Refresh(CancellationToken cancellationToken)
    {
        var channels = await _catalog.GetChannelsAsync(true, cancellationToken).ConfigureAwait(false);
        _epg.Clear();
        _pictures.Invalidate();
        bool queued = _setup.QueueGuideRefresh();
        return new MessageDto
        {
            Message = channels.Count + " Sender geladen." + (queued ? " Der Programmführer wird aktualisiert." : string.Empty),
        };
    }

    /// <summary>
    /// Clears the cached media info, so every channel is probed again on its next start.
    /// </summary>
    /// <returns>A message.</returns>
    [HttpPost("ClearMediaInfo")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<MessageDto> ClearMediaInfo()
    {
        _mediaInfo.Clear();
        return new MessageDto { Message = "Gespeicherte Stream-Informationen gelöscht." };
    }

    /// <summary>
    /// Status of the plugin.
    /// </summary>
    public class StatusDto
    {
        /// <summary>Gets or sets a value indicating whether the Init7 API answered.</summary>
        public bool ApiReachable { get; set; }

        /// <summary>Gets or sets a value indicating whether TV7 is allowed for this connection.</summary>
        public bool Allowed { get; set; }

        /// <summary>Gets or sets the IP Init7 sees.</summary>
        public string? Ip { get; set; }

        /// <summary>Gets or sets the number of channels.</summary>
        public int Channels { get; set; }

        /// <summary>Gets or sets the number of Full HD channels.</summary>
        public int FhdChannels { get; set; }

        /// <summary>Gets or sets when the channels were loaded.</summary>
        public DateTime? ChannelsLoadedUtc { get; set; }

        /// <summary>Gets or sets the number of guide programmes held.</summary>
        public int GuidePrograms { get; set; }

        /// <summary>Gets or sets when the guide was loaded.</summary>
        public DateTime? GuideLoadedUtc { get; set; }

        /// <summary>Gets or sets the number of cached media infos.</summary>
        public int CachedMediaInfo { get; set; }

        /// <summary>Gets or sets a value indicating whether a picture source is set.</summary>
        public bool PictureSource { get; set; }

        /// <summary>Gets or sets the number of programmes with a picture from the picture source.</summary>
        public int PicturePrograms { get; set; }

        /// <summary>Gets or sets the number of Init7 channels with pictures.</summary>
        public int PictureChannels { get; set; }

        /// <summary>Gets or sets when the pictures were loaded.</summary>
        public DateTime? PicturesLoadedUtc { get; set; }

        /// <summary>Gets or sets the last error of the picture source.</summary>
        public string? PictureError { get; set; }

        /// <summary>Gets or sets the receivers.</summary>
        public List<ReceiverStatus> Receivers { get; set; } = new();

        /// <summary>Gets or sets the running plugin version.</summary>
        public string Version { get; set; } = string.Empty;

        /// <summary>Gets or sets the installed version that waits for a restart of Jellyfin.</summary>
        public string? PendingVersion { get; set; }

        /// <summary>Gets or sets a value indicating whether Jellyfin restarts by itself once it is idle.</summary>
        public bool RestartsWhenIdle { get; set; }

        /// <summary>Gets or sets what the automatic restart is waiting for.</summary>
        public string? RestartWaitsFor { get; set; }
    }

    /// <summary>
    /// A message.
    /// </summary>
    public class MessageDto
    {
        /// <summary>Gets or sets the message.</summary>
        public string Message { get; set; } = string.Empty;
    }
}
