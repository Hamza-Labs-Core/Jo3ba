using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service implementation for managing channel and playlist subscriptions
/// </summary>
public partial class SubscriptionService : ISubscriptionService
{
    private readonly IFolderRepository? _folders;
    private readonly IChannelRepository _channelRepository;
    private readonly IPlaylistRepository _playlistRepository;
    private readonly IVideoRepository _videoRepository;
    private readonly IYtDlpRunner _ytdl;
    private readonly ILoggerService _logger;
    private readonly HttpClient _httpClient;
    private readonly AppSettings _settings;
    private readonly IVpnGatewayManager? _vpnGatewayManager;
    private readonly IChannelAvatarService _avatarService;
    private readonly LivestreamFeedReader _feeds;
    private readonly VideoThumbnailSaver _thumbnails;

    /// <summary>
    /// Takes the ended downloads of an address out of the queue. Trying one again after a check corrected the address of
    /// its video would add the old address to the library as another video.
    /// </summary>
    internal Func<string, Task>? RemoveEndedDownload { get; set; }

    /// <summary>Hands out the proxies of the proxy list. The app gives the one of downloads, so that a proxy resting there is not used here.</summary>
    internal ProxyRotator ProxyRotator
    {
        get => _thumbnails.ProxyRotator;
        set => _thumbnails.ProxyRotator = value;
    }

    /// <summary>The VPN route a check last succeeded on. Only a hint for which route to fetch pictures through.</summary>
    private volatile string? _workingRoute;

    private string DownloadFolder => string.IsNullOrWhiteSpace(_settings.DownloadFolder)
        ? AppPaths.DefaultDownloadFolder
        : _settings.DownloadFolder;

    public SubscriptionService(
        IChannelRepository channelRepository,
        IPlaylistRepository playlistRepository,
        IVideoRepository videoRepository,
        AppSettings settings,
        IVpnGatewayManager? vpnGatewayManager = null,
        IChannelAvatarService? avatarService = null,
        IFolderRepository? folderRepository = null,
        IDownloadRuleRepository? ruleRepository = null)
        : this(channelRepository, playlistRepository, videoRepository, settings, ytDlpRunner: null, vpnGatewayManager, avatarService, folderRepository, ruleRepository: ruleRepository)
    {
    }

    /// <inheritdoc/>
    public event EventHandler? DetailsLoaded;

    /// <inheritdoc/>
    public event EventHandler<LivestreamChange>? LivestreamChanged;

    internal SubscriptionService(
        IChannelRepository channelRepository,
        IPlaylistRepository playlistRepository,
        IVideoRepository videoRepository,
        AppSettings settings,
        IYtDlpRunner? ytDlpRunner,
        IVpnGatewayManager? vpnGatewayManager = null,
        IChannelAvatarService? avatarService = null,
        IFolderRepository? folderRepository = null,
        VideoThumbnailSaver? thumbnails = null,
        LivestreamFeedReader? feeds = null,
        IDownloadRuleRepository? ruleRepository = null)
    {
        _rules = ruleRepository;
        _thumbnails = thumbnails ?? new VideoThumbnailSaver(settings, vpnGatewayManager);
        // With a stand-in for yt-dlp (tests) no feed is read from the web unless a reader is given
        _feeds = feeds ?? (ytDlpRunner == null ? new LivestreamFeedReader(_thumbnails) : LivestreamFeedReader.None);
        _folders = folderRepository;
        _vpnGatewayManager = vpnGatewayManager;
        _logger = LoggerService.ForContext<SubscriptionService>();
        _channelRepository = channelRepository;
        _playlistRepository = playlistRepository;
        _videoRepository = videoRepository;
        _settings = settings;
        _httpClient = new HttpClient(new SettingsProxyHandler(() => _settings, () => ProxyRotator)) { Timeout = TimeSpan.FromSeconds(30) };
        _avatarService = avatarService ?? new ChannelAvatarService(_httpClient);

        _ytdl = ytDlpRunner ?? new YoutubeDlRunner(settings);
        _ytdl.YoutubeDLPath = settings.YtDlpPath;
        _ytdl.FFmpegPath = settings.FFmpegPath;

        _logger.LogInformation("SubscriptionService initialized: YtDlpPath={YtDlpPath}, FFmpegPath={FFmpegPath}",
            settings.YtDlpPath, settings.FFmpegPath);
    }

    /// <summary>
    /// Creates options for fetching channel/playlist videos
    /// </summary>
    private OptionSet CreateFetchOptions(string? vpnRoute) => CreateFetchOptions(vpnRoute, PlaylistRange.None, PlaylistOrder.Normal);

    /// <summary>
    /// Options for fetching the videos of a channel or playlist: the items of <paramref name="range"/>, or the
    /// whole list when it is empty (yt-dlp --playlist-start and --playlist-end), in
    /// <paramref name="order"/> (yt-dlp --playlist-reverse or --playlist-random), with the geo-restriction bypass and
    /// user agent of Settings → Network.
    /// </summary>
    internal OptionSet CreateFetchOptions(string? vpnRoute, PlaylistRange range, PlaylistOrder order, PlaylistFiles? files = null)
    {
        // YoutubeDLSharp reads the list with --flat-playlist: one quick request for all videos, whose entries
        // have no single thumbnail, only a list of sizes (see VideoThumbnailSaver.PictureUrl)
        var options = new OptionSet();
        // Use Android player client to bypass YouTube's n-parameter JavaScript challenge
        ExtractorArguments.AddDefault(options, "youtube:player_client=android,web");
        // The quick list has no dates; this adds about when each video was uploaded, for sorting (Video.ListedDate)
        options.AddCustomOption("--extractor-args", "youtubetab:approximate_date");
        range.ApplyTo(options);
        if (!range.IsEmpty)
            _logger.LogInformation("Check reads a playlist range: {Range} ({Arguments})",
                range.Describe(), range.Arguments);
        if (range.HasItems)
            _logger.LogInformation("Check reads an item list ({Items}); stop after known videos is not used", range.Items!);
        PlaylistOrders.ApplyTo(options, order);
        if (order != PlaylistOrder.Normal)
            _logger.LogInformation("Check reads the items in {Order} order ({Flag}); stop after known videos is not used",
                order, PlaylistOrders.Flag(order));
        ApplySiteAccess(options);
        // Upcoming streams have no formats yet; without this yt-dlp drops them from the list with an error
        options.AddCustomOption("--ignore-no-formats-error", true);
        files?.ApplyTo(options);
        ApplyRoute(options, vpnRoute);
        return options;
    }

    /// <summary>
    /// Shows a check's command above everything else it writes. When the VPN pool picks the route or the proxy list the
    /// proxy, or the tabs are asked for first (<see cref="TabAddressesForRangeAsync"/>), it is not known yet and shows
    /// right before it runs.
    /// </summary>
    private void ShowFirstCommand(string url, string? vpnRoute, PlaylistRange range, PlaylistOrder order, CheckCommandLog command, PlaylistFiles? files)
    {
        var routes = CheckRoutes(vpnRoute, _settings.VpnGateways);
        var takesFromList = SettingsProxy.List(_settings) != null && (routes[0] == null || VpnRoutes.IsDirect(routes[0]));
        // A connection Jo3ba runs gets the address of its relay (CheckRouteSession) when the check starts
        var isRelayed = _vpnGatewayManager != null && _settings.ManagedVpnRoutes.Any(r => r.Name.Equals(routes[0], StringComparison.OrdinalIgnoreCase));
        if (routes.Count == 1 && !takesFromList && !isRelayed && !(ReadsPart(range) && ChannelTabs.IsHome(url)))
            command.Show(url, CreateFetchOptions(routes[0], range, order, files));
    }

    /// <summary>Whether a check reads only some items of a list.</summary>
    private static bool ReadsPart(PlaylistRange range) => range.Start != null || range.End != null || range.HasItems;

    private OptionSet CreateMetadataOptions(string? vpnRoute)
    {
        var options = new OptionSet();
        ApplySiteAccess(options);
        ApplyRoute(options, vpnRoute);
        return options;
    }

    /// <summary>The VPN route, else the proxy of Settings → Network, as for downloads.</summary>
    private void ApplyRoute(OptionSet options, string? vpnRoute)
    {
        SettingsProxy.ApplyToFetch(options, _settings, ProxyRotator, vpnRoute, _logger);
        VpnRoutes.Apply(options, _settings.VpnGateways, vpnRoute);
    }

    /// <summary>The geo-restriction bypass and user agent of Settings → Network, which checks use as downloads do.</summary>
    private void ApplySiteAccess(OptionSet options)
    {
        var applied = NetworkArguments.ApplySiteAccess(options, _settings.Network);
        if (applied.Count > 0)
            _logger.LogDebug("Check uses site options from Settings: {Options}", string.Join(" ", applied));
    }

    /// <summary>
    /// Routes to try for a check, in order. App default (null) can use any gateway in the VPN pool.
    /// A pinned connection or Direct is used as chosen. Without gateways, App default is direct.
    /// </summary>
    internal static IReadOnlyList<string?> CheckRoutes(string? vpnRoute, string? gateways)
    {
        if (vpnRoute != null)
            return [vpnRoute];
        var pool = VpnRoutes.Automatic(gateways, Guid.NewGuid());
        return pool.Count == 0 ? [null] : pool.Select(route => (string?)route.Name).ToList();
    }

    /// <summary>
    /// Runs a check fetch through the channel's route. Starts the gateway first; when YouTube blocks the
    /// server or the tunnel fails, moves that pool connection to another server (a YouTube block marks the
    /// server blocked for good) and tries the next gateway.
    /// </summary>
    private async Task<RunResult<VideoData>> FetchThroughRouteAsync(
        string url,
        string? vpnRoute,
        Func<string?, OptionSet> createOptions,
        CancellationToken cancellationToken = default,
        CheckCommandLog? command = null)
    {
        var result = await RunThroughRouteAsync(url, vpnRoute, createOptions, cancellationToken, command);
        SubscriptionEntries.Prepare(result.Data, url);
        return result;
    }

    private Task<RunResult<VideoData>> FetchListAsync(string url, OptionSet options, CheckCommandLog? command, CancellationToken cancellationToken) =>
        command == null
            ? _ytdl.RunVideoDataFetchAsync(url, overrideOptions: options, ct: cancellationToken)
            : _ytdl.RunListFetchAsync(url, options, command.Step, cancellationToken);

    private async Task<RunResult<VideoData>> RunThroughRouteAsync(
        string url,
        string? vpnRoute,
        Func<string?, OptionSet> createOptions,
        CancellationToken cancellationToken,
        CheckCommandLog? command)
    {
        var routes = CheckRoutes(vpnRoute, _settings.VpnGateways);
        if (routes[0] == null || VpnRoutes.IsDirect(routes[0]))
        {
            OptionSet direct;
            try
            {
                direct = createOptions(routes[0]);
            }
            catch (InvalidOperationException ex)
            {
                // Never without a proxy while the proxy list is on
                _logger.LogWarning("Not checked: {Problem} URL={Url}", ex.Message, url);
                return new RunResult<VideoData>(false, [$"ERROR: {ex.Message}"], null!);
            }

            command?.Show(url, direct);
            return await FetchListAsync(url, direct, command, cancellationToken);
        }

        using var session = new CheckRouteSession(_vpnGatewayManager, _settings, routes.OfType<string>(), url, _logger);
        RunResult<VideoData>? last = null;
        var failures = 0;
        // Each round reads the list from its start. Within one, the relay may use many more servers.
        for (var round = 0; round < session.MaxTries && failures < 3; round++)
        {
            if (await session.NextAsync(cancellationToken) is not { } route)
                break;
            _logger.LogInformation("Checking through route: Route={Route}, URL={Url}", route, url);
            var options = createOptions(route);
            await using var relay = session.StartRelay(moved => command?.Note(moved), cancellationToken);
            if (relay != null)
                VpnRoutes.ApplyRelay(options, relay.Endpoint);
            command?.Show(url, options);
            var result = await FetchListAsync(url, options, command, cancellationToken);
            // Ends a move still going on, so that the route below is the one the fetch ended on
            if (relay != null)
                await relay.DisposeAsync();
            if (result.Success && result.Data != null)
            {
                _workingRoute = session.Route;
                if (relay is { Moves: > 0 })
                    _logger.LogInformation("Check read its list through several servers: Moves={Moves}, URL={Url}", relay.Moves, url);
                return result;
            }

            last = result;
            var errorType = DownloadService.ParseYtDlpError(result.ErrorOutput, url);
            if (!DownloadService.ShouldCycleRoute(url, errorType))
                return result;
            if (errorType != YtDlpErrorType.VpnRouteUnavailable)
                failures++;
            _logger.LogWarning("Check failed on route {Route} ({ErrorType})", session.Route ?? route, errorType);
            await session.LeaveAsync(DownloadService.IsServerBlock(url, errorType), errorType.ToString(), cancellationToken);
        }

        if (last == null)
            return new RunResult<VideoData>(false, [session.GaveUp ?? "ERROR: No route available for the check."], null!);
        // yt-dlp only says that its proxy refused it
        return session.GaveUp == null ? last : new RunResult<VideoData>(false, [.. last.ErrorOutput, session.GaveUp], last.Data!);
    }

    /// <inheritdoc />
    public Task<RunResult<VideoData>> FetchVideoAsync(string url, string? vpnRoute) => FetchVideoAsync(url, vpnRoute, withComments: false);

    /// <inheritdoc />
    public Task<RunResult<VideoData>> FetchVideoWithCommentsAsync(string url, string? vpnRoute) => FetchVideoAsync(url, vpnRoute, withComments: true);

    private OptionSet CreateVideoOptions(string? vpnRoute, bool withComments)
    {
        var options = CreateMetadataOptions(vpnRoute);
        // An upcoming stream has no formats yet; it must still report its live status and start time
        options.AddCustomOption("--ignore-no-formats-error", true);
        if (withComments)
            VideoComments.AddFetchOptions(options, _settings.Download.MaxComments);
        return options;
    }

    private async Task<RunResult<VideoData>> FetchVideoAsync(string url, string? vpnRoute, bool withComments)
    {
        _logger.LogInformation("Fetching one video: Url={Url}, Route={Route}, Comments={Comments}", url, vpnRoute ?? "(app default)", withComments);
        var result = await FetchThroughRouteAsync(url, vpnRoute, route => CreateVideoOptions(route, withComments));
        _logger.LogInformation("Fetched one video: Url={Url}, Success={Success}, LiveStatus={LiveStatus}",
            url, result.Success, result.Data?.LiveStatus.ToString() ?? "(none)");
        return result;
    }

    /// <summary>
    /// Fetches the videos of every address of a channel and merges them. Succeeds when at least one address
    /// answers; the errors of the others are kept in the output, marked with their address.
    /// </summary>
    private async Task<RunResult<VideoData>> FetchChannelAsync(Channel channel) =>
        (await FetchChannelWithStartsAsync(channel)).Result;

    /// <summary>
    /// <see cref="FetchChannelAsync"/>, and where each address's entries start in the merged list, so a check can
    /// count known videos for each address on its own.
    /// </summary>
    private async Task<(RunResult<VideoData> Result, int[] Starts)> FetchChannelWithStartsAsync(
        Channel channel, CancellationToken cancellationToken = default, CheckCommandLog? command = null, PlaylistFiles? files = null)
    {
        var range = PlaylistRange.For(channel);
        var urls = await TabAddressesForRangeAsync(channel, range, cancellationToken, command);
        var order = PlaylistOrders.For(channel);
        OptionSet CreateOptions(string? route) => CreateFetchOptions(route, range, order, files);
        if (urls.Count == 1)
        {
            var only = await FetchThroughRouteAsync(urls[0], channel.VpnRoute, CreateOptions, cancellationToken, command);
            if (!only.Success || only.Data == null || !ChannelTabLists.HasTabs(only.Data))
                return (only, [0]);
            var (videos, tabStarts) = Merge(ChannelTabLists.Of(only.Data), new HashSet<string>(StringComparer.Ordinal));
            _logger.LogInformation("Channel tabs read: Channel={Channel}, URL={Url}, Tabs={Tabs}, Entries={Count}",
                channel.Name, urls[0], tabStarts.Length, videos.Length);
            only.Data.Entries = videos;
            return (only, tabStarts);
        }

        var starts = new List<int>();

        VideoData? first = null;
        var entries = new List<VideoData>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var errors = new List<string>();
        foreach (var url in urls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await FetchThroughRouteAsync(url, channel.VpnRoute, CreateOptions, cancellationToken, command);
            if (!result.Success || result.Data == null)
            {
                _logger.LogWarning("Channel address failed: Channel={Channel}, URL={Url}", channel.Name, url);
                errors.Add($"{url}:");
                errors.AddRange(result.ErrorOutput ?? []);
                continue;
            }

            first ??= result.Data;
            var (found, foundStarts) = Merge(ChannelTabLists.Of(result.Data), seen);
            starts.AddRange(foundStarts.Select(start => start + entries.Count));
            entries.AddRange(found);
            _logger.LogInformation("Channel address checked: Channel={Channel}, URL={Url}, Entries={Count}", channel.Name, url, found.Length);
        }

        if (first == null)
            return (new RunResult<VideoData>(false, errors.ToArray(), null!), [0]);

        return (new RunResult<VideoData>(true, errors.ToArray(), new VideoData
        {
            ID = first.ID,
            Title = first.Title,
            ResultType = first.ResultType,
            Description = first.Description,
            Channel = first.Channel,
            ChannelID = first.ChannelID,
            UploaderID = first.UploaderID,
            ChannelFollowerCount = first.ChannelFollowerCount,
            Thumbnail = first.Thumbnail,
            Thumbnails = first.Thumbnails,
            Entries = entries.ToArray()
        }), starts.ToArray());
    }

    /// <summary>The lists one after the other, each video once, and where each list starts.</summary>
    private static (VideoData[] Entries, int[] Starts) Merge(IReadOnlyList<VideoData[]> lists, HashSet<string> seen)
    {
        var entries = new List<VideoData>();
        var starts = new List<int>();
        foreach (var list in lists)
        {
            starts.Add(entries.Count);
            entries.AddRange(list.Where(entry => string.IsNullOrEmpty(entry.WebpageUrl) || seen.Add(SubscriptionEntries.KeyOf(entry.WebpageUrl))));
        }

        return (entries.ToArray(), starts.ToArray());
    }

    /// <summary>
    /// A channel's addresses. With a playlist range, a plain channel address is replaced by those of its tabs:
    /// yt-dlp would count the tabs as items, so "from item 5" would give nothing.
    /// </summary>
    private async Task<IReadOnlyList<string>> TabAddressesForRangeAsync(
        Channel channel, PlaylistRange range, CancellationToken cancellationToken, CheckCommandLog? command)
    {
        if (!ReadsPart(range) || !channel.AllUrls.Any(ChannelTabs.IsHome))
            return channel.AllUrls;

        var urls = new List<string>();
        foreach (var url in channel.AllUrls)
        {
            var listing = ChannelTabs.IsHome(url)
                ? await FetchThroughRouteAsync(url, channel.VpnRoute, route => CreateListingOptions(route, 3), cancellationToken, command)
                : null;
            var found = listing is { Success: true, Data: { } data } && ChannelTabLists.HasTabs(data)
                ? data.Entries.Where(entry => entry?.Entries != null).Select(entry => entry.WebpageUrl).OfType<string>().ToList()
                : [];
            urls.AddRange(found.Count > 0 ? found : [url]);
        }

        return urls.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The channel's fetch for a check, and its missing details (description, picture, ID, followers) filled in from
    /// what the fetch returned, so a channel added without them (by an import, say) gets them with its next check.
    /// </summary>
    private async Task<(RunResult<VideoData> Result, int[] Starts)> FetchChannelForCheckAsync(
        Channel channel, CancellationToken cancellationToken = default, CheckCommandLog? command = null)
    {
        var fetched = await FetchChannelWithStartsAsync(channel, cancellationToken, command, await PlaylistFilesAsync(channel));
        if (fetched.Result.Success && fetched.Result.Data != null)
            await FillMissingChannelDetailsAsync(channel, fetched.Result.Data);
        return fetched;
    }

    /// <summary>Saves the details of <paramref name="data"/> the channel does not have yet; best effort, never fails a check.</summary>
    private async Task FillMissingChannelDetailsAsync(Channel channel, VideoData data)
    {
        try
        {
            var allowDirectMedia = !VpnRoutes.UsesVpn(channel.VpnRoute, _settings.VpnGateways);
            var filled = FillMissingDetails(channel, data, allowDirectMedia);
            var picture = allowDirectMedia ? (ChannelAvatarService.ExtractAvatarUrl(data) ?? channel.ThumbnailUrl) : null;
            var banner = allowDirectMedia ? (ChannelAvatarService.ExtractBannerUrl(data) ?? channel.BannerUrl) : null;

            if (allowDirectMedia &&
                ((!HasLocalFile(channel.ThumbnailFilePath) && !string.IsNullOrWhiteSpace(picture)) ||
                 (!HasLocalFile(channel.BannerFilePath) && !string.IsNullOrWhiteSpace(banner))))
            {
                var cached = await _avatarService.CacheChannelMediaAsync(channel, picture, banner);
                if (!string.IsNullOrWhiteSpace(cached.AvatarFilePath) && channel.ThumbnailFilePath != cached.AvatarFilePath)
                {
                    channel.ThumbnailFilePath = cached.AvatarFilePath;
                    filled.Add(nameof(Channel.ThumbnailFilePath));
                }

                if (!string.IsNullOrWhiteSpace(cached.BannerFilePath) && channel.BannerFilePath != cached.BannerFilePath)
                {
                    channel.BannerFilePath = cached.BannerFilePath;
                    filled.Add(nameof(Channel.BannerFilePath));
                }
            }

            if (filled.Count == 0)
                return;
            await _channelRepository.UpdateAsync(channel);
            _logger.LogInformation("Channel details filled in by a check: ChannelId={ChannelId}, Name={Name}, Filled={Filled}",
                channel.Id, channel.Name, string.Join(",", filled));
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Channel details not filled in: ChannelId={ChannelId}, Error={Error}", channel.Id, ex.Message);
        }
    }

    private static bool HasLocalFile(string? path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    /// <summary>
    /// Sets the details the channel is missing from a fetch of it: its description, picture address (not for a
    /// channel checked through a VPN, whose pictures are not loaded directly), YouTube ID, and follower count (always
    /// the latest). Its name is never changed. Returns the names of what was set.
    /// </summary>
    internal static List<string> FillMissingDetails(Channel channel, VideoData data, bool allowDirectMedia = true)
    {
        var filled = new List<string>();
        if (string.IsNullOrWhiteSpace(channel.Description) && !string.IsNullOrWhiteSpace(data.Description))
        {
            channel.Description = data.Description;
            filled.Add(nameof(Channel.Description));
        }

        if (string.IsNullOrWhiteSpace(channel.ChannelId) && (data.ChannelID ?? data.UploaderID) is { Length: > 0 } id)
        {
            channel.ChannelId = id;
            filled.Add(nameof(Channel.ChannelId));
        }

        if (data.ChannelFollowerCount is long followers && channel.SubscriberCount != followers)
        {
            channel.SubscriberCount = followers;
            filled.Add(nameof(Channel.SubscriberCount));
        }

        var canStoreWebMedia = allowDirectMedia && (string.IsNullOrWhiteSpace(channel.VpnRoute) || VpnRoutes.IsDirect(channel.VpnRoute));
        if (canStoreWebMedia && string.IsNullOrWhiteSpace(channel.ThumbnailUrl) && ChannelAvatarService.ExtractAvatarUrl(data) is { } picture)
        {
            channel.ThumbnailUrl = picture;
            filled.Add(nameof(Channel.ThumbnailUrl));
        }

        if (canStoreWebMedia && string.IsNullOrWhiteSpace(channel.BannerUrl) && ChannelAvatarService.ExtractBannerUrl(data) is { } banner)
        {
            channel.BannerUrl = banner;
            filled.Add(nameof(Channel.BannerUrl));
        }

        return filled;
    }

    /// <summary>
    /// The channel's picture in a fetch of it. yt-dlp gives a channel no single "thumbnail", only a list with its
    /// banners and its avatar: the uncropped avatar, else the largest square one.
    /// </summary>
    internal static string? ChannelPicture(VideoData data)
    {
        if (!string.IsNullOrWhiteSpace(data.Thumbnail))
            return data.Thumbnail;
        var thumbnails = data.Thumbnails ?? [];
        return thumbnails.FirstOrDefault(t => string.Equals(t.ID, "avatar_uncropped", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(t.Url))?.Url
            ?? thumbnails.Where(t => t.Width is > 0 && t.Width == t.Height && !string.IsNullOrEmpty(t.Url))
                .OrderByDescending(t => t.Width)
                .FirstOrDefault()?.Url;
    }

    /// <summary>
    /// The most entries a check of <paramref name="channel"/> reads: its playlist range for each of its addresses or tabs.
    /// </summary>
    private static int MaxEntries(Channel channel, int[] starts) => PlaylistRange.For(channel).ItemCount() is int count
        ? (int)Math.Min(int.MaxValue, (long)count * Math.Max(starts.Length, channel.AllUrls.Count))
        : int.MaxValue;

    /// <summary>The most entries a check of <paramref name="playlist"/> reads: the items of its playlist range.</summary>
    private static int MaxEntries(Playlist playlist) => PlaylistRange.For(playlist).ItemCount() ?? int.MaxValue;

    /// <summary>
    /// Whether a check that has taken <paramref name="newCount"/> new videos stops taking more (the playlist range's
    /// "at most N new videos"). Says so in the log and, when given, the check's output.
    /// </summary>
    private bool ReachedMaxNew(PlaylistRange range, int newCount, string name, Action<string>? output = null)
    {
        if (!range.ReachedMax(newCount))
            return false;
        _logger.LogInformation("Check of {Name} took its most new videos ({Max}, playlist range); later checks take the rest",
            name, range.MaxNew);
        output?.Invoke($"[{DateTime.Now:HH:mm:ss}] Took the most new videos for one check ({range.MaxNew}, playlist range). The rest are taken by later checks.");
        return true;
    }

    /// <summary>
    /// The "stop after N known videos" limit a check of <paramref name="channel"/> uses: the setting, off when its
    /// items come in another order (<see cref="PlaylistOrders.KnownVideoLimit"/>) or it reads an item list
    /// (<see cref="PlaylistRange.KnownVideoLimit"/>), and off while removed videos are looked for, since every listed
    /// video then gets its place in the list. Off too for a schedule that reads whole lists.
    /// </summary>
    internal int KnownVideoLimitFor(Channel channel) => _settings.TrackRemovedVideos || WholeListChecks.IsOn
        ? 0
        : PlaylistRange.For(channel).KnownVideoLimit(PlaylistOrders.KnownVideoLimit(_settings.StopCheckAfterKnownVideos, PlaylistOrders.For(channel)));

    private void LogStoppedEarly(Channel channel, KnownVideoLimit limit) =>
        _logger.LogInformation("Check of {ChannelName} (ID: {ChannelId}) does not read the rest of an address: {Reason}",
            channel.Name, channel.Id, limit.StoppedMessage);

    /// <summary>
    /// Said once in a playlist check's output when the known-videos limit is on: whether it is used for playlists
    /// too (Settings → Subscriptions), since most playlists are not newest first.
    /// </summary>
    private string? PlaylistLimitNote() => _settings.StopCheckAfterKnownVideos <= 0 || WholeListChecks.IsOn
        ? null
        : _settings.StopPlaylistCheckAfterKnownVideos
            ? $"Stops after {_settings.StopCheckAfterKnownVideos} known videos (setting, also for playlists)"
            : $"Playlists are not in date order, so 'stop after {_settings.StopCheckAfterKnownVideos} known videos' is not used";

    /// <inheritdoc />
    public async Task SetChannelFeedAsync(int channelId, string? feedUrl)
    {
        var channel = await _channelRepository.GetByIdAsync(channelId)
                      ?? throw new InvalidOperationException($"Channel not found: ID {channelId}");
        var feed = CheckedFeed(feedUrl, LivestreamFeedReader.DefaultFeed(channel));
        await _channelRepository.SetFeedAsync(channelId, feed);
        _logger.LogInformation("Channel feed set: ChannelId={ChannelId}, Feed={Feed}", channelId, feed ?? "(the site's own)");
    }

    /// <inheritdoc />
    public async Task SetPlaylistFeedAsync(int playlistId, string? feedUrl)
    {
        var playlist = await _playlistRepository.GetByIdAsync(playlistId)
                       ?? throw new InvalidOperationException($"Playlist not found: ID {playlistId}");
        var feed = CheckedFeed(feedUrl, LivestreamFeedReader.DefaultFeed(playlist));
        await _playlistRepository.SetFeedAsync(playlistId, feed);
        _logger.LogInformation("Playlist feed set: PlaylistId={PlaylistId}, Feed={Feed}", playlistId, feed ?? "(the site's own)");
    }

    private static string? CheckedFeed(string? feedUrl, string? defaultFeed)
    {
        var feed = LivestreamFeedReader.ToStore(feedUrl, defaultFeed);
        if (feed != null && (!SubscriptionUrls.IsWebAddress(feed) || feed.Any(char.IsWhiteSpace)))
            throw new ArgumentException(Loc.T("Subscriptions.EnterFeedUrl"));
        return feed;
    }

    /// <inheritdoc />
    public async Task<Channel> UpdateChannelUrlsAsync(int channelId, IEnumerable<string> urls)
    {
        var list = Channel.ParseUrls(string.Join("\n", urls));
        if (list.Count == 0)
            throw new ArgumentException("A channel needs at least one address.", nameof(urls));
        var invalid = list.FirstOrDefault(url =>
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps));
        if (invalid != null)
            throw new ArgumentException($"Not a web address: {invalid}", nameof(urls));

        var channel = await _channelRepository.GetByIdAsync(channelId)
                      ?? throw new InvalidOperationException($"Channel not found: ID {channelId}");
        var before = channel.AllUrls;
        ChannelTabs.SetAddresses(channel, list);
        await _channelRepository.UpdateAsync(channel);
        _logger.LogInformation("Channel addresses changed: Channel={Channel}, Before={Before}, After={After}",
            channel.Name, string.Join(" | ", before), string.Join(" | ", list));
        return channel;
    }

    /// <inheritdoc />
    public async Task UpdatePlaylistUrlAsync(int playlistId, string url)
    {
        var address = url.Trim();
        if (!SubscriptionUrls.IsWebAddress(address) || address.Any(char.IsWhiteSpace))
            throw new ArgumentException(Loc.T("Subscriptions.EnterPlaylistUrl"));

        await _playlistRepository.SetUrlAsync(playlistId, address, SubscriptionUrls.PlaylistIdOf(address));
        _logger.LogInformation("Saved playlist address for PlaylistId={PlaylistId}", playlistId);
    }

    public async Task SetChannelDownloadProfileAsync(int channelId, int? profileId)
    {
        await _channelRepository.SetDownloadProfileAsync(channelId, profileId);
        _logger.LogInformation("Channel download profile set: ChannelId={ChannelId}, ProfileId={ProfileId}",
            channelId, profileId?.ToString() ?? "none (Settings)");
    }

    public async Task SetPlaylistDownloadProfileAsync(int playlistId, int? profileId)
    {
        await _playlistRepository.SetDownloadProfileAsync(playlistId, profileId);
        _logger.LogInformation("Playlist download profile set: PlaylistId={PlaylistId}, ProfileId={ProfileId}",
            playlistId, profileId?.ToString() ?? "none (Settings)");
    }

    public async Task SetChannelFileNamesAsync(int channelId, Models.FileNameRules? rules)
    {
        var problem = FileNameTemplate.ValidateRules(rules);
        if (problem != null)
            throw new ArgumentException(problem, nameof(rules));
        await _channelRepository.SetFileNamesAsync(channelId, rules);
        _logger.LogInformation("Channel file names set: ChannelId={ChannelId}, FileNames={FileNames}",
            channelId, rules is { HasAny: true } ? rules.ToString() : "none (profile or Settings)");
    }

    public async Task SetPlaylistFileNamesAsync(int playlistId, Models.FileNameRules? rules)
    {
        var problem = FileNameTemplate.ValidateRules(rules);
        if (problem != null)
            throw new ArgumentException(problem, nameof(rules));
        await _playlistRepository.SetFileNamesAsync(playlistId, rules);
        _logger.LogInformation("Playlist file names set: PlaylistId={PlaylistId}, FileNames={FileNames}",
            playlistId, rules is { HasAny: true } ? rules.ToString() : "none (profile or Settings)");
    }

    public async Task SetChannelDownloadFolderAsync(int channelId, string? downloadFolder)
    {
        var normalized = ValidateDownloadFolder(downloadFolder);
        await _channelRepository.SetDownloadFolderAsync(channelId, normalized);
        _logger.LogInformation("Channel download folder set: ChannelId={ChannelId}, Folder={Folder}",
            channelId, normalized ?? "(default)");
    }

    public async Task SetPlaylistDownloadFolderAsync(int playlistId, string? downloadFolder)
    {
        var normalized = ValidateDownloadFolder(downloadFolder);
        await _playlistRepository.SetDownloadFolderAsync(playlistId, normalized);
        _logger.LogInformation("Playlist download folder set: PlaylistId={PlaylistId}, Folder={Folder}",
            playlistId, normalized ?? "(default)");
    }

    public async Task SetChannelSwitchesAsync(int channelId, bool dontCheck, bool dontDownload)
    {
        await _channelRepository.SetSwitchesAsync(channelId, dontCheck, dontDownload);
        _logger.LogInformation("Channel switches set: ChannelId={ChannelId}, DontCheck={DontCheck}, DontDownload={DontDownload}",
            channelId, dontCheck, dontDownload);
    }

    public async Task SetChannelAlwaysSimulateAsync(int channelId, bool alwaysSimulate)
    {
        await _channelRepository.SetAlwaysSimulateAsync(channelId, alwaysSimulate);
        _logger.LogInformation("Channel switch set: ChannelId={ChannelId}, AlwaysSimulate={AlwaysSimulate}", channelId, alwaysSimulate);
    }

    public async Task SetPlaylistSwitchesAsync(int playlistId, bool dontCheck, bool dontDownload)
    {
        await _playlistRepository.SetSwitchesAsync(playlistId, dontCheck, dontDownload);
        _logger.LogInformation("Playlist switches set: PlaylistId={PlaylistId}, DontCheck={DontCheck}, DontDownload={DontDownload}",
            playlistId, dontCheck, dontDownload);
    }

    public async Task SetPlaylistAlwaysSimulateAsync(int playlistId, bool alwaysSimulate)
    {
        await _playlistRepository.SetAlwaysSimulateAsync(playlistId, alwaysSimulate);
        _logger.LogInformation("Playlist switch set: PlaylistId={PlaylistId}, AlwaysSimulate={AlwaysSimulate}", playlistId, alwaysSimulate);
    }

    public async Task SetChannelVpnRouteAsync(int channelId, string? vpnRoute)
    {
        var normalized = VpnRoutes.Selection(vpnRoute);
        await _channelRepository.SetVpnRouteAsync(channelId, normalized);
        _logger.LogInformation("Channel VPN route set: ChannelId={ChannelId}, Route={Route}",
            channelId, normalized ?? "(app default)");
    }

    public async Task SetPlaylistVpnRouteAsync(int playlistId, string? vpnRoute)
    {
        var normalized = VpnRoutes.Selection(vpnRoute);
        await _playlistRepository.SetVpnRouteAsync(playlistId, normalized);
        _logger.LogInformation("Playlist VPN route set: PlaylistId={PlaylistId}, Route={Route}",
            playlistId, normalized ?? "(app default)");
    }

    public async Task SetChannelPlaylistRangeAsync(int channelId, PlaylistRange range)
    {
        ValidateRange(range);
        await _channelRepository.SetPlaylistRangeAsync(channelId, range);
        _logger.LogInformation("Channel playlist range set: ChannelId={ChannelId}, Range={Range}",
            channelId, range.IsEmpty ? "(from its profile)" : range.Describe());
    }

    public async Task SetPlaylistPlaylistRangeAsync(int playlistId, PlaylistRange range)
    {
        ValidateRange(range);
        await _playlistRepository.SetPlaylistRangeAsync(playlistId, range);
        _logger.LogInformation("Playlist playlist range set: PlaylistId={PlaylistId}, Range={Range}",
            playlistId, range.IsEmpty ? "(from its profile)" : range.Describe());
    }

    private static void ValidateRange(PlaylistRange range)
    {
        if (PlaylistRange.Validate(range.Start, range.End, range.MaxNew, range.Items) is { } problem)
            throw new ArgumentException(problem, nameof(range));
    }

    public async Task UpdateChannelMediaPathsAsync(int channelId, string? thumbnailFilePath, string? bannerFilePath)
    {
        await _channelRepository.UpdateMediaPathsAsync(channelId, thumbnailFilePath, bannerFilePath);
        _logger.LogDebug("Channel local media paths updated: ChannelId={ChannelId}, Avatar={Avatar}, Banner={Banner}",
            channelId, thumbnailFilePath ?? "(unchanged)", bannerFilePath ?? "(unchanged)");
    }

    private static string? ValidateDownloadFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return null;

        var trimmed = folder.Trim().Trim('"');
        if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            throw new ArgumentException("The download folder path contains invalid characters.", nameof(folder));

        return trimmed;
    }

    #region Channel Operations

    public Task<Channel> SubscribeToChannelAsync(string url, bool autoDownload = false)
        => SubscribeToChannelAsync(url, autoDownload, null);

    public async Task<Channel> SubscribeToChannelAsync(string url, bool autoDownload, string? vpnRoute)
    {
        var stopwatch = Stopwatch.StartNew();
        _logger.LogDebug("SubscribeToChannelAsync started: URL={Url}, AutoDownload={AutoDownload}", url, autoDownload);

        try
        {
            // Check if already exists
            var existing = await _channelRepository.GetByUrlAsync(url);
            if (existing != null)
            {
                if (!existing.IsSubscribed || vpnRoute != null && VpnRoutes.Selection(vpnRoute) != existing.VpnRoute)
                {
                    _logger.LogInformation("Re-subscribing to existing channel: Name={Name}, ChannelId={ChannelId}",
                        existing.Name, existing.Id);
                    if (!existing.IsSubscribed)
                    {
                        existing.IsSubscribed = true;
                        existing.AutoDownload = autoDownload;
                    }
                    if (vpnRoute != null)
                        existing.VpnRoute = VpnRoutes.Selection(vpnRoute);
                    if (existing.VpnRoute != null)
                        existing.ThumbnailUrl = null;
                    existing.BannerUrl = null;
                    var updated = await _channelRepository.UpdateAsync(existing);

                    stopwatch.Stop();
                    _logger.LogPerformance("SubscribeToChannel", stopwatch.Elapsed, new
                    {
                        Url = url,
                        ChannelId = existing.Id,
                        ChannelName = existing.Name,
                        AutoDownload = autoDownload,
                        IsNewSubscription = false
                    });

                    return updated;
                }

                _logger.LogInformation("Channel already subscribed: Name={Name}, ChannelId={ChannelId}",
                    existing.Name, existing.Id);
                return existing;
            }

            // Create new channel
            _logger.LogInformation("Creating new channel subscription: URL={Url}, AutoDownload={AutoDownload}",
                url, autoDownload);

            var channel = new Channel
            {
                Url = url,
                Name = PendingName, // Will be updated when metadata is fetched
                IsSubscribed = true,
                AutoDownload = autoDownload,
                VpnRoute = VpnRoutes.Selection(vpnRoute),
                CreatedAt = DateTime.UtcNow
            };

            channel = await _channelRepository.AddAsync(channel);
            _logger.LogDebug("Channel added to database: ChannelId={ChannelId}", channel.Id);

            stopwatch.Stop();
            _logger.LogPerformance("SubscribeToChannel", stopwatch.Elapsed, new
            {
                Url = url,
                ChannelId = channel.Id,
                AutoDownload = autoDownload,
                IsNewSubscription = true
            });

            _logger.LogInformation("Channel subscription created: ChannelId={ChannelId}, Duration={Duration}ms",
                channel.Id, stopwatch.ElapsedMilliseconds);

            // Fetch metadata in background (don't await to avoid blocking)
            _ = Task.Run(async () =>
            {
                try
                {
                    await FetchChannelMetadataAsync(channel);
                    DetailsLoaded?.Invoke(this, EventArgs.Empty);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to fetch channel metadata for URL: {Url}", channel.Url);
                    // Metadata fetch failed, but subscription still created
                }
            });

            return channel;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Failed to subscribe to channel: URL={Url}, Duration={Duration}ms",
                url, stopwatch.ElapsedMilliseconds);
            throw;
        }
    }

    public async Task UnsubscribeFromChannelAsync(int channelId)
    {
        var channel = await _channelRepository.GetByIdAsync(channelId);
        if (channel != null)
        {
            channel.IsSubscribed = false;
            channel.AutoDownload = false;
            await _channelRepository.UpdateAsync(channel);
        }
    }

    public async Task<IEnumerable<Channel>> GetAllChannelSubscriptionsAsync()
    {
        var channels = (await _channelRepository.GetSubscribedAsync()).ToList();
        var counts = await _channelRepository.GetVideoCountsAsync();
        var pending = await _videoRepository.GetPendingCountsAsync(playlists: false);

        foreach (var channel in channels)
        {
            channel.VideoCount = counts.GetValueOrDefault(channel.Id);
            channel.PendingDownloadCount = pending.GetValueOrDefault(channel.Id);
        }

        return channels;
    }

    public async Task<IReadOnlyList<Video>> GetChannelVideosAsync(int channelId, int limit)
    {
        var videos = await _videoRepository.GetByChannelIdAsync(channelId);
        return videos.Take(limit).ToList();
    }

    public async Task<Channel?> GetChannelByIdAsync(int channelId)
    {
        return await _channelRepository.GetByIdAsync(channelId);
    }

    public async Task UpdateChannelSettingsAsync(int channelId, bool autoDownload)
    {
        var channel = await _channelRepository.GetByIdAsync(channelId);
        if (channel != null)
        {
            channel.AutoDownload = autoDownload;
            await _channelRepository.UpdateAsync(channel);
        }
    }

    #endregion

    #region Adding Many

    /// <summary>How many rows of a list are saved in one database transaction.</summary>
    internal const int AddManyBatchSize = 50;

    /// <summary>
    /// Where the job that fetches the details of added channels writes what it does. The Queue's operations list
    /// by default; tests replace it.
    /// </summary>
    internal Func<string, IOperationLog> OperationLogFactory { get; init; } = QueueOperationLog.Start;

    private async Task<SubscriptionMatcher> CreateMatcherAsync() =>
        new(await _channelRepository.GetAllAsync(), await _playlistRepository.GetAllAsync());

    /// <inheritdoc />
    public async Task<IReadOnlyList<SubscriptionMatch>> MatchManyAsync(IReadOnlyList<SubscriptionCandidate> candidates)
    {
        var stopwatch = Stopwatch.StartNew();
        var matcher = await CreateMatcherAsync();
        var matches = candidates.Select(matcher.Match).ToList();
        _logger.LogInformation(
            "Subscriptions matched: Candidates={Count}, New={New}, Merge={Merge}, Resubscribe={Resubscribe}, Already={Already}, Invalid={Invalid}, Duration={Duration}ms",
            matches.Count, matches.Count(m => m.State == MatchState.New), matches.Count(m => m.State == MatchState.Merge),
            matches.Count(m => m.State == MatchState.Resubscribe), matches.Count(m => m.State == MatchState.AlreadySubscribed),
            matches.Count(m => m.State == MatchState.Invalid), stopwatch.ElapsedMilliseconds);
        return matches;
    }

    /// <inheritdoc />
    public async Task<AddManyResult> AddManyAsync(
        IReadOnlyList<SubscriptionCandidate> candidates,
        bool autoDownload,
        string? vpnRoute,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation("AddManyAsync started: Candidates={Count}, AutoDownload={AutoDownload}, VpnRoute={VpnRoute}",
            candidates.Count, autoDownload, vpnRoute ?? "(default)");

        var matcher = await CreateMatcherAsync();
        var outcomes = new List<(SubscriptionCandidate Candidate, AddOutcome Outcome, string Message, Channel? Channel, Playlist? Playlist)>();
        var newChannels = new List<Channel>();
        var newPlaylists = new List<Playlist>();
        var batch = new Batch();
        var route = VpnRoutes.Selection(vpnRoute);
        var cancelled = false;

        for (var index = 0; index < candidates.Count; index++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            var candidate = candidates[index];
            try
            {
                outcomes.Add(candidate.Kind == SubscriptionKind.Playlist
                    ? AddOnePlaylist(candidate, matcher, batch, newPlaylists, autoDownload, route)
                    : AddOneChannel(candidate, matcher, batch, newChannels, autoDownload, route));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not add subscription: URL={Url}", candidate.Url);
                outcomes.Add((candidate, AddOutcome.Failed, $"Could not add {candidate.Url}: {ex.Message}", null, null));
            }

            var last = outcomes[^1];
            _logger.LogInformation("Subscription {Outcome}: URL={Url}, Title={Title}, Line={Line}",
                last.Outcome, candidate.Url, candidate.Title ?? "", candidate.LineNumber);
            if (index + 1 - batch.Since >= AddManyBatchSize)
                await SaveBatchAsync(batch, index + 1);
            progress?.Report(index + 1);
        }

        await SaveBatchAsync(batch, outcomes.Count);

        var lines = outcomes
            .Select(o => new AddManyLine(o.Candidate, o.Outcome, o.Message, o.Channel?.Id, o.Playlist?.Id))
            .ToList();
        var fetch = newChannels.Count + newPlaylists.Count > 0
            ? Task.Run(() => FetchDetailsOfNewAsync(newChannels, newPlaylists))
            : Task.CompletedTask;
        var result = new AddManyResult(lines, cancelled, fetch);
        _logger.LogInformation("AddManyAsync finished: {Summary}, Cancelled={Cancelled}, Duration={Duration}ms",
            result.Summary, cancelled, stopwatch.ElapsedMilliseconds);
        return result;
    }

    /// <summary>The rows of a list not saved yet.</summary>
    private sealed class Batch
    {
        public List<Channel> AddedChannels { get; } = new();
        public List<Channel> ChangedChannels { get; } = new();
        public List<Playlist> AddedPlaylists { get; } = new();
        public List<Playlist> ChangedPlaylists { get; } = new();

        /// <summary>How many rows of the list were handled when the batch was last saved.</summary>
        public int Since { get; set; }

        public void Changed(Channel channel)
        {
            // A new channel is saved with its changes; a saved one is saved again
            if (channel.Id != 0 && !ChangedChannels.Contains(channel))
                ChangedChannels.Add(channel);
        }

        public void Changed(Playlist playlist)
        {
            if (playlist.Id != 0 && !ChangedPlaylists.Contains(playlist))
                ChangedPlaylists.Add(playlist);
        }
    }

    private async Task SaveBatchAsync(Batch batch, int handled)
    {
        var count = batch.AddedChannels.Count + batch.ChangedChannels.Count + batch.AddedPlaylists.Count + batch.ChangedPlaylists.Count;
        if (count > 0)
        {
            if (batch.AddedChannels.Count + batch.ChangedChannels.Count > 0)
                await _channelRepository.SaveManyAsync(batch.AddedChannels, batch.ChangedChannels);
            if (batch.AddedPlaylists.Count + batch.ChangedPlaylists.Count > 0)
                await _playlistRepository.SaveManyAsync(batch.AddedPlaylists, batch.ChangedPlaylists);
            _logger.LogInformation(
                "Subscription batch saved: Handled={Handled}, NewChannels={NewChannels}, ChangedChannels={ChangedChannels}, NewPlaylists={NewPlaylists}, ChangedPlaylists={ChangedPlaylists}",
                handled, batch.AddedChannels.Count, batch.ChangedChannels.Count, batch.AddedPlaylists.Count, batch.ChangedPlaylists.Count);
        }

        batch.AddedChannels.Clear();
        batch.ChangedChannels.Clear();
        batch.AddedPlaylists.Clear();
        batch.ChangedPlaylists.Clear();
        batch.Since = handled;
    }

    private static (SubscriptionCandidate, AddOutcome, string, Channel?, Playlist?) AddOneChannel(
        SubscriptionCandidate candidate, SubscriptionMatcher matcher, Batch batch, List<Channel> newChannels, bool autoDownload, string? route)
    {
        var match = matcher.Match(candidate);
        var (existing, _) = matcher.FindChannel(candidate);
        switch (match.State)
        {
            case MatchState.Invalid:
                return (candidate, AddOutcome.Invalid, $"Not a valid URL: {candidate.Url}", null, null);

            case MatchState.Merge:
                AddUrl(existing!, candidate.Url);
                batch.Changed(existing!);
                matcher.Register(existing!);
                return (candidate, AddOutcome.Merged, $"Merged {candidate.Url} into {existing!.Name} as another URL", existing, null);

            case MatchState.Resubscribe:
                existing!.IsSubscribed = true;
                existing.AutoDownload = autoDownload;
                existing.CustomName = candidate.CustomName ?? existing.CustomName;
                existing.LibraryFolderId = candidate.LibraryFolderId ?? existing.LibraryFolderId;
                var addedUrl = !existing.AllUrls.Any(u => SubscriptionUrls.Key(u) == SubscriptionUrls.Key(candidate.Url));
                if (addedUrl)
                    AddUrl(existing, candidate.Url);
                batch.Changed(existing);
                matcher.Register(existing);
                return (candidate, AddOutcome.Resubscribed,
                    $"Subscribed again to {existing.Name}{(addedUrl ? $", with {candidate.Url} as another URL" : "")}", existing, null);

            case MatchState.AlreadySubscribed:
                return (candidate, AddOutcome.AlreadySubscribed, $"Already subscribed: {existing!.Name}", existing, null);

            default:
                var channel = new Channel
                {
                    Url = candidate.Url.Trim(),
                    Name = string.IsNullOrWhiteSpace(candidate.Title) ? PendingName : candidate.Title.Trim(),
                    CustomName = candidate.CustomName,
                    LibraryFolderId = candidate.LibraryFolderId,
                    ChannelId = candidate.ChannelId ?? SubscriptionUrls.ChannelIdOf(candidate.Url),
                    IsSubscribed = true,
                    AutoDownload = autoDownload,
                    VpnRoute = route,
                    // No folder yet: it gets one at its first download, like a channel added with + Add
                    DownloadFolder = null,
                    CreatedAt = DateTime.UtcNow
                };
                batch.AddedChannels.Add(channel);
                newChannels.Add(channel);
                matcher.Register(channel);
                var duplicate = match.PossibleDuplicateOf == null
                    ? ""
                    : $" (possible duplicate of {match.PossibleDuplicateOf}: same name, not merged)";
                return (candidate, AddOutcome.Added, $"Added channel {channel.DisplayName} ({channel.Url}){duplicate}", channel, null);
        }
    }

    private static (SubscriptionCandidate, AddOutcome, string, Channel?, Playlist?) AddOnePlaylist(
        SubscriptionCandidate candidate, SubscriptionMatcher matcher, Batch batch, List<Playlist> newPlaylists, bool autoDownload, string? route)
    {
        var match = matcher.Match(candidate);
        var existing = matcher.FindPlaylist(candidate);
        switch (match.State)
        {
            case MatchState.Invalid:
                return (candidate, AddOutcome.Invalid, $"Not a valid URL: {candidate.Url}", null, null);

            case MatchState.Resubscribe:
                existing!.IsSubscribed = true;
                existing.AutoDownload = autoDownload;
                existing.CustomName = candidate.CustomName ?? existing.CustomName;
                existing.LibraryFolderId = candidate.LibraryFolderId ?? existing.LibraryFolderId;
                batch.Changed(existing);
                return (candidate, AddOutcome.Resubscribed, $"Subscribed again to playlist {existing.Name}", null, existing);

            case MatchState.AlreadySubscribed:
                return (candidate, AddOutcome.AlreadySubscribed, $"Already subscribed: playlist {existing!.Name}", null, existing);

            default:
                var playlist = new Playlist
                {
                    Url = candidate.Url.Trim(),
                    Name = string.IsNullOrWhiteSpace(candidate.Title) ? PendingName : candidate.Title.Trim(),
                    CustomName = candidate.CustomName,
                    LibraryFolderId = candidate.LibraryFolderId,
                    PlaylistId = SubscriptionUrls.PlaylistIdOf(candidate.Url),
                    IsSubscribed = true,
                    AutoDownload = autoDownload,
                    VpnRoute = route,
                    DownloadFolder = null,
                    CreatedAt = DateTime.UtcNow
                };
                batch.AddedPlaylists.Add(playlist);
                newPlaylists.Add(playlist);
                matcher.Register(playlist);
                return (candidate, AddOutcome.Added, $"Added playlist {playlist.DisplayName} ({playlist.Url})", null, playlist);
        }
    }

    /// <summary>Adds an address to a channel's extra addresses, without blanks or repeats, like editing its URLs does.</summary>
    private static void AddUrl(Channel channel, string url)
    {
        var list = Channel.ParseUrls(string.Join("\n", channel.AllUrls.Append(url.Trim())));
        channel.ExtraUrls = list.Count > 1 ? string.Join("\n", list.Skip(1)) : null;
    }

    /// <summary>
    /// Fetches the names, pictures and descriptions of the channels and playlists just added, a few at a time,
    /// as one operation in the Queue.
    /// </summary>
    private async Task FetchDetailsOfNewAsync(IReadOnlyList<Channel> channels, IReadOnlyList<Playlist> playlists)
    {
        var items = channels.Cast<object>().Concat(playlists).ToList();
        var total = items.Count;
        var stopwatch = Stopwatch.StartNew();
        IOperationLog? log = null;
        try
        {
            log = OperationLogFactory(Loc.F("Operation.FetchDetails", total));
            _logger.LogInformation("Fetching details of new subscriptions: Count={Count}, AtATime={Parallel}", total, MetadataFetchQueue.MaxParallel);
            var done = 0;
            var fetched = await MetadataFetchQueue.RunAsync(items,
                async (item, _) =>
                {
                    var ok = item is Channel channel
                        ? await TryFetchChannelMetadataAsync(channel)
                        : await TryFetchPlaylistMetadataAsync((Playlist)item);
                    if (!ok)
                        throw new InvalidOperationException("yt-dlp could not read it; the next check tries again");
                },
                (item, error) =>
                {
                    var (name, url) = item is Channel c ? (c.Name, c.Url) : (((Playlist)item).Name, ((Playlist)item).Url);
                    var count = Interlocked.Increment(ref done);
                    log.Line(error == null ? $"{name}: details fetched" : $"{name} ({url}): {error.Message}");
                    log.Progress(count, total);
                    if (count % 10 == 0 || count == total)
                        DetailsLoaded?.Invoke(this, EventArgs.Empty);
                });

            var summary = $"Fetched the details of {fetched} of {total} channel(s) and playlist(s)";
            log.Finish(true, summary);
            _logger.LogInformation("{Summary} in {Duration}ms", summary, stopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fetching details of new subscriptions failed");
            log?.Finish(false, $"Fetching details stopped: {ex.Message}");
        }
    }

    #endregion

    #region Playlist Operations

    public Task<Playlist> SubscribeToPlaylistAsync(string url, bool autoDownload = false)
        => SubscribeToPlaylistAsync(url, autoDownload, null);

    public async Task<Playlist> SubscribeToPlaylistAsync(string url, bool autoDownload, string? vpnRoute)
    {
        // Check if already exists
        var existing = await _playlistRepository.GetByUrlAsync(url);
        if (existing != null)
        {
            if (!existing.IsSubscribed || vpnRoute != null && VpnRoutes.Selection(vpnRoute) != existing.VpnRoute)
            {
                if (!existing.IsSubscribed)
                {
                    existing.IsSubscribed = true;
                    existing.AutoDownload = autoDownload;
                }
                if (vpnRoute != null)
                {
                    existing.VpnRoute = VpnRoutes.Selection(vpnRoute);
                }
                if (existing.VpnRoute != null)
                    existing.ThumbnailUrl = null;
                return await _playlistRepository.UpdateAsync(existing);
            }
            return existing;
        }

        // Create new playlist
        var playlist = new Playlist
        {
            Url = url,
            Name = PendingName, // Will be updated when metadata is fetched
            IsSubscribed = true,
            AutoDownload = autoDownload,
            VpnRoute = VpnRoutes.Selection(vpnRoute),
            CreatedAt = DateTime.UtcNow
        };

        playlist = await _playlistRepository.AddAsync(playlist);

        // Fetch metadata in background (don't await to avoid blocking)
        _ = Task.Run(async () =>
        {
            try
            {
                await FetchPlaylistMetadataAsync(playlist);
                DetailsLoaded?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to fetch playlist metadata for URL: {Url}", playlist.Url);
                // Metadata fetch failed, but subscription still created
            }
        });

        return playlist;
    }

    public async Task UnsubscribeFromPlaylistAsync(int playlistId)
    {
        var playlist = await _playlistRepository.GetByIdAsync(playlistId);
        if (playlist != null)
        {
            playlist.IsSubscribed = false;
            playlist.AutoDownload = false;
            await _playlistRepository.UpdateAsync(playlist);
        }
    }

    public async Task<IEnumerable<Playlist>> GetAllPlaylistSubscriptionsAsync()
    {
        var playlists = (await _playlistRepository.GetSubscribedAsync()).ToList();
        var counts = await _playlistRepository.GetVideoCountsAsync();
        var pending = await _videoRepository.GetPendingCountsAsync(playlists: true);

        foreach (var playlist in playlists)
        {
            playlist.VideoCount = counts.GetValueOrDefault(playlist.Id);
            playlist.PendingDownloadCount = pending.GetValueOrDefault(playlist.Id);
        }

        return playlists;
    }

    public async Task<Playlist?> GetPlaylistByIdAsync(int playlistId)
    {
        return await _playlistRepository.GetByIdAsync(playlistId);
    }

    public async Task UpdatePlaylistSettingsAsync(int playlistId, bool autoDownload)
    {
        var playlist = await _playlistRepository.GetByIdAsync(playlistId);
        if (playlist != null)
        {
            playlist.AutoDownload = autoDownload;
            await _playlistRepository.UpdateAsync(playlist);
        }
    }

    #endregion

    #region Metadata Fetching

    public async Task<Channel> FetchChannelMetadataAsync(Channel channel)
    {
        await TryFetchChannelMetadataAsync(channel);
        return channel;
    }

    /// <summary>Fills in the channel's name, picture and other details from yt-dlp. False when it could not.</summary>
    private async Task<bool> TryFetchChannelMetadataAsync(Channel channel)
    {
        try
        {
            // Fetch channel/playlist metadata (yt-dlp treats channels as playlists)
            var result = await FetchThroughRouteAsync(channel.Url, channel.VpnRoute, CreateMetadataOptions);

            if (result.Success && result.Data != null)
            {
                var data = result.Data;

                // Update channel with metadata
                channel.Name = data.Title ?? data.Uploader ?? channel.Name;
                channel.Description = data.Description;
                var allowDirectMedia = !VpnRoutes.UsesVpn(channel.VpnRoute, _settings.VpnGateways);
                channel.ThumbnailUrl = allowDirectMedia ? ChannelAvatarService.ExtractAvatarUrl(data) : null;
                channel.BannerUrl = allowDirectMedia ? ChannelAvatarService.ExtractBannerUrl(data) : null;
                channel.ChannelId = data.ChannelID ?? data.UploaderID;

                // For channels, yt-dlp might return playlist data
                if (!string.IsNullOrEmpty(data.Channel))
                {
                    channel.Name = data.Channel;
                }

                if (data.ChannelFollowerCount.HasValue)
                {
                    channel.SubscriberCount = data.ChannelFollowerCount.Value;
                }

                if (allowDirectMedia && (!string.IsNullOrWhiteSpace(channel.ThumbnailUrl) || !string.IsNullOrWhiteSpace(channel.BannerUrl)))
                {
                    var cached = await _avatarService.CacheChannelMediaAsync(channel, channel.ThumbnailUrl, channel.BannerUrl);
                    if (!string.IsNullOrWhiteSpace(cached.AvatarFilePath))
                        channel.ThumbnailFilePath = cached.AvatarFilePath;
                    if (!string.IsNullOrWhiteSpace(cached.BannerFilePath))
                        channel.BannerFilePath = cached.BannerFilePath;
                }

                await _channelRepository.UpdateAsync(channel);
                return true;
            }

            _logger.LogWarning("Channel details not fetched: URL={Url}, Error={Error}", channel.Url,
                string.Join(" ", YtDlpOutput.GetErrors(result.ErrorOutput)));
        }
        catch (Exception ex)
        {
            // Log error but don't throw - metadata fetch is best effort
            _logger.LogError(ex, "Failed to fetch channel metadata for URL: {Url}", channel.Url);
        }

        return false;
    }

    public async Task<Playlist> FetchPlaylistMetadataAsync(Playlist playlist)
    {
        await TryFetchPlaylistMetadataAsync(playlist);
        return playlist;
    }

    /// <summary>Fills in the playlist's name, picture and channel from yt-dlp. False when it could not.</summary>
    private async Task<bool> TryFetchPlaylistMetadataAsync(Playlist playlist)
    {
        try
        {
            // Fetch playlist metadata
            var result = await FetchThroughRouteAsync(playlist.Url, playlist.VpnRoute, CreateMetadataOptions);

            if (result.Success && result.Data != null)
            {
                var data = result.Data;

                // Update playlist with metadata
                playlist.Name = data.Title ?? playlist.Name;
                playlist.Description = data.Description;
                playlist.ThumbnailUrl = DirectPictureUrl(data, playlist.VpnRoute);

                // Link to channel if available
                if (!string.IsNullOrEmpty(data.ChannelID))
                {
                    var channel = await _channelRepository.GetByChannelIdAsync(data.ChannelID);
                    if (channel != null)
                    {
                        playlist.ChannelId = channel.Id;
                    }
                }

                await _playlistRepository.UpdateAsync(playlist);
                return true;
            }

            _logger.LogWarning("Playlist details not fetched: URL={Url}, Error={Error}", playlist.Url,
                string.Join(" ", YtDlpOutput.GetErrors(result.ErrorOutput)));
        }
        catch (Exception ex)
        {
            // Log error but don't throw - metadata fetch is best effort
            _logger.LogError(ex, "Failed to fetch playlist metadata for URL: {Url}", playlist.Url);
        }

        return false;
    }

    #endregion

    #region Check for New Videos

    private async Task<SubscriptionFileCheck> StartFileCheckAsync(
        Channel? channel = null, Playlist? playlist = null, IReadOnlyList<VideoData>? listed = null) => new()
        {
            Listed = listed?.Select(entry => entry.WebpageUrl).Where(url => !string.IsNullOrEmpty(url)).ToList() ?? [],
            Switches = await FolderSwitches.LoadAsync(_folders),
            DeletedKeys = await _videoRepository.GetDeletedKeysAsync() ?? new HashSet<string>(),
            OtherSiteChannelId = channel?.AllUrls.Any(SubscriptionEntries.IsOtherSite) == true ? channel.Id : null,
            OtherSitePlaylistId = SubscriptionEntries.IsOtherSite(playlist?.Url) ? playlist!.Id : null
        };

    private static string DescribeSavedVideo(Video video, string id, SubscriptionFileCheck files)
    {
        if (video.IsFileRemoved)
            return $"Previously removed: {id}";
        if (string.IsNullOrWhiteSpace(video.FilePath))
            return $"Marked complete without a linked file: {id}";
        if (files.IsUnverified(video))
            return $"Unverified file in another channel: {id} - {video.FilePath}";
        if (!Path.IsPathFullyQualified(video.FilePath) || !files.Present.Exists(video.FilePath))
            return $"File unavailable or drive offline: {id} - {video.FilePath}";
        return $"Downloaded: {id} - {video.FilePath}";
    }

    private async Task<(Video? Existing, bool Skip)> CheckEntryAsync(
        VideoData entry, SubscriptionFileCheck files, Action<string>? log = null, List<int>? playlistVideoIds = null)
    {
        if (SubscriptionUrls.IsChannelId(entry.ID))
        {
            log?.Invoke($"  Skipped channel listing: {entry.ID}");
            return (null, true);
        }

        if (string.IsNullOrEmpty(entry.WebpageUrl))
        {
            log?.Invoke($"  Skipped, the list gives no address of its own: {entry.ID}");
            _logger.LogInformation("Video skipped, the list gives no address of its own: Id={Id}, Title={Title}", entry.ID, entry.Title ?? "(none)");
            return (null, true);
        }

        if (SubscriptionEntries.IsList(entry))
        {
            log?.Invoke($"  Skipped list, it is no video: {entry.ID}");
            return (null, true);
        }

        var placeholder = IsPlaceholder(entry);
        var existing = await _videoRepository.CheckSubscriptionEntryAsync(entry.ID, placeholder, files, entry.WebpageUrl);
        foreach (var replaced in files.ReplacedAddresses)
        {
            _logger.LogInformation("Address of a video corrected by a check: From={From}, To={To}", replaced, entry.WebpageUrl);
            if (RemoveEndedDownload != null)
                await RemoveEndedDownload(replaced);
        }

        files.ReplacedAddresses.Clear();
        if (existing == null && files.DeletedKeys.Contains(SubscriptionEntries.KeyOf(entry.WebpageUrl)))
        {
            log?.Invoke($"  Deleted from the library, skipped video: {entry.ID}");
            _logger.LogDebug("Video skipped, it was removed with its files: Url={Url}", entry.WebpageUrl);
            return (null, true);
        }

        if (existing != null && files.SkipCheck(existing))
        {
            playlistVideoIds?.Add(existing.Id);
            log?.Invoke($"  Don't check is on, skipped video: {entry.ID}");
            return (existing, true);
        }
        if (existing != null && !placeholder)
        {
            await GiveSiteTitleAsync(existing, entry, files);
            if (existing.OtherTitleFrom(entry.Title) is var other && other != existing.OtherTitle)
            {
                await _videoRepository.SetOtherTitleAsync(existing.Id, other);
                existing.OtherTitle = other;
                _logger.LogDebug("Other title of a video taken from the list: VideoId={VideoId}, Title={Title}", existing.Id, other ?? "(none)");
            }
        }

        if (!placeholder && existing?.IsMissing != true)
        {
            if (existing?.IsDownloaded == true)
                files.Downloaded.Add(existing);
            return (existing, false);
        }

        // Preserve membership for a library copy, but never create a row for a placeholder.
        if (existing != null)
            playlistVideoIds?.Add(existing.Id);
        log?.Invoke($"  Skipped unavailable video: {entry.ID}");
        return (existing, true);
    }

    /// <summary>
    /// yt-dlp names a video it got no title for after its ID ("youtube video #abc"), and so does the library entry of
    /// such a file. The list knows the real title: a check gives it to the entry, and once it has finished to the files
    /// named that way (<see cref="RenameFilesOfChecksAsync"/>).
    /// </summary>
    private async Task GiveSiteTitleAsync(Video video, VideoData entry, SubscriptionFileCheck files)
    {
        if (FileNameRefresh.IsTitleOfId(video.OriginalTitle ?? video.Title, entry.ID))
        {
            if (string.IsNullOrWhiteSpace(entry.Title) || FileNameRefresh.IsTitleOfId(entry.Title, entry.ID))
                return;
            await _videoRepository.UpdateMetadataAsync(video.Id, new VideoMetadataUpdate { Title = entry.Title });
            _logger.LogInformation("Title of a video without one taken from the list: VideoId={VideoId}, Title={Title}", video.Id, entry.Title);
            video.SetTitleFromSite(entry.Title);
        }

        if (video.IsDownloaded && !string.IsNullOrEmpty(video.FilePath) && !files.NameIsProof(video) &&
            FileNameRefresh.IsTitleOfId(Path.GetFileNameWithoutExtension(video.FilePath), entry.ID))
            files.NamedAfterId.Add(video);
    }

    public async Task<IEnumerable<Video>> CheckChannelForNewVideosAsync(int channelId) => await CheckChannelForNewVideosAsync(channelId, null);

    /// <param name="countFound">Counts each video added to the library; gives the limit when the check is to stop there.</param>
    private async Task<IEnumerable<Video>> CheckChannelForNewVideosAsync(int channelId, Func<string?>? countFound, CancellationToken cancellationToken = default)
    {
        using var checkActivity = new LibraryActivity();
        var stopwatch = Stopwatch.StartNew();
        _logger.LogDebug("CheckChannelForNewVideosAsync started: ChannelId={ChannelId}", channelId);

        var channel = await _channelRepository.GetByIdAsync(channelId);
        if (channel == null)
        {
            _logger.LogWarning("Channel not found: ChannelId={ChannelId}", channelId);
            return Array.Empty<Video>();
        }

        if (await AddsNoVideosAsync(channel, null))
            return (await ListUnlistedAsync(channel, null, null, cancellationToken, countFound: countFound)).NewVideos;

        _logger.LogInformation("Checking channel for new videos: Name={Name}, ChannelId={ChannelId}, URL={Url}",
            channel.Name, channelId, channel.Url);

        var newVideos = new List<Video>();
        var addedCount = 0;

        string? error = null;
        string? warnings = null;
        var stopped = false;
        try
        {
            // Fetch latest videos from channel using yt-dlp data fetch
            var (result, starts) = await FetchChannelForCheckAsync(channel, cancellationToken);
            _logger.LogDebug("yt-dlp fetch completed for channel: ChannelId={ChannelId}, Success={Success}",
                channelId, result.Success);

            error = result.Success && result.Data != null ? null : VpnRoutes.DescribeError(channel.VpnRoute, GetCheckError(result.ErrorOutput));
            warnings = GetCheckWarnings(result.ErrorOutput);

            if (result.Success && result.Data != null)
            {
                // Check if this is a playlist/channel result with entries
                var entries = result.Data.Entries;
                if (entries == null || entries.Count() == 0)
                {
                    // Single video result, skip
                    _logger.LogInformation("Channel {ChannelName} returned single video, not a playlist", channel.Name);
                }
                else
                {
                    // Process each video entry from the channel
                    var limit = await StartLimitAsync(channel, starts);
                    var older = new OlderVideoHold(channel.WholeListRead, PlaylistRange.For(channel), PlaylistOrders.For(channel), starts, entries.Length);
                    var listOrder = new ChannelListOrder(PlaylistOrders.For(channel), starts, channel.Id);
                    var index = -1;
                    string? stoppedBy = null;
                    var files = await StartFileCheckAsync(channel, listed: entries);
                    var pictures = new List<(Video Video, VideoData Entry)>();
                    var nested = new NestedLists(this, entries, starts, limit, channel.VpnRoute,
                        () => ReachedMaxNew(PlaylistRange.For(channel), newVideos.Count, channel.Name), null, cancellationToken);
                    await foreach (var entry in nested.ReadAsync(MaxEntries(channel, starts)))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        index++;
                        if (!limit.ShouldRead(index) || string.IsNullOrEmpty(entry.ID))
                            continue;

                        var (existingVideo, skip) = await CheckEntryAsync(entry, files);
                        if (skip)
                            continue;
                        var isDownloaded = existingVideo?.IsDownloaded == true;

                        if (isDownloaded)
                        {
                            listOrder.Found(index, existingVideo!, entry);
                            if (limit.Downloaded())
                                LogStoppedEarly(channel, limit);
                        }
                        else
                        {
                            if (ReachedMaxNew(PlaylistRange.For(channel), newVideos.Count, channel.Name))
                                break;
                            var (video, isNew) = await GetOrAddChannelVideoAsync(entry, channel, existingVideo);
                            listOrder.Found(index, video, entry);
                            pictures.Add((video, entry));
                            older.Found(index, video);
                            if (limit.NotDownloaded(video, known: !isNew, ChannelListOrder.DateOf(entry)))
                                LogStoppedEarly(channel, limit);
                            if (isNew)
                            {
                                addedCount++;
                            }

                            if (files.FoundFirst(video.Id))
                            {
                                newVideos.Add(files.Switches.ForQueue(video, channel));
                            }

                            if (isNew && StopsAtRunLimit(countFound, channel.Name, null) is { } reached)
                            {
                                stoppedBy = reached;
                                break;
                            }
                        }
                    }

                    await SaveListOrderAsync(listOrder, channel);
                    await AddStreamsFromFeedAsync(channel, null, newVideos, pictures, files, null, cancellationToken);
                    await FinishOlderVideosAsync(older, _channelRepository.SetWholeListReadAsync, channel.Id, channel.Name,
                        older.ReadEverything(limit.StoppedEarly || stoppedBy != null, newVideos.Count, nested.Errors(result.ErrorOutput)));
                    if (stoppedBy == null)
                    {
                        await FinishReadingAsync(channel, newVideos.Count, nested.Errors(result.ErrorOutput));
                        await CompareWithListAsync(channel, nested.Listed, nested.Errors(result.ErrorOutput));
                    }

                    await SavePicturesAsync(pictures, channel.VpnRoute, _ => channel.Name, background: true);
                    LeaveForAfterCheck(files, pictures, channel, null, cancellationToken: cancellationToken);
                }
            }

            stopwatch.Stop();

            _logger.LogPerformance("CheckChannelForNewVideos", stopwatch.Elapsed, new
            {
                ChannelId = channelId,
                ChannelName = channel.Name,
                NewVideosFound = newVideos.Count,
                VideosAdded = addedCount,
                TotalEntriesProcessed = result.Data?.Entries?.Count() ?? 0
            });

            _logger.LogInformation("Checked channel {ChannelName} - found {Count} videos to download ({AddedCount} added to library) in {Duration}s",
                channel.Name, newVideos.Count, addedCount, stopwatch.Elapsed.TotalSeconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            stopped = true;
            _logger.LogInformation("Channel check cancelled: {ChannelName} (ID: {ChannelId})", channel.Name, channelId);
            throw;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            stopwatch.Stop();
            _logger.LogError(ex, "Failed to check channel {ChannelName} (ID: {ChannelId}) for new videos after {Duration}ms",
                channel.Name, channelId, stopwatch.ElapsedMilliseconds);
        }
        finally
        {
            if (!stopped)
                await RecordCheckAsync(_channelRepository.RecordCheckAsync, channel.Id, error, warnings);
        }

        return newVideos;
    }

    public async Task<ChannelCheckResult> CheckChannelForNewVideosWithDetailsAsync(int channelId)
    {
        using var checkActivity = new LibraryActivity();
        var result = new ChannelCheckResult();
        var stopwatch = Stopwatch.StartNew();

        var command = new CheckCommandLog(result.ToolOutput.Add, _settings);
        var channel = await _channelRepository.GetByIdAsync(channelId);
        if (channel != null)
            ShowFirstCommand(channel.Url, channel.VpnRoute, PlaylistRange.For(channel), PlaylistOrders.For(channel), command, await PlaylistFilesAsync(channel));
        result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Starting channel check for ID: {channelId}");

        if (channel == null)
        {
            result.Success = false;
            result.ErrorMessage = $"Channel not found: ID {channelId}";
            result.ToolOutput.Add($"[ERROR] Channel not found: ID {channelId}");
            return result;
        }

        if (await AddsNoVideosAsync(channel, null))
            return await ListUnlistedAsync(channel, null, null, default, command);

        result.ChannelName = channel.Name;
        result.Url = channel.Url;
        result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Channel: {channel.Name}");
        result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] URL: {string.Join(", ", channel.AllUrls)}");
        result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Running yt-dlp data fetch...");

        try
        {
            // Fetch latest videos from channel using yt-dlp data fetch
            var (fetchResult, starts) = await FetchChannelForCheckAsync(channel, command: command);
            result.Warnings = GetCheckWarnings(fetchResult.ErrorOutput);

            // Log yt-dlp output
            YtDlpText.ShowCheckErrors(fetchResult.ErrorOutput, _settings, result.ToolOutput.Add);

            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] yt-dlp result: Success={fetchResult.Success}");

            if (!fetchResult.Success)
            {
                result.Success = false;
                result.ErrorMessage = VpnRoutes.DescribeError(channel.VpnRoute, GetCheckError(fetchResult.ErrorOutput));
                result.ToolOutput.Add($"[ERROR] yt-dlp fetch failed");
                return result;
            }

            if (fetchResult.Data == null)
            {
                result.Success = false;
                result.ErrorMessage = "yt-dlp returned no data";
                result.ToolOutput.Add($"[ERROR] yt-dlp returned null data");
                return result;
            }

            // Log data info
            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Data type: {fetchResult.Data.ResultType}");
            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Data ID: {fetchResult.Data.ID}");
            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Data title: {fetchResult.Data.Title}");

            // Check if this is a playlist/channel result with entries
            var entries = fetchResult.Data.Entries;
            if (entries == null || !entries.Any())
            {
                result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] No entries found in result (single video or empty channel)");
                result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Entry count in response: {fetchResult.Data.Entries?.Count() ?? 0}");
                result.Success = true;
                return result;
            }

            var entryList = entries.ToList();
            result.TotalEntriesFound = entryList.Count;
            var totalToProcess = Math.Min(entryList.Count, MaxEntries(channel, starts));
            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Total entries found: {entryList.Count}");
            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Processing {totalToProcess} videos...");

            // Process each video entry from the channel
            int processed = 0;
            var limit = await StartLimitAsync(channel, starts);
            var older = new OlderVideoHold(channel.WholeListRead, PlaylistRange.For(channel), PlaylistOrders.For(channel), starts, entryList.Count);
            var listOrder = new ChannelListOrder(PlaylistOrders.For(channel), starts, channel.Id);
            var files = await StartFileCheckAsync(channel, listed: entryList);
            var pictures = new List<(Video Video, VideoData Entry)>();
            var nested = new NestedLists(this, entryList, starts, limit, channel.VpnRoute,
                () => ReachedMaxNew(PlaylistRange.For(channel), result.NewVideos.Count, channel.Name, result.ToolOutput.Add), result.ToolOutput.Add, default);
            await foreach (var entry in nested.ReadAsync(MaxEntries(channel, starts)))
            {
                processed++;
                totalToProcess = nested.Total;
                if (!limit.ShouldRead(processed - 1))
                    continue;

                if (string.IsNullOrEmpty(entry.ID))
                {
                    result.ToolOutput.Add($"  [{processed}/{totalToProcess}] Skipped: no ID");
                    continue;
                }

                var (existingVideo, skip) = await CheckEntryAsync(entry, files, result.ToolOutput.Add);
                if (skip)
                    continue;
                var isDownloaded = existingVideo?.IsDownloaded == true;

                if (isDownloaded)
                {
                    result.ExistingVideosSkipped++;
                    result.ToolOutput.Add($"  [{processed}/{totalToProcess}] {DescribeSavedVideo(existingVideo!, entry.ID, files)}");
                    listOrder.Found(processed - 1, existingVideo!, entry);
                    if (limit.Downloaded())
                    {
                        result.ToolOutput.Add($"  {limit.StoppedMessage}: the rest of this address is not read");
                        LogStoppedEarly(channel, limit);
                    }

                    continue;
                }

                if (ReachedMaxNew(PlaylistRange.For(channel), result.NewVideos.Count, channel.Name, result.ToolOutput.Add))
                    break;
                var (video, isNew) = await GetOrAddChannelVideoAsync(entry, channel, existingVideo);
                listOrder.Found(processed - 1, video, entry);
                pictures.Add((video, entry));
                older.Found(processed - 1, video);
                if (files.FoundFirst(video.Id))
                {
                    result.NewVideos.Add(files.Switches.ForQueue(video, channel));
                }

                var label = LiveStatusText.CheckLabel(video.LiveStatus, video.LiveStartsAt) ?? (isNew ? "NEW" : "KNOWN");
                result.ToolOutput.Add($"  [{processed}/{totalToProcess}] {label}: {entry.ID} - {(entry.Title?.Length > 40 ? entry.Title[..40] : entry.Title ?? "Untitled")}...");
                if (limit.NotDownloaded(video, known: !isNew, ChannelListOrder.DateOf(entry)))
                {
                    result.ToolOutput.Add($"  {limit.StoppedMessage}: the rest of this address is not read");
                    LogStoppedEarly(channel, limit);
                }
            }

            await SaveListOrderAsync(listOrder, channel);
            await AddStreamsFromFeedAsync(channel, null, result.NewVideos, pictures, files, result.ToolOutput.Add, default);
            await FinishOlderVideosAsync(older, _channelRepository.SetWholeListReadAsync, channel.Id, channel.Name,
                older.ReadEverything(limit.StoppedEarly, result.NewVideos.Count, nested.Errors(fetchResult.ErrorOutput)), result.ToolOutput.Add);
            await FinishReadingAsync(channel, result.NewVideos.Count, nested.Errors(fetchResult.ErrorOutput));
            await CompareWithListAsync(channel, nested.Listed, nested.Errors(fetchResult.ErrorOutput), result.ToolOutput.Add);
            result.TotalEntriesFound = nested.Listed.Count;
            await SavePicturesAsync(pictures, channel.VpnRoute, _ => channel.Name, log: result.ToolOutput.Add);
            LeaveForAfterCheck(files, pictures, channel, null);

            stopwatch.Stop();
            result.Success = true;
            result.ToolOutput.Add(FormattableString.Invariant($"[{DateTime.Now:HH:mm:ss}] Completed in {stopwatch.Elapsed.TotalSeconds:F1}s"));
            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Summary: {result.NewVideos.Count} new, {result.ExistingVideosSkipped} existing, {result.TotalEntriesFound} total");
            if (limit.StoppedEarly)
            {
                result.StoppedEarly = true;
                result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] {limit.StoppedMessage}");
            }

            _logger.LogInformation("Checked channel {ChannelName} with details - found {Count} new videos",
                channel.Name, result.NewVideos.Count);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            result.Success = false;
            result.ErrorMessage = ex.Message;
            result.ToolOutput.Add($"[ERROR] Exception: {ex.GetType().Name}: {ex.Message}");
            if (ex.InnerException != null)
            {
                result.ToolOutput.Add($"[ERROR] Inner: {ex.InnerException.Message}");
            }
            _logger.LogError(ex, "Failed to check channel {ChannelName} for new videos with details", channel?.Name);
        }
        finally
        {
            await RecordCheckAsync(_channelRepository.RecordCheckAsync, channel.Id, result.ErrorMessage, result.Warnings);
        }

        return result;
    }

    public Task<ChannelCheckResult> CheckChannelForNewVideosStreamingAsync(int channelId, Action<string> output) =>
        CheckChannelForNewVideosStreamingAsync(channelId, output, CancellationToken.None);

    public Task<ChannelCheckResult> CheckChannelForNewVideosStreamingAsync(int channelId, Action<string> output, CancellationToken cancellationToken) =>
        CheckChannelForNewVideosStreamingAsync(channelId, output, null, cancellationToken);

    public async Task<ChannelCheckResult> CheckChannelForNewVideosStreamingAsync(int channelId, Action<string> output, Func<string?>? countFound, CancellationToken cancellationToken)
    {
        using var checkActivity = new LibraryActivity();
        var result = new ChannelCheckResult();
        var stopwatch = Stopwatch.StartNew();

        void Log(string msg) { output(msg); result.ToolOutput.Add(msg); }

        var command = new CheckCommandLog(Log, _settings);
        var channel = await _channelRepository.GetByIdAsync(channelId);
        if (channel != null)
            ShowFirstCommand(channel.Url, channel.VpnRoute, PlaylistRange.For(channel), PlaylistOrders.For(channel), command, await PlaylistFilesAsync(channel));
        Log($"[{DateTime.Now:HH:mm:ss}] Starting channel check for ID: {channelId}");

        if (channel == null)
        {
            result.Success = false;
            result.ErrorMessage = $"Channel not found: ID {channelId}";
            Log($"[ERROR] Channel not found: ID {channelId}");
            return result;
        }

        if (await AddsNoVideosAsync(channel, null))
            return await ListUnlistedAsync(channel, null, output, cancellationToken, command, countFound);

        result.ChannelName = channel.Name;
        result.Url = channel.Url;
        Log($"[{DateTime.Now:HH:mm:ss}] Channel: {channel.Name}");
        Log($"[{DateTime.Now:HH:mm:ss}] URL: {string.Join(", ", channel.AllUrls)}");
        Log($"[{DateTime.Now:HH:mm:ss}] Running yt-dlp data fetch...");

        var wasCancelled = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (fetchResult, starts) = await FetchChannelForCheckAsync(channel, cancellationToken, command);
            result.Warnings = GetCheckWarnings(fetchResult.ErrorOutput);

            YtDlpText.ShowCheckErrors(fetchResult.ErrorOutput, _settings, Log);

            Log($"[{DateTime.Now:HH:mm:ss}] yt-dlp result: Success={fetchResult.Success}");

            if (!fetchResult.Success)
            {
                result.Success = false;
                result.ErrorMessage = VpnRoutes.DescribeError(channel.VpnRoute, GetCheckError(fetchResult.ErrorOutput));
                Log($"[ERROR] yt-dlp fetch failed");
                return result;
            }

            if (fetchResult.Data == null)
            {
                result.Success = false;
                result.ErrorMessage = "yt-dlp returned no data";
                Log($"[ERROR] yt-dlp returned null data");
                return result;
            }

            Log($"[{DateTime.Now:HH:mm:ss}] Data type: {fetchResult.Data.ResultType}");
            Log($"[{DateTime.Now:HH:mm:ss}] Data ID: {fetchResult.Data.ID}");
            Log($"[{DateTime.Now:HH:mm:ss}] Data title: {fetchResult.Data.Title}");

            var entries = fetchResult.Data.Entries;
            if (entries == null || !entries.Any())
            {
                Log($"[{DateTime.Now:HH:mm:ss}] No entries found in result (single video or empty channel)");
                result.Success = true;
                return result;
            }

            var entryList = entries.ToList();
            result.TotalEntriesFound = entryList.Count;
            var totalToProcess = Math.Min(entryList.Count, MaxEntries(channel, starts));
            Log($"[{DateTime.Now:HH:mm:ss}] Total entries found: {entryList.Count}");
            Log($"[{DateTime.Now:HH:mm:ss}] Processing {totalToProcess} videos...");

            int processed = 0;
            string? stoppedBy = null;
            var limit = await StartLimitAsync(channel, starts);
            var older = new OlderVideoHold(channel.WholeListRead, PlaylistRange.For(channel), PlaylistOrders.For(channel), starts, entryList.Count);
            var listOrder = new ChannelListOrder(PlaylistOrders.For(channel), starts, channel.Id);
            var files = await StartFileCheckAsync(channel, listed: entryList);
            var pictures = new List<(Video Video, VideoData Entry)>();
            var nested = new NestedLists(this, entryList, starts, limit, channel.VpnRoute,
                () => ReachedMaxNew(PlaylistRange.For(channel), result.NewVideos.Count, channel.Name, Log), Log, cancellationToken);
            await foreach (var entry in nested.ReadAsync(MaxEntries(channel, starts)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                processed++;
                totalToProcess = nested.Total;
                if (!limit.ShouldRead(processed - 1))
                    continue;

                if (string.IsNullOrEmpty(entry.ID))
                {
                    Log($"  [{processed}/{totalToProcess}] Skipped: no ID");
                    continue;
                }

                var (existingVideo, skip) = await CheckEntryAsync(entry, files, Log);
                if (skip)
                    continue;
                var isDownloaded = existingVideo?.IsDownloaded == true;

                if (isDownloaded)
                {
                    result.ExistingVideosSkipped++;
                    Log($"  [{processed}/{totalToProcess}] {DescribeSavedVideo(existingVideo!, entry.ID, files)}");
                    listOrder.Found(processed - 1, existingVideo!, entry);
                    if (limit.Downloaded())
                    {
                        Log($"  {limit.StoppedMessage}: the rest of this address is not read");
                        LogStoppedEarly(channel, limit);
                    }

                    continue;
                }

                if (ReachedMaxNew(PlaylistRange.For(channel), result.NewVideos.Count, channel.Name, Log))
                    break;
                var (video, isNew) = await GetOrAddChannelVideoAsync(entry, channel, existingVideo);
                listOrder.Found(processed - 1, video, entry);
                pictures.Add((video, entry));
                older.Found(processed - 1, video);
                if (files.FoundFirst(video.Id))
                {
                    result.NewVideos.Add(files.Switches.ForQueue(video, channel));
                }

                var label = LiveStatusText.CheckLabel(video.LiveStatus, video.LiveStartsAt) ?? (isNew ? "NEW" : "KNOWN");
                Log($"  [{processed}/{totalToProcess}] {label}: {entry.ID} - {(entry.Title?.Length > 40 ? entry.Title[..40] : entry.Title ?? "Untitled")}...");
                if (limit.NotDownloaded(video, known: !isNew, ChannelListOrder.DateOf(entry)))
                {
                    Log($"  {limit.StoppedMessage}: the rest of this address is not read");
                    LogStoppedEarly(channel, limit);
                }

                if (isNew && StopsAtRunLimit(countFound, channel.Name, Log) is { } reached)
                {
                    stoppedBy = reached;
                    result.StoppedEarly = true;
                    break;
                }
            }

            await SaveListOrderAsync(listOrder, channel);
            await AddStreamsFromFeedAsync(channel, null, result.NewVideos, pictures, files, Log, cancellationToken);
            await FinishOlderVideosAsync(older, _channelRepository.SetWholeListReadAsync, channel.Id, channel.Name,
                older.ReadEverything(limit.StoppedEarly || stoppedBy != null, result.NewVideos.Count, nested.Errors(fetchResult.ErrorOutput)), Log);
            if (stoppedBy == null)
            {
                await FinishReadingAsync(channel, result.NewVideos.Count, nested.Errors(fetchResult.ErrorOutput));
                await CompareWithListAsync(channel, nested.Listed, nested.Errors(fetchResult.ErrorOutput), Log);
            }

            result.TotalEntriesFound = nested.Listed.Count;
            await SavePicturesAsync(pictures, channel.VpnRoute, _ => channel.Name, log: Log, cancellationToken: cancellationToken);
            LeaveForAfterCheck(files, pictures, channel, null, log: output, cancellationToken: cancellationToken);

            stopwatch.Stop();
            result.Success = true;
            Log(FormattableString.Invariant($"[{DateTime.Now:HH:mm:ss}] Completed in {stopwatch.Elapsed.TotalSeconds:F1}s"));
            Log($"[{DateTime.Now:HH:mm:ss}] Summary: {result.NewVideos.Count} new, {result.ExistingVideosSkipped} existing, {result.TotalEntriesFound} total");
            if (limit.StoppedEarly)
            {
                result.StoppedEarly = true;
                Log($"[{DateTime.Now:HH:mm:ss}] {limit.StoppedMessage}");
            }
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            stopwatch.Stop();
            Log($"[{DateTime.Now:HH:mm:ss}] Cancelled by user");
            _logger.LogInformation("Channel check cancelled: {ChannelName} (ID: {ChannelId})", channel.Name, channelId);
            throw;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            result.Success = false;
            result.ErrorMessage = ex.Message;
            Log($"[ERROR] Exception: {ex.GetType().Name}: {ex.Message}");
            if (ex.InnerException != null)
            {
                Log($"[ERROR] Inner: {ex.InnerException.Message}");
            }
            _logger.LogError(ex, "Failed to check channel {ChannelName} for new videos streaming", channel?.Name);
        }
        finally
        {
            if (!wasCancelled)
                await RecordCheckAsync(_channelRepository.RecordCheckAsync, channel.Id, result.ErrorMessage, result.Warnings);
            DetailsLoaded?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<IEnumerable<Video>> CheckPlaylistForNewVideosAsync(int playlistId) => await CheckPlaylistForNewVideosAsync(playlistId, null);

    private async Task<IEnumerable<Video>> CheckPlaylistForNewVideosAsync(int playlistId, Func<string?>? countFound, CancellationToken cancellationToken = default)
    {
        using var checkActivity = new LibraryActivity();
        var playlist = await _playlistRepository.GetByIdAsync(playlistId);
        if (playlist == null)
        {
            return Array.Empty<Video>();
        }

        if (await AddsNoVideosAsync(null, playlist))
            return (await ListUnlistedAsync(null, playlist, null, cancellationToken, countFound: countFound)).NewVideos;

        var newVideos = new List<Video>();
        var playlistVideoIds = new List<int>();

        string? error = null;
        string? warnings = null;
        var pictures = new List<(Video Video, VideoData Entry)>();
        var linked = false;
        var stopped = false;
        try
        {
            // Fetch latest videos from playlist using yt-dlp data fetch
            var listFiles = PlaylistFilesOf(playlist);
            var result = await FetchThroughRouteAsync(playlist.Url, playlist.VpnRoute, route => CreateFetchOptions(route, PlaylistRange.For(playlist), PlaylistOrders.For(playlist), listFiles), cancellationToken);

            error = result.Success && result.Data != null ? null : VpnRoutes.DescribeError(playlist.VpnRoute, GetCheckError(result.ErrorOutput));
            warnings = GetCheckWarnings(result.ErrorOutput);

            if (result.Success && result.Data != null)
            {
                // Check if this is a playlist result with entries
                var entries = result.Data.Entries;
                if (entries == null || entries.Count() == 0)
                {
                    // Single video result, skip
                    _logger.LogInformation("Playlist {PlaylistName} returned single video, not a playlist", playlist.Name);
                }
                else
                {
                    // Process each video entry from the playlist
                    var files = await StartFileCheckAsync(playlist: playlist, listed: entries);
                    var limit = await StartLimitAsync(playlist);
                    var older = new OlderVideoHold(playlist.WholeListRead, PlaylistRange.For(playlist), PlaylistOrders.For(playlist), [0], entries.Length);
                    var index = -1;
                    string? stoppedBy = null;
                    var nested = new NestedLists(this, entries, [0], limit, playlist.VpnRoute,
                        () => ReachedMaxNew(PlaylistRange.For(playlist), newVideos.Count, playlist.Name), null, cancellationToken);
                    await foreach (var entry in nested.ReadAsync(MaxEntries(playlist)))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        index++;
                        if (string.IsNullOrEmpty(entry.ID))
                            continue;

                        var (existingVideo, skip) = await CheckEntryAsync(entry, files, playlistVideoIds: playlistVideoIds);
                        if (skip)
                            continue;
                        var videoUrl = entry.WebpageUrl;
                        var isDownloaded = existingVideo?.IsDownloaded == true;

                        Video video;
                        bool isNewVideo = !isDownloaded; // New = not yet downloaded
                        if (isNewVideo && ReachedMaxNew(PlaylistRange.For(playlist), newVideos.Count, playlist.Name))
                            break;

                        if (existingVideo == null)
                        {
                            // Video not in database - add it
                            video = new Video
                            {
                                Url = videoUrl,
                                Title = entry.Title ?? "Untitled",
                                Description = entry.Description,
                                ThumbnailUrl = DirectPictureUrl(entry, playlist.VpnRoute),
                                Duration = entry.Duration.HasValue ? TimeSpan.FromSeconds(entry.Duration.Value) : null,
                                UploadDate = entry.UploadDate,
                                Uploader = entry.Uploader,
                                ViewCount = entry.ViewCount,
                                AgeLimit = entry.AgeLimit,
                                ExpectedFileSizeBytes = ExpectedFileSize.Of(entry),
                                LikeCount = entry.LikeCount,
                                LiveStatus = LiveStatusText.FromVideoData(entry),
                                LiveStartsAt = LiveStatusText.StartsAt(entry, LiveStatusText.FromVideoData(entry)),
                                ChannelId = playlist.ChannelId,
                                Status = Models.Data.DownloadStatus.Queued,
                                FoundAt = DateTime.UtcNow,
                                CreatedAt = DateTime.UtcNow
                            };

                            video = await _videoRepository.AddAsync(await ApplyFavoriteSourceAsync(video, playlist.IsFavorite, playlist.LibraryFolderId));
                        }
                        else
                        {
                            video = await ApplyLiveStatusAsync(await GiveChannelIfMissingAsync(existingVideo, playlist.ChannelId), entry);
                        }

                        playlistVideoIds.Add(video.Id);
                        if (isNewVideo)
                        {
                            pictures.Add((video, entry));
                            older.Found(index, video);
                        }

                        if (isNewVideo && files.FoundFirst(video.Id))
                        {
                            newVideos.Add(files.Switches.ForQueue(video, playlist));
                        }

                        if (StopsPlaylistCheck(limit, video, entry, isDownloaded, existingVideo != null, playlist, null))
                            break;
                        if (existingVideo == null && StopsAtRunLimit(countFound, playlist.Name, null) is { } reached)
                        {
                            stoppedBy = reached;
                            break;
                        }
                    }

                    await SavePlaylistVideosAsync(playlist, playlistVideoIds, pictures);
                    linked = true;
                    await AddStreamsFromFeedAsync(null, playlist, newVideos, pictures, files, null, cancellationToken);
                    await FinishOlderVideosAsync(older, _playlistRepository.SetWholeListReadAsync, playlist.Id, playlist.Name,
                        older.ReadEverything(limit.StoppedEarly || stoppedBy != null, newVideos.Count, nested.Errors(result.ErrorOutput)));
                    if (stoppedBy == null)
                    {
                        await FinishReadingAsync(playlist, newVideos.Count, nested.Errors(result.ErrorOutput));
                        await CompareWithListAsync(playlist, nested.Listed, nested.Errors(result.ErrorOutput));
                    }

                    await SavePicturesAsync(pictures, playlist.VpnRoute, entry => entry.Uploader ?? playlist.Name, background: true);
                    LeaveForAfterCheck(files, pictures, null, playlist, cancellationToken: cancellationToken);
                }
            }

            _logger.LogInformation("Checked playlist {PlaylistName} - found {Count} new videos", playlist.Name, newVideos.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            stopped = true;
            // Videos added before it was stopped are in the library already and belong to the playlist
            if (!linked && playlistVideoIds.Count > 0)
                await SavePlaylistVideosAsync(playlist, playlistVideoIds, pictures);
            _logger.LogInformation("Playlist check cancelled: {PlaylistName} (ID: {PlaylistId})", playlist.Name, playlistId);
            throw;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            _logger.LogError(ex, "Failed to check playlist {PlaylistName} (ID: {PlaylistId}) for new videos", playlist.Name, playlistId);
        }
        finally
        {
            if (!stopped)
                await RecordCheckAsync(_playlistRepository.RecordCheckAsync, playlist.Id, error, warnings);
        }

        return newVideos;
    }

    public async Task<ChannelCheckResult> CheckPlaylistForNewVideosWithDetailsAsync(int playlistId)
    {
        using var checkActivity = new LibraryActivity();
        var result = new ChannelCheckResult();
        var stopwatch = Stopwatch.StartNew();

        var command = new CheckCommandLog(result.ToolOutput.Add, _settings);
        var playlist = await _playlistRepository.GetByIdAsync(playlistId);
        if (playlist != null)
            ShowFirstCommand(playlist.Url, playlist.VpnRoute, PlaylistRange.For(playlist), PlaylistOrders.For(playlist), command, PlaylistFilesOf(playlist));
        result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Starting playlist check for ID: {playlistId}");

        if (playlist == null)
        {
            result.Success = false;
            result.ErrorMessage = $"Playlist not found: ID {playlistId}";
            result.ToolOutput.Add($"[ERROR] Playlist not found: ID {playlistId}");
            return result;
        }

        if (await AddsNoVideosAsync(null, playlist))
            return await ListUnlistedAsync(null, playlist, null, default, command);

        result.ChannelName = playlist.Name; // Using ChannelName field for playlist name
        result.Url = playlist.Url;
        result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Playlist: {playlist.Name}");
        result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] URL: {playlist.Url}");
        result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Running yt-dlp data fetch...");
        if (PlaylistLimitNote() is { } detailsNote)
            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] {detailsNote}");

        try
        {
            var listFiles = PlaylistFilesOf(playlist);
            var fetchResult = await FetchThroughRouteAsync(playlist.Url, playlist.VpnRoute, route => CreateFetchOptions(route, PlaylistRange.For(playlist), PlaylistOrders.For(playlist), listFiles), command: command);
            result.Warnings = GetCheckWarnings(fetchResult.ErrorOutput);

            // Log yt-dlp output
            YtDlpText.ShowCheckErrors(fetchResult.ErrorOutput, _settings, result.ToolOutput.Add);

            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] yt-dlp result: Success={fetchResult.Success}");

            if (!fetchResult.Success)
            {
                result.Success = false;
                result.ErrorMessage = VpnRoutes.DescribeError(playlist.VpnRoute, GetCheckError(fetchResult.ErrorOutput));
                result.ToolOutput.Add($"[ERROR] yt-dlp fetch failed");
                return result;
            }

            if (fetchResult.Data == null)
            {
                result.Success = false;
                result.ErrorMessage = "yt-dlp returned no data";
                result.ToolOutput.Add($"[ERROR] yt-dlp returned null data");
                return result;
            }

            // Log data info
            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Data type: {fetchResult.Data.ResultType}");
            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Data ID: {fetchResult.Data.ID}");
            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Data title: {fetchResult.Data.Title}");

            var entries = fetchResult.Data.Entries;
            if (entries == null || !entries.Any())
            {
                result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] No entries found in result");
                result.Success = true;
                return result;
            }

            var entryList = entries.ToList();
            result.TotalEntriesFound = entryList.Count;
            var totalToProcess = Math.Min(entryList.Count, MaxEntries(playlist));
            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Total entries found: {entryList.Count}");
            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Processing {totalToProcess} videos...");

            var playlistVideoIds = new List<int>();
            int processed = 0;
            var files = await StartFileCheckAsync(playlist: playlist, listed: entryList);
            var pictures = new List<(Video Video, VideoData Entry)>();
            var limit = await StartLimitAsync(playlist);
            var older = new OlderVideoHold(playlist.WholeListRead, PlaylistRange.For(playlist), PlaylistOrders.For(playlist), [0], entryList.Count);
            var nested = new NestedLists(this, entryList, [0], limit, playlist.VpnRoute,
                () => ReachedMaxNew(PlaylistRange.For(playlist), result.NewVideos.Count, playlist.Name, result.ToolOutput.Add), result.ToolOutput.Add, default);
            await foreach (var entry in nested.ReadAsync(MaxEntries(playlist)))
            {
                processed++;
                totalToProcess = nested.Total;
                if (string.IsNullOrEmpty(entry.ID))
                {
                    result.ToolOutput.Add($"  [{processed}/{totalToProcess}] Skipped: no ID");
                    continue;
                }

                var (existingVideo, skip) = await CheckEntryAsync(entry, files, result.ToolOutput.Add, playlistVideoIds: playlistVideoIds);
                if (skip)
                    continue;
                var videoUrl = entry.WebpageUrl;
                var isDownloaded = existingVideo?.IsDownloaded == true;

                Video video;
                bool isNewVideo = !isDownloaded; // New = not yet downloaded
                if (isNewVideo && ReachedMaxNew(PlaylistRange.For(playlist), result.NewVideos.Count, playlist.Name, result.ToolOutput.Add))
                    break;

                if (existingVideo == null)
                {
                    video = new Video
                    {
                        Url = videoUrl,
                        Title = entry.Title ?? "Untitled",
                        Description = entry.Description,
                        ThumbnailUrl = DirectPictureUrl(entry, playlist.VpnRoute),
                        Duration = entry.Duration.HasValue ? TimeSpan.FromSeconds(entry.Duration.Value) : null,
                        UploadDate = entry.UploadDate,
                        Uploader = entry.Uploader,
                        ViewCount = entry.ViewCount,
                        AgeLimit = entry.AgeLimit,
                        ExpectedFileSizeBytes = ExpectedFileSize.Of(entry),
                        LikeCount = entry.LikeCount,
                        LiveStatus = LiveStatusText.FromVideoData(entry),
                        LiveStartsAt = LiveStatusText.StartsAt(entry, LiveStatusText.FromVideoData(entry)),
                        ChannelId = playlist.ChannelId,
                        Status = Models.Data.DownloadStatus.Queued,
                        FoundAt = DateTime.UtcNow,
                        CreatedAt = DateTime.UtcNow
                    };

                    video = await _videoRepository.AddAsync(await ApplyFavoriteSourceAsync(video, playlist.IsFavorite, playlist.LibraryFolderId));
                    result.ToolOutput.Add($"  [{processed}/{totalToProcess}] NEW (not in DB): {entry.ID} - {(entry.Title?.Length > 40 ? entry.Title[..40] : entry.Title ?? "Untitled")}...");
                }
                else if (isDownloaded)
                {
                    video = existingVideo;
                    result.ExistingVideosSkipped++;
                    result.ToolOutput.Add($"  [{processed}/{totalToProcess}] {DescribeSavedVideo(existingVideo!, entry.ID, files)}");
                }
                else
                {
                    video = await ApplyLiveStatusAsync(await GiveChannelIfMissingAsync(existingVideo, playlist.ChannelId), entry);
                    result.ToolOutput.Add($"  [{processed}/{totalToProcess}] NEW (queued/failed): {entry.ID} - {(entry.Title?.Length > 40 ? entry.Title[..40] : entry.Title ?? "Untitled")}...");
                }

                playlistVideoIds.Add(video.Id);
                if (isNewVideo)
                {
                    pictures.Add((video, entry));
                    older.Found(processed - 1, video);
                }

                if (isNewVideo && files.FoundFirst(video.Id))
                {
                    result.NewVideos.Add(files.Switches.ForQueue(video, playlist));
                }

                if (StopsPlaylistCheck(limit, video, entry, isDownloaded, existingVideo != null, playlist, result.ToolOutput.Add))
                {
                    result.StoppedEarly = true;
                    break;
                }
            }

            await SavePlaylistVideosAsync(playlist, playlistVideoIds, pictures);
            await AddStreamsFromFeedAsync(null, playlist, result.NewVideos, pictures, files, result.ToolOutput.Add, default);
            await FinishOlderVideosAsync(older, _playlistRepository.SetWholeListReadAsync, playlist.Id, playlist.Name,
                older.ReadEverything(limit.StoppedEarly, result.NewVideos.Count, nested.Errors(fetchResult.ErrorOutput)), result.ToolOutput.Add);
            await FinishReadingAsync(playlist, result.NewVideos.Count, nested.Errors(fetchResult.ErrorOutput));
            await CompareWithListAsync(playlist, nested.Listed, nested.Errors(fetchResult.ErrorOutput), result.ToolOutput.Add);
            result.TotalEntriesFound = nested.Listed.Count;
            await SavePicturesAsync(pictures, playlist.VpnRoute, entry => entry.Uploader ?? playlist.Name, log: result.ToolOutput.Add);
            LeaveForAfterCheck(files, pictures, null, playlist);

            stopwatch.Stop();
            result.Success = true;
            result.ToolOutput.Add(FormattableString.Invariant($"[{DateTime.Now:HH:mm:ss}] Completed in {stopwatch.Elapsed.TotalSeconds:F1}s"));
            result.ToolOutput.Add($"[{DateTime.Now:HH:mm:ss}] Summary: {result.NewVideos.Count} new, {result.ExistingVideosSkipped} existing, {result.TotalEntriesFound} total");

            _logger.LogInformation("Checked playlist {PlaylistName} with details - found {Count} new videos",
                playlist.Name, result.NewVideos.Count);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            result.Success = false;
            result.ErrorMessage = ex.Message;
            result.ToolOutput.Add($"[ERROR] Exception: {ex.GetType().Name}: {ex.Message}");
            if (ex.InnerException != null)
            {
                result.ToolOutput.Add($"[ERROR] Inner: {ex.InnerException.Message}");
            }
            _logger.LogError(ex, "Failed to check playlist {PlaylistName} for new videos with details", playlist?.Name);
        }
        finally
        {
            await RecordCheckAsync(_playlistRepository.RecordCheckAsync, playlist.Id, result.ErrorMessage, result.Warnings);
        }

        return result;
    }

    public Task<ChannelCheckResult> CheckPlaylistForNewVideosStreamingAsync(int playlistId, Action<string> output) =>
        CheckPlaylistForNewVideosStreamingAsync(playlistId, output, CancellationToken.None);

    public Task<ChannelCheckResult> CheckPlaylistForNewVideosStreamingAsync(int playlistId, Action<string> output, CancellationToken cancellationToken) =>
        CheckPlaylistForNewVideosStreamingAsync(playlistId, output, null, cancellationToken);

    public async Task<ChannelCheckResult> CheckPlaylistForNewVideosStreamingAsync(int playlistId, Action<string> output, Func<string?>? countFound, CancellationToken cancellationToken)
    {
        using var checkActivity = new LibraryActivity();
        var result = new ChannelCheckResult();
        var stopwatch = Stopwatch.StartNew();

        void Log(string msg) { output(msg); result.ToolOutput.Add(msg); }

        var command = new CheckCommandLog(Log, _settings);
        var playlist = await _playlistRepository.GetByIdAsync(playlistId);
        if (playlist != null)
            ShowFirstCommand(playlist.Url, playlist.VpnRoute, PlaylistRange.For(playlist), PlaylistOrders.For(playlist), command, PlaylistFilesOf(playlist));
        Log($"[{DateTime.Now:HH:mm:ss}] Starting playlist check for ID: {playlistId}");

        if (playlist == null)
        {
            result.Success = false;
            result.ErrorMessage = $"Playlist not found: ID {playlistId}";
            Log($"[ERROR] Playlist not found: ID {playlistId}");
            return result;
        }

        if (await AddsNoVideosAsync(null, playlist))
            return await ListUnlistedAsync(null, playlist, output, cancellationToken, command, countFound);

        result.ChannelName = playlist.Name;
        result.Url = playlist.Url;
        Log($"[{DateTime.Now:HH:mm:ss}] Playlist: {playlist.Name}");
        Log($"[{DateTime.Now:HH:mm:ss}] URL: {playlist.Url}");
        Log($"[{DateTime.Now:HH:mm:ss}] Running yt-dlp data fetch...");
        if (PlaylistLimitNote() is { } streamingNote)
            Log($"[{DateTime.Now:HH:mm:ss}] {streamingNote}");

        var wasCancelled = false;
        var playlistVideoIds = new List<int>();
        var pictures = new List<(Video Video, VideoData Entry)>();
        var linked = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var listFiles = PlaylistFilesOf(playlist);
            var fetchResult = await FetchThroughRouteAsync(playlist.Url, playlist.VpnRoute, route => CreateFetchOptions(route, PlaylistRange.For(playlist), PlaylistOrders.For(playlist), listFiles), cancellationToken, command);
            result.Warnings = GetCheckWarnings(fetchResult.ErrorOutput);

            YtDlpText.ShowCheckErrors(fetchResult.ErrorOutput, _settings, Log);

            Log($"[{DateTime.Now:HH:mm:ss}] yt-dlp result: Success={fetchResult.Success}");

            if (!fetchResult.Success)
            {
                result.Success = false;
                result.ErrorMessage = VpnRoutes.DescribeError(playlist.VpnRoute, GetCheckError(fetchResult.ErrorOutput));
                Log($"[ERROR] yt-dlp fetch failed");
                return result;
            }

            if (fetchResult.Data == null)
            {
                result.Success = false;
                result.ErrorMessage = "yt-dlp returned no data";
                Log($"[ERROR] yt-dlp returned null data");
                return result;
            }

            Log($"[{DateTime.Now:HH:mm:ss}] Data type: {fetchResult.Data.ResultType}");
            Log($"[{DateTime.Now:HH:mm:ss}] Data ID: {fetchResult.Data.ID}");
            Log($"[{DateTime.Now:HH:mm:ss}] Data title: {fetchResult.Data.Title}");

            var entries = fetchResult.Data.Entries;
            if (entries == null || !entries.Any())
            {
                Log($"[{DateTime.Now:HH:mm:ss}] No entries found in result");
                result.Success = true;
                return result;
            }

            var entryList = entries.ToList();
            result.TotalEntriesFound = entryList.Count;
            var totalToProcess = Math.Min(entryList.Count, MaxEntries(playlist));
            Log($"[{DateTime.Now:HH:mm:ss}] Total entries found: {entryList.Count}");
            Log($"[{DateTime.Now:HH:mm:ss}] Processing {totalToProcess} videos...");

            int processed = 0;
            string? stoppedBy = null;
            var files = await StartFileCheckAsync(playlist: playlist, listed: entryList);
            var limit = await StartLimitAsync(playlist);
            var older = new OlderVideoHold(playlist.WholeListRead, PlaylistRange.For(playlist), PlaylistOrders.For(playlist), [0], entryList.Count);
            var nested = new NestedLists(this, entryList, [0], limit, playlist.VpnRoute,
                () => ReachedMaxNew(PlaylistRange.For(playlist), result.NewVideos.Count, playlist.Name, Log), Log, cancellationToken);
            await foreach (var entry in nested.ReadAsync(MaxEntries(playlist)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                processed++;
                totalToProcess = nested.Total;
                if (string.IsNullOrEmpty(entry.ID))
                {
                    Log($"  [{processed}/{totalToProcess}] Skipped: no ID");
                    continue;
                }

                var (existingVideo, skip) = await CheckEntryAsync(entry, files, Log, playlistVideoIds: playlistVideoIds);
                if (skip)
                    continue;
                var videoUrl = entry.WebpageUrl;
                var isDownloaded = existingVideo?.IsDownloaded == true;

                Video video;
                bool isNewVideo = !isDownloaded;
                if (isNewVideo && ReachedMaxNew(PlaylistRange.For(playlist), result.NewVideos.Count, playlist.Name, Log))
                    break;

                if (existingVideo == null)
                {
                    video = new Video
                    {
                        Url = videoUrl,
                        Title = entry.Title ?? "Untitled",
                        Description = entry.Description,
                        ThumbnailUrl = DirectPictureUrl(entry, playlist.VpnRoute),
                        Duration = entry.Duration.HasValue ? TimeSpan.FromSeconds(entry.Duration.Value) : null,
                        UploadDate = entry.UploadDate,
                        Uploader = entry.Uploader,
                        ViewCount = entry.ViewCount,
                        AgeLimit = entry.AgeLimit,
                        ExpectedFileSizeBytes = ExpectedFileSize.Of(entry),
                        LikeCount = entry.LikeCount,
                        LiveStatus = LiveStatusText.FromVideoData(entry),
                        LiveStartsAt = LiveStatusText.StartsAt(entry, LiveStatusText.FromVideoData(entry)),
                        ChannelId = playlist.ChannelId,
                        Status = Models.Data.DownloadStatus.Queued,
                        FoundAt = DateTime.UtcNow,
                        CreatedAt = DateTime.UtcNow
                    };

                    video = await _videoRepository.AddAsync(await ApplyFavoriteSourceAsync(video, playlist.IsFavorite, playlist.LibraryFolderId));
                    Log($"  [{processed}/{totalToProcess}] {LiveStatusText.CheckLabel(video.LiveStatus, video.LiveStartsAt) ?? "NEW"} (not in DB): {entry.ID} - {(entry.Title?.Length > 40 ? entry.Title[..40] : entry.Title ?? "Untitled")}...");
                }
                else if (isDownloaded)
                {
                    video = existingVideo;
                    result.ExistingVideosSkipped++;
                    Log($"  [{processed}/{totalToProcess}] {DescribeSavedVideo(existingVideo!, entry.ID, files)}");
                }
                else
                {
                    video = await ApplyLiveStatusAsync(existingVideo, entry);
                    Log($"  [{processed}/{totalToProcess}] {LiveStatusText.CheckLabel(video.LiveStatus, video.LiveStartsAt) ?? "NEW"} (queued/failed): {entry.ID} - {(entry.Title?.Length > 40 ? entry.Title[..40] : entry.Title ?? "Untitled")}...");
                }

                playlistVideoIds.Add(video.Id);
                if (isNewVideo)
                {
                    pictures.Add((video, entry));
                    older.Found(processed - 1, video);
                }

                if (isNewVideo && files.FoundFirst(video.Id))
                {
                    result.NewVideos.Add(files.Switches.ForQueue(video, playlist));
                }

                if (StopsPlaylistCheck(limit, video, entry, isDownloaded, existingVideo != null, playlist, Log))
                {
                    result.StoppedEarly = true;
                    break;
                }

                if (existingVideo == null && StopsAtRunLimit(countFound, playlist.Name, Log) is { } reached)
                {
                    stoppedBy = reached;
                    result.StoppedEarly = true;
                    break;
                }
            }

            await SavePlaylistVideosAsync(playlist, playlistVideoIds, pictures);
            linked = true;
            await AddStreamsFromFeedAsync(null, playlist, result.NewVideos, pictures, files, Log, cancellationToken);
            await FinishOlderVideosAsync(older, _playlistRepository.SetWholeListReadAsync, playlist.Id, playlist.Name,
                older.ReadEverything(limit.StoppedEarly || stoppedBy != null, result.NewVideos.Count, nested.Errors(fetchResult.ErrorOutput)), Log);
            if (stoppedBy == null)
            {
                await FinishReadingAsync(playlist, result.NewVideos.Count, nested.Errors(fetchResult.ErrorOutput));
                await CompareWithListAsync(playlist, nested.Listed, nested.Errors(fetchResult.ErrorOutput), Log);
            }

            result.TotalEntriesFound = nested.Listed.Count;
            await SavePicturesAsync(pictures, playlist.VpnRoute, entry => entry.Uploader ?? playlist.Name, log: Log, cancellationToken: cancellationToken);
            LeaveForAfterCheck(files, pictures, null, playlist, log: output, cancellationToken: cancellationToken);

            stopwatch.Stop();
            result.Success = true;
            Log(FormattableString.Invariant($"[{DateTime.Now:HH:mm:ss}] Completed in {stopwatch.Elapsed.TotalSeconds:F1}s"));
            Log($"[{DateTime.Now:HH:mm:ss}] Summary: {result.NewVideos.Count} new, {result.ExistingVideosSkipped} existing, {result.TotalEntriesFound} total");
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            stopwatch.Stop();
            // Videos added before it was stopped are in the library already and belong to the playlist
            if (!linked && playlistVideoIds.Count > 0)
                await SavePlaylistVideosAsync(playlist, playlistVideoIds, pictures);
            Log($"[{DateTime.Now:HH:mm:ss}] Cancelled by user");
            _logger.LogInformation("Playlist check cancelled: {PlaylistName} (ID: {PlaylistId})", playlist.Name, playlistId);
            throw;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            result.Success = false;
            result.ErrorMessage = ex.Message;
            Log($"[ERROR] Exception: {ex.GetType().Name}: {ex.Message}");
            if (ex.InnerException != null)
            {
                Log($"[ERROR] Inner: {ex.InnerException.Message}");
            }
            _logger.LogError(ex, "Failed to check playlist {PlaylistName} for new videos streaming", playlist?.Name);
        }
        finally
        {
            if (!wasCancelled)
                await RecordCheckAsync(_playlistRepository.RecordCheckAsync, playlist.Id, result.ErrorMessage, result.Warnings);
            DetailsLoaded?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    private async Task RecordCheckAsync(Func<int, DateTime, string?, string?, Task> record, int id, string? error, string? warnings)
    {
        try
        {
            await record(id, DateTime.UtcNow, error, warnings);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save subscription check result for ID {SubscriptionId}", id);
        }
    }

    /// <summary>
    /// The <c>WARNING:</c> lines yt-dlp printed during a check, kept on the channel or playlist; null when none.
    /// </summary>
    internal static string? GetCheckWarnings(string[]? output)
    {
        var warnings = YtDlpDiagnostics.Warnings(output)
            .Where(line => line.StartsWith("WARNING", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (warnings.Count == 0)
            return null;
        const int MaxLines = 20;
        return string.Join("\n", warnings.Take(MaxLines)) +
               (warnings.Count > MaxLines ? $"\n... and {warnings.Count - MaxLines} more" : string.Empty);
    }

    private static string GetCheckError(string[]? output)
    {
        var message = string.Join(Environment.NewLine, YtDlpOutput.GetErrors(output));
        return string.IsNullOrWhiteSpace(message) ? "yt-dlp returned no data" : message;
    }

    public async Task<IEnumerable<Video>> CheckAllSubscriptionsForNewVideosAsync(CancellationToken cancellationToken = default)
    {
        using var checkActivity = new LibraryActivity();
        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation("Checking all subscriptions for new videos...");

        var allNewVideos = new List<Video>();

        // The limits of a run count over all its checks. What downloads by itself counts as downloads, in its batch
        var limits = BatchLimits.FromSettings(_settings);
        var run = new LimitedRun(limits, downloads: true);
        var skipped = 0;
        Func<string?>? CountFound(bool autoDownload, bool dontDownload, int? folderId, FolderSwitches switches) =>
            limits.MaxVideos > 0 && (!autoDownload || dontDownload || switches.SkipDownload(folderId)) ? run.CountFound : null;

        try
        {
            // Check all subscribed channels
            // "Don't check" leaves a subscription out of every check of many; each one left out is logged
            var switches = await FolderSwitches.LoadAsync(_folders);
            var channels = SubscriptionSwitches.Checkable(await _channelRepository.GetSubscribedAsync(), "Check of all subscriptions", _logger, switches.NoChecks);
            var channelCount = channels.Count();
            _logger.LogDebug("Found {Count} subscribed channels to check", channelCount);

            foreach (var channel in channels)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await LeavesOutUnlistedAsync(switches, channel, null))
                    continue;
                if (run.Reached != null)
                {
                    skipped++;
                    continue;
                }

                var newVideos = await CheckChannelForNewVideosAsync(channel.Id,
                    CountFound(channel.AutoDownload, channel.DontDownload, channel.LibraryFolderId, switches), cancellationToken);
                allNewVideos.AddRange(newVideos);
            }

            // Check all subscribed playlists
            var playlists = SubscriptionSwitches.Checkable(await _playlistRepository.GetSubscribedAsync(), "Check of all subscriptions", _logger, switches.NoChecks);
            var playlistCount = playlists.Count();
            _logger.LogDebug("Found {Count} subscribed playlists to check", playlistCount);

            foreach (var playlist in playlists)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await LeavesOutUnlistedAsync(switches, null, playlist))
                    continue;
                if (run.Reached != null)
                {
                    skipped++;
                    continue;
                }

                var newVideos = await CheckPlaylistForNewVideosAsync(playlist.Id,
                    CountFound(playlist.AutoDownload, playlist.DontDownload, playlist.LibraryFolderId, switches), cancellationToken);
                allNewVideos.AddRange(newVideos);
            }

            stopwatch.Stop();
            if (run.Reached is { } reached)
                _logger.LogInformation("Check of all subscriptions stopped after {Limit} (limit): {Skipped} channel(s) and playlist(s) not checked", reached, skipped);

            _logger.LogPerformance("CheckAllSubscriptions", stopwatch.Elapsed, new
            {
                ChannelsChecked = channelCount,
                PlaylistsChecked = playlistCount,
                TotalNewVideos = allNewVideos.Count
            });

            _logger.LogInformation("Checked all subscriptions - {ChannelCount} channels, {PlaylistCount} playlists, {NewVideoCount} new videos found in {Duration}s",
                channelCount, playlistCount, allNewVideos.Count, stopwatch.Elapsed.TotalSeconds);

            DetailsLoaded?.Invoke(this, EventArgs.Empty);
            return allNewVideos;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Check of all subscriptions stopped after {Duration}s", stopwatch.Elapsed.TotalSeconds);
            DetailsLoaded?.Invoke(this, EventArgs.Empty);
            throw;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Failed to check all subscriptions after {Duration}ms", stopwatch.ElapsedMilliseconds);
            throw;
        }
    }

    #endregion

    #region Statistics

    public Task<IReadOnlyList<PendingDownload>> GetPendingDownloadsAsync(int? channelId, int? playlistId) =>
        _videoRepository.GetPendingDownloadsAsync(channelId, playlistId);

    public Task<IReadOnlyList<PendingDownload>> GetPendingOfFoldersAsync(IReadOnlyCollection<int>? folderIds) =>
        _videoRepository.GetPendingOfFoldersAsync(folderIds);

    public Task<IReadOnlyList<PendingDownload>> GetPendingOfFoldersAsync(IReadOnlyCollection<int>? folderIds, CustomDownload? set, bool automatic) =>
        _videoRepository.GetPendingOfFoldersAsync(folderIds, set, automatic, DateTime.UtcNow);

    public Task<IReadOnlyList<PendingDownload>> GetPendingDownloadsAsync(int? channelId, int? playlistId, CustomDownload set) =>
        _videoRepository.GetPendingDownloadsAsync(channelId, playlistId, set, DateTime.UtcNow);

    public Task<IReadOnlyList<Video>> GetLiveNowAsync(int? channelId, int? playlistId) =>
        _videoRepository.GetLiveNowAsync(channelId, playlistId);

    public async Task<SubscriptionStats> GetSubscriptionStatsAsync()
    {
        var videos = await _videoRepository.GetSubscriptionVideoStatsAsync(DateTime.UtcNow.Date);
        return new SubscriptionStats
        {
            TotalPendingDownloads = videos.Pending,
            NewVideosToday = videos.Today,
            NewVideosThisWeek = videos.ThisWeek,
            TotalChannels = await _channelRepository.GetTotalCountAsync(),
            SubscribedChannels = await _channelRepository.GetSubscribedCountAsync(),
            TotalPlaylists = await _playlistRepository.GetTotalCountAsync(),
            SubscribedPlaylists = await _playlistRepository.GetSubscribedCountAsync()
        };
    }

    public async Task<ChannelStatistics> GetChannelStatisticsAsync(int channelId)
    {
        return await _channelRepository.GetChannelStatisticsAsync(channelId);
    }

    #endregion

    #region Thumbnail Download

    /// <summary>At most this many unknown videos of one feed are looked at in one check.</summary>
    private const int MaxFeedLooks = 10;

    /// <summary>Feed entries that turned out not to be waiting streams, so they are not looked at again until a restart.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _notStreams = new(StringComparer.Ordinal);

    /// <summary>
    /// Reads the feed of the channel or playlist after its check, and adds upcoming and live streams the check did not
    /// list, so that the watcher can tell when they start. Never fails the check.
    /// </summary>
    private async Task AddStreamsFromFeedAsync(
        Channel? channel, Playlist? playlist, List<Video> newVideos, List<(Video Video, VideoData Entry)> pictures,
        SubscriptionFileCheck files, Action<string>? log, CancellationToken cancellationToken)
    {
        if (_settings.Livestreams is not { Watch: true, FeedDays: > 0 } settings)
            return;
        var feed = channel != null
            ? channel.FeedUrl ?? LivestreamFeedReader.DefaultFeed(channel)
            : playlist!.FeedUrl ?? LivestreamFeedReader.DefaultFeed(playlist);
        if (feed == null)
            return;

        var route = channel != null ? channel.VpnRoute : playlist!.VpnRoute;
        var name = channel?.Name ?? playlist!.Name;
        try
        {
            var entries = await _feeds.ReadAsync(feed, route, _workingRoute, cancellationToken);
            if (entries == null)
            {
                if (!ReferenceEquals(_feeds, LivestreamFeedReader.None))
                    log?.Invoke($"[{DateTime.Now:HH:mm:ss}] The feed could not be read, so streams the list leaves out are not found: {feed}");
                return;
            }

            var since = DateTime.UtcNow.AddDays(-settings.FeedDays);
            var looks = 0;
            var added = 0;
            foreach (var entry in entries.Where(e => e.PublishedUtc == null || e.PublishedUtc >= since))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // A Short is never a stream
                if (_notStreams.ContainsKey(entry.Url) || entry.Url.Contains("youtube.com/shorts/", StringComparison.OrdinalIgnoreCase))
                    continue;
                var youTubeId = LivestreamFeedReader.IsYouTube(entry.Url) ? DuplicateDetectionService.ExtractId(entry.Url) : null;
                var url = string.IsNullOrEmpty(youTubeId) ? entry.Url : SubscriptionEntries.YouTubeWatchUrl + youTubeId;
                if (!string.IsNullOrEmpty(youTubeId))
                {
                    var (existing, skip) = await CheckEntryAsync(new VideoData { ID = youTubeId, Title = entry.Title, WebpageUrl = url }, files);
                    if (existing != null || skip)
                        continue;
                }
                else if (await _videoRepository.GetByUrlAsync(url) != null)
                {
                    continue;
                }

                if (++looks > MaxFeedLooks)
                    break;
                if (await LookForStreamAsync(url, entry, route) is not { } found)
                    continue;

                var video = new Video
                {
                    Url = url,
                    Title = found.Data.Title ?? entry.Title ?? "Untitled",
                    Description = found.Data.Description,
                    ThumbnailUrl = DirectPictureUrl(found.Data, route),
                    Uploader = found.Data.Uploader ?? name,
                    LiveStatus = found.Status,
                    LiveStartsAt = found.StartsAt,
                    LiveStatusChangedAt = DateTime.UtcNow,
                    ChannelId = channel?.Id ?? playlist!.ChannelId,
                    Status = Models.Data.DownloadStatus.Queued,
                    FoundAt = DateTime.UtcNow,
                    CreatedAt = DateTime.UtcNow
                };
                video = await _videoRepository.AddAsync(await ApplyFavoriteSourceAsync(
                    video, channel?.IsFavorite ?? playlist!.IsFavorite, channel != null ? channel.LibraryFolderId : playlist!.LibraryFolderId));
                if (playlist != null)
                    await _playlistRepository.AddVideosAsync(playlist.Id, [video.Id]);
                newVideos.Add(channel != null ? files.Switches.ForQueue(video, channel) : files.Switches.ForQueue(video, playlist!));
                pictures.Add((video, found.Data));
                added++;
                log?.Invoke($"  {LiveStatusText.CheckLabel(video.LiveStatus, video.LiveStartsAt)}: {video.Title} (from the feed)");
            }

            _logger.LogInformation("Feed looked through for streams: Source={Name}, Entries={Entries}, LookedAt={Looks}, Added={Added}",
                name, entries.Count, Math.Min(looks, MaxFeedLooks), added);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Could not look for streams in the feed of {Name}", name);
            log?.Invoke($"[{DateTime.Now:HH:mm:ss}] Could not look for streams in the feed: {ex.Message}");
        }
    }

    /// <summary>What the site says of a feed entry; null when it is no upcoming or live stream.</summary>
    private async Task<(VideoData Data, VideoLiveStatus Status, DateTime? StartsAt)?> LookForStreamAsync(string url, FeedEntry entry, string? route)
    {
        var fetched = await FetchVideoAsync(url, route);
        if (fetched is { Success: true, Data: { } data })
        {
            var status = LiveStatusText.FromVideoData(data);
            if (status is VideoLiveStatus.Upcoming or VideoLiveStatus.Live)
                return (data, status, LiveStatusText.StartsAt(data, status));
            _notStreams.TryAdd(entry.Url, 0);
            return null;
        }

        if (LiveStatusText.IsNotStartedError(fetched.ErrorOutput, DateTime.UtcNow, out var startsAt))
            return (new VideoData { ID = DuplicateDetectionService.ExtractId(url) ?? string.Empty, Title = entry.Title }, VideoLiveStatus.Upcoming, startsAt);
        return null;
    }

    /// <summary>
    /// Saves the live status a check saw for a video already in the library, when it changed (an upcoming stream
    /// that went live or ended). Uses the same single-row update as the livestream watcher.
    /// </summary>
    private async Task<Video> ApplyLiveStatusAsync(Video video, VideoData entry)
    {
        await FillUploadDateAsync(video, entry);
        if (video.IsLiveStatusCorrected)
            return video;
        var status = LiveStatusText.FromVideoData(entry);
        var startsAt = LiveStatusText.StartsAt(entry, status);
        // A stream the check no longer reports as one keeps what the watcher knows; only real statuses are written
        if ((status == VideoLiveStatus.NotLive && video.LiveStatus == VideoLiveStatus.NotLive) ||
            (status == video.LiveStatus && (startsAt == null || startsAt == video.LiveStartsAt)))
            return video;
        // Lists often leave the status out. The watcher reads the video's own page, so it can tell a stream that is still
        // on from one that has ended or a premiere that has aired
        if (status == VideoLiveStatus.NotLive && _settings.Livestreams?.Watch == true && !video.DontCheck &&
            (entry.LiveStatus == LiveStatus.None || video.LiveStatus != VideoLiveStatus.Upcoming))
            return video;

        var update = await _videoRepository.UpdateLiveStatusAsync(video.Id, status, startsAt);
        if (update.Changed)
        {
            _logger.LogInformation("Live status changed: VideoId={VideoId}, Url={Url}, From={From}, To={To}, StartsAt={StartsAt}",
                video.Id, video.Url, video.LiveStatus, status, startsAt?.ToString("o") ?? "(none)");
            LivestreamChanged?.Invoke(this, new LivestreamChange(video.Id, video.LiveStatus, status));
        }

        video.LiveStatus = status;
        video.LiveStartsAt = startsAt ?? video.LiveStartsAt;
        return video;
    }

    /// <summary>
    /// Gives a known video without an upload date the one the check found, so sort by upload date can place it.
    /// A stored date is only replaced when it is that of the file.
    /// </summary>
    private async Task FillUploadDateAsync(Video video, VideoData entry)
    {
        if (video.KnownUploadDate != null || entry.UploadDate is not { } date)
            return;

        if (await _videoRepository.SetUploadDateIfMissingAsync(video.Id, date))
            _logger.LogInformation("Upload date filled by a check: VideoId={VideoId}, Url={Url}, UploadDate={UploadDate:yyyy-MM-dd}",
                video.Id, video.Url, date);
        video.UploadDate = date;
    }

    /// <summary>
    /// Gives a known video without a channel the playlist's channel, so it downloads into that channel's folder.
    /// </summary>
    private async Task<Video> GiveChannelIfMissingAsync(Video video, int? channelId)
    {
        if (video.ChannelId != null || channelId == null)
            return video;

        video.ChannelId = channelId;
        video = await _videoRepository.UpdateAsync(video);
        _logger.LogInformation("Video {VideoId} ({Url}) now belongs to channel {ChannelId}, so it downloads into its folder",
            video.Id, video.Url, channelId);
        return video;
    }

    /// <summary>
    /// Returns the library entry for a channel video, adding it only when its URL is not in the library yet.
    /// Channel checks run repeatedly, so adding unconditionally would create a duplicate on every check.
    /// </summary>
    private async Task<(Video Video, bool IsNew)> GetOrAddChannelVideoAsync(
        VideoData entry,
        Channel channel,
        Video? existing)
    {
        var videoUrl = entry.WebpageUrl;

        if (existing != null)
        {
            _logger.LogDebug("Video already in library: VideoId={VideoId}, Url={Url}", existing.Id, videoUrl);

            // A video added on its own (a pasted link, an earlier single download) has no channel, and a
            // download without a channel goes to the app's default folder instead of the channel's folder
            existing = await GiveChannelIfMissingAsync(existing, channel.Id);
            existing = await ApplyLiveStatusAsync(existing, entry);

            return (existing, false);
        }

        var newVideo = ApplyChannelFavoriteDefaults(new Video
        {
            Url = videoUrl,
            Title = entry.Title ?? "Untitled",
            Description = entry.Description,
            ThumbnailUrl = DirectPictureUrl(entry, channel.VpnRoute),
            Duration = entry.Duration.HasValue ? TimeSpan.FromSeconds(entry.Duration.Value) : null,
            UploadDate = entry.UploadDate,
            Uploader = entry.Uploader ?? channel.Name,
            ViewCount = entry.ViewCount,
            AgeLimit = entry.AgeLimit,
            ExpectedFileSizeBytes = ExpectedFileSize.Of(entry),
            LikeCount = entry.LikeCount,
            LiveStatus = LiveStatusText.FromVideoData(entry),
            LiveStartsAt = LiveStatusText.StartsAt(entry, LiveStatusText.FromVideoData(entry)),
            ChannelId = channel.Id,
            Status = Models.Data.DownloadStatus.Queued,
            FoundAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        }, channel);

        var added = await _videoRepository.AddAsync(await ApplyFavoriteSourceAsync(newVideo, channel.IsFavorite, channel.LibraryFolderId));

        return (added, true);
    }

    /// <summary>
    /// Applies favourite-channel defaults to a newly discovered video so videos from favourite channels
    /// automatically appear in Favourites.
    /// </summary>
    /// <summary>
    /// Marks a newly found video as a favourite when what it was found in is a favourite: the channel or playlist,
    /// or the library folder it is in (or a folder around that one).
    /// </summary>
    private async Task<Video> ApplyFavoriteSourceAsync(Video video, bool favoriteSource, int? libraryFolderId)
    {
        if (video.IsFavorite)
            return video;
        if (favoriteSource || await _videoRepository.IsInFavoriteFolderAsync(libraryFolderId))
        {
            video.IsFavorite = true;
            video.FavoriteChangedAt ??= DateTime.UtcNow;
            _logger.LogDebug("New video {Url} marked favourite: found in a favourite channel, playlist or library folder", video.Url);
        }

        return video;
    }

    internal static Video ApplyChannelFavoriteDefaults(Video video, Channel channel)
    {
        if (channel.IsFavorite)
        {
            video.IsFavorite = true;
            video.FavoriteChangedAt ??= DateTime.UtcNow;
        }

        return video;
    }

    /// <summary>
    /// The picture address to store for a video or playlist. The window loads a stored address itself, through the proxy of
    /// Settings (<see cref="SettingsProxyHandler"/>) or directly, so a source that uses a VPN route (its own, or the pool of
    /// App default) stores none and gets a picture file instead.
    /// </summary>
    private string? DirectPictureUrl(VideoData entry, string? vpnRoute) =>
        VpnRoutes.UsesVpn(vpnRoute, _settings.VpnGateways) ? null : VideoThumbnailSaver.PictureUrl(entry);

    /// <summary>Stores the order in which the site lists the channel's videos, for sorting the library.</summary>
    private async Task SaveListOrderAsync(ChannelListOrder listOrder, Channel channel)
    {
        var changed = await _videoRepository.SaveListOrderAsync(listOrder.NewestFirst());
        if (changed > 0)
            _logger.LogInformation("List order stored: Channel={Channel}, Videos={Count}", channel.Name, changed);
    }

    /// <summary>
    /// Links the videos a check found to the playlist, in the site's order when the check read it from the start, and
    /// stores the dates the list gave.
    /// </summary>
    private async Task SavePlaylistVideosAsync(Playlist playlist, List<int> videoIds, List<(Video Video, VideoData Entry)> found)
    {
        await _playlistRepository.AddVideosAsync(playlist.Id, videoIds);
        var range = PlaylistRange.For(playlist);
        if (PlaylistOrders.For(playlist) != PlaylistOrder.Random && !range.HasItems && range.FirstItem == 1)
            await _playlistRepository.SetVideoOrderAsync(playlist.Id, videoIds);
        await _videoRepository.SetListedDatesIfMissingAsync(
            found.Select(item => new ListedVideo(item.Video.Id, ChannelListOrder.DateOf(item.Entry))).ToList());
    }

    /// <summary>
    /// Stores which older videos automatic downloads leave alone, then that the whole list was read. In this order:
    /// when it is cut short, the next check does it again.
    /// </summary>
    private async Task FinishOlderVideosAsync(
        OlderVideoHold older, Func<int, Task> setWholeListRead, int sourceId, string name, bool readEverything, Action<string>? log = null)
    {
        if (older.Held.Count > 0)
        {
            await _videoRepository.HoldOlderVideosAsync(older.Held);
            log?.Invoke($"[{DateTime.Now:HH:mm:ss}] {older.Held.Count} older videos listed; they are not downloaded automatically");
            _logger.LogInformation("Older videos kept from automatic downloads: Source={Name}, Count={Count}", name, older.Held.Count);
        }

        if (!readEverything)
            return;
        await setWholeListRead(sourceId);
        _logger.LogInformation("Whole list read for the first time: Source={Name}, SourceId={SourceId}", name, sourceId);
    }

    /// <summary>
    /// Gives the videos of a check that are not downloaded and have no picture yet the one the check found: videos
    /// found now, and those an earlier check stored without one. Never fails the check, also not when it is cancelled
    /// here: the list is saved, so the check returns what it found.
    /// </summary>
    /// <param name="folderName">The folder under .thumbs for a video's picture.</param>
    /// <param name="background">Store only the address when the window can load it; a VPN source always needs the file.</param>
    private async Task SavePicturesAsync(
        List<(Video Video, VideoData Entry)> found,
        string? vpnRoute,
        Func<VideoData, string> folderName,
        bool background = false,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var missing = found
                .Where(item => string.IsNullOrEmpty(item.Video.ThumbnailFilePath))
                .Select(item => (item.Video, item.Entry, Url: VideoThumbnailSaver.PictureUrl(item.Entry)))
                .Where(item => item.Url != null)
                .DistinctBy(item => item.Video.Id)
                .ToList();
            if (missing.Count == 0)
                return;

            var usesVpn = VpnRoutes.UsesVpn(vpnRoute, _settings.VpnGateways);
            IReadOnlyDictionary<int, string> files = new Dictionary<int, string>();
            if (usesVpn || !background)
            {
                var folder = Path.Combine(DownloadFolder, ".thumbs");
                var requests = missing.Select(item => new ThumbnailRequest(item.Video.Id, item.Url!,
                    Path.Combine(folder, SanitizeFolderName(folderName(item.Entry)), SanitizeFolderName(item.Entry.ID)))).ToList();
                files = await _thumbnails.SaveAsync(requests, vpnRoute, _workingRoute, cancellationToken);
                log?.Invoke($"[{DateTime.Now:HH:mm:ss}] Saved {files.Count} of {missing.Count} missing video pictures");
            }

            var updates = new List<(int VideoId, string? Url, string? FilePath)>();
            foreach (var (video, _, url) in missing)
            {
                var file = files.GetValueOrDefault(video.Id);
                var address = usesVpn || !string.IsNullOrEmpty(video.ThumbnailUrl) ? null : url;
                if (file == null && address == null)
                    continue;
                video.ThumbnailFilePath = file ?? video.ThumbnailFilePath;
                video.ThumbnailUrl = address ?? video.ThumbnailUrl;
                updates.Add((video.Id, address, file));
            }

            await _videoRepository.SetThumbnailsIfMissingAsync(updates);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log?.Invoke($"[{DateTime.Now:HH:mm:ss}] Stopped while saving video pictures; the list itself was read and saved");
            _logger.LogInformation("Saving the video pictures of a check was cancelled; the found videos are kept: Videos={Count}", found.Count);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not save the pictures of a check: Error={Error}", ex.Message);
        }
    }

    /// <summary>
    /// Sanitizes a string to be used as a valid folder name.
    /// </summary>
    private static string SanitizeFolderName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Unknown";

        var invalidChars = Path.GetInvalidFileNameChars();
        var sanitized = new System.Text.StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (Array.IndexOf(invalidChars, c) >= 0)
                sanitized.Append('_');
            else
                sanitized.Append(c);
        }

        var result = sanitized.ToString().Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(result))
            return "Unknown";

        if (result.Length > 200)
            result = result.Substring(0, 200);

        return result;
    }

    #endregion
}
