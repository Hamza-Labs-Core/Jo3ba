using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Common;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Logging;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Types of errors that can occur during yt-dlp downloads
/// </summary>
public enum YtDlpErrorType
{
    /// <summary>Unknown or unclassified error</summary>
    Unknown,
    /// <summary>YouTube bot detection - "Sign in to confirm you're not a bot"</summary>
    BotDetection,
    /// <summary>Rate limited - HTTP 429 Too Many Requests</summary>
    RateLimited,
    /// <summary>Authentication required - Private video, age-restricted</summary>
    AuthRequired,
    /// <summary>Geographic restriction - Not available in your country</summary>
    GeoBlocked,
    /// <summary>Video removed or unavailable</summary>
    VideoUnavailable,
    /// <summary>Network connectivity issues</summary>
    NetworkError,
    /// <summary>Requested format not available</summary>
    FormatUnavailable,
    /// <summary>Extractor error - Unsupported URL, no formats found</summary>
    ExtractorError,
    ChannelUnavailable,
    PlaylistUnavailable,
    AccessBlocked,
    YouTubeError,
    VpnRouteUnavailable,
    /// <summary>FFmpeg could not merge or convert the downloaded files ("Conversion failed!")</summary>
    ConversionFailed,
    /// <summary>yt-dlp does not know an option the app asks for ("no such option"): it needs an update</summary>
    OutdatedYtDlp,
    /// <summary>The drive the video goes to is (nearly) full: the queue pauses until the user resumes it</summary>
    InsufficientDiskSpace,
    /// <summary>The download made no progress and stalled again after every restart (Settings → Downloads)</summary>
    Stalled,
    /// <summary>A temporary download of a video that has a file of its own in the library</summary>
    HasOwnFile
}

/// <summary>
/// Service for downloading videos using yt-dlp with database persistence and comprehensive telemetry
/// </summary>
public partial class DownloadService
{
    /// <summary>Reads the free space of the drive a download goes to (tests use fake drives).</summary>
    public IDriveInfoProvider DriveSpace { get; set; } = SystemDriveInfoProvider.Instance;

    /// <summary>Whether the drive of a folder is not connected; a test puts its own answer here.</summary>
    internal Func<string?, bool> IsDriveMissing { get; set; } = DisconnectedDrive.Holds;

    /// <summary>One clock for download speed, progress timestamps and stall checks.</summary>
    internal TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>
    /// Checks whether a run that yt-dlp reported as failed left a complete file. Replaced in unit tests.
    /// </summary>
    internal CompletedDownloadVerifier CompletionVerifier
    {
        get => _completionVerifier ??= new CompletedDownloadVerifier(
            FfprobeMediaDetailProbe.ForSettings(() => _settings.FFmpegPath, _logger));
        set => _completionVerifier = value;
    }

    private CompletedDownloadVerifier? _completionVerifier;

    /// <summary>
    /// Makes the file access with time limits that one attempt shares: the check of a finished file, and what a failed
    /// attempt then looks at on disk. A drive that stopped answering during the check is not touched again by that
    /// attempt. Replaced in unit tests.
    /// </summary>
    internal Func<BoundedFileSystem> CreateFileAccess { get; set; } = () => new BoundedFileSystem();

    private readonly IYtDlpRunner _ytdl;
    private readonly SemaphoreSlim _throttle;
    private readonly object _throttleSync = new();
    private int _throttleCapacity;
    private readonly IVideoRepository _videoRepository;
    private readonly ILoggerService _logger;
    private readonly AppSettings _settings;
    private readonly ICredentialService? _credentialService;
    private readonly IVpnGatewayManager? _vpnGatewayManager;
    private readonly IProfileRepository? _profileRepository;
    private readonly IMirrorService _mirrorService;

    /// <summary>
    /// Tartube's data folder, where a channel without a folder gets one when no channel has a folder yet.
    /// Replaceable so tests never read the machine's Tartube installation.
    /// </summary>
    internal Func<string?> TartubeLibraryFolder { get; set; } = Import.TartubeLocator.FindDataDirectory;

    private string DownloadFolder => AppDownloadFolder(_settings);

    /// <summary>The app's own download folder: the one set in Settings, or Videos\Jo3ba.</summary>
    public static string AppDownloadFolder(AppSettings? settings) => string.IsNullOrWhiteSpace(settings?.DownloadFolder)
        ? AppPaths.DefaultDownloadFolder
        : settings.DownloadFolder;

    public DownloadService(
        AppSettings settings,
        IVideoRepository videoRepository,
        ILoggerService logger,
        ICredentialService? credentialService = null,
        IVpnGatewayManager? vpnGatewayManager = null,
        IProfileRepository? profileRepository = null,
        IMirrorService? mirrorService = null)
        : this(settings, videoRepository, logger, credentialService, ytDlpRunner: null, vpnGatewayManager, profileRepository, mirrorService)
    {
    }

    internal DownloadService(
        AppSettings settings,
        IVideoRepository videoRepository,
        ILoggerService logger,
        ICredentialService? credentialService,
        IYtDlpRunner? ytDlpRunner,
        IVpnGatewayManager? vpnGatewayManager = null,
        IProfileRepository? profileRepository = null,
        IMirrorService? mirrorService = null)
    {
        _settings = settings;
        _videoRepository = videoRepository;
        _logger = logger;
        _credentialService = credentialService;
        _vpnGatewayManager = vpnGatewayManager;
        _profileRepository = profileRepository;
        _mirrorService = mirrorService ?? new MirrorService(settings, logger);
        // The queue decides how many downloads run. The runner's own limit would hold the others back unseen; 100 is its most
        _ytdl = ytDlpRunner ?? new YoutubeDlRunner(settings, maxProcesses: 100);

        var downloadFolder = DownloadFolder;
        _logger.LogInformation("Initializing DownloadService with settings: DownloadFolder={DownloadFolder}, MaxConcurrentDownloads={MaxConcurrent}, YtDlpPath={YtDlpPath}",
            downloadFolder, settings.MaxConcurrentDownloads, settings.YtDlpPath);

        // Configure yt-dlp path from settings
        _ytdl.YoutubeDLPath = settings.YtDlpPath;
        _ytdl.FFmpegPath = settings.FFmpegPath;
        _ytdl.OutputFolder = downloadFolder;
        _ytdl.OutputFileTemplate = "%(title)s.%(ext)s";

        _throttleCapacity = Math.Max(1, settings.MaxConcurrentDownloads);
        _throttle = new SemaphoreSlim(_throttleCapacity);

        // Ensure download folder exists
        try
        {
            // Where its drive should be, a folder would be made on the system disk
            if (DisconnectedDrive.Holds(downloadFolder))
                _logger.LogWarning("The drive of the download folder is not connected: {DownloadFolder}", downloadFolder);
            else
                Directory.CreateDirectory(downloadFolder);
            _logger.LogDebug("Download folder created/verified: {DownloadFolder}", downloadFolder);
        }
        catch (Exception ex)
        {
            // The drive may be disconnected: the app still opens, and a download says so itself
            _logger.LogError(ex, "Failed to create download folder: {DownloadFolder}", downloadFolder);
        }

        _logger.LogInformation("DownloadService initialized successfully");
    }

    /// <summary>
    /// Synchronizes the yt-dlp runner paths and output folder with live AppSettings.
    /// Ensures runtime changes to DownloadFolder, YtDlpPath, or FFmpegPath take effect immediately.
    /// </summary>
    private void SyncRunnerSettings()
    {
        var downloadFolder = DownloadFolder;
        var folderChanged = !string.Equals(_ytdl.OutputFolder, downloadFolder, StringComparison.OrdinalIgnoreCase);

        _ytdl.YoutubeDLPath = _settings.YtDlpPath;
        _ytdl.FFmpegPath = _settings.FFmpegPath;
        _ytdl.OutputFolder = downloadFolder;

        try
        {
            if (IsDriveMissing(downloadFolder))
                _logger.LogWarning("The drive of the download folder is not connected: {DownloadFolder}", downloadFolder);
            else
                Directory.CreateDirectory(downloadFolder);
            if (folderChanged)
            {
                _logger.LogInformation("DownloadService runner synchronized with updated settings: DownloadFolder={DownloadFolder}, YtDlpPath={YtDlpPath}, FFmpegPath={FFmpegPath}",
                    downloadFolder, _settings.YtDlpPath, _settings.FFmpegPath);
            }
            else
            {
                _logger.LogDebug("DownloadService runner settings synchronized: DownloadFolder={DownloadFolder}, YtDlpPath={YtDlpPath}",
                    downloadFolder, _settings.YtDlpPath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create/verify download folder during runner sync: {DownloadFolder}", downloadFolder);
        }
    }

    /// <summary>
    /// List choices on the same route as a metadata fetch, including inherited library settings. One yt-dlp run gives
    /// both lists, unless Settings has other arguments for the subtitles than for the formats: then each has its own.
    /// </summary>
    internal async Task<(MediaChoices Choices, string? Error)> ListFormatsAsync(DownloadItem item, CancellationToken cancellationToken)
    {
        try
        {
            var (route, connection) = await LeaseFetchRouteAsync(item, cancellationToken);
            using var lease = connection;
            var forFormats = _settings.Download?.FormatListingArguments?.Trim() ?? string.Empty;
            var forSubtitles = _settings.Download?.SubtitleListingArguments?.Trim() ?? string.Empty;
            var formats = await ListWithAsync(item, route, forFormats, cancellationToken);
            if (forSubtitles == forFormats)
                return formats;

            var subtitles = await ListWithAsync(item, route, forSubtitles, cancellationToken);
            return (new MediaChoices(formats.Choices.Formats, subtitles.Choices.Subtitles, formats.Choices.Title ?? subtitles.Choices.Title),
                formats.Error ?? subtitles.Error);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (MediaChoices.Empty, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to prepare format listing for {Url}", item.Url);
            return (MediaChoices.Empty, Loc.F("Download.CouldNotListFormats", ex.Message));
        }
    }

    private async Task<(MediaChoices Choices, string? Error)> ListWithAsync(DownloadItem item, string? route, string arguments, CancellationToken cancellationToken)
    {
        var fetchOptions = await FetchOptionsAsync(item, route, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        FormatListingService.ApplyArguments(fetchOptions, arguments);
        if (route != null && VpnRouteArguments.LeaveOutOfListing(fetchOptions) is { Count: > 0 } leftOut)
            _logger.LogInformation("VPN route {Route}: left out of the format listing: {Options}", route, string.Join(" ", leftOut));
        var login = await ApplyAuthenticationOptions(item.Url, fetchOptions);
        try
        {
            var (choices, error) = await FormatListingService.ListAsync(item.Url, _settings, cancellationToken, fetchOptions);
            return (choices, error == null ? null : LoginConfigFiles.Redact(error, login?.Secret));
        }
        finally
        {
            LoginConfigFiles.Delete(login?.ConfigFile);
            LoginConfigFiles.Delete(login?.OtherConfigFile);
        }
    }

    private async Task<(string? Route, RouteLease? Lease)> LeaseFetchRouteAsync(DownloadItem item, CancellationToken cancellationToken)
    {
        await LoadLibraryDefaultsAsync(item);
        var route = VpnRoutes.IsDirect(item.VpnRoute) ? null : item.VpnRoute;
        var pool = item.VpnRoute == null
            ? VpnRoutes.Automatic(_settings.VpnGateways, item.QueueId).Select(candidate => candidate.Name).ToList()
            : [];
        if (route == null && pool.Count > 0)
            route = pool[0];
        var lease = route == null ? null : await LeaseConnectionAsync(item, pool.Count > 0 ? pool : [route], cancellationToken);
        route = lease?.Route ?? route;
        item.ActiveVpnRoute = route ?? VpnRoutes.Direct;
        return (route, lease);
    }

    private async Task<OptionSet> FetchOptionsAsync(DownloadItem item, string? route, CancellationToken cancellationToken)
    {
        var available = await EnsureRouteRunningAsync(route, cancellationToken);
        if (!available.Success)
            throw new InvalidOperationException($"VPN route unavailable: '{route ?? VpnRoutes.Direct}'. {available.ErrorMessage}");

        var fetchOptions = BuildFetchOptions();
        SettingsProxy.ApplyToFetch(fetchOptions, _settings, ProxyRotator, route, _logger);
        VpnRoutes.Apply(fetchOptions, _settings.VpnGateways, route);
        return fetchOptions;
    }

    /// <summary>
    /// Fetch video metadata without downloading
    /// </summary>
    public async Task<VideoData?> FetchVideoInfoAsync(
        DownloadItem item,
        CancellationToken cancellationToken = default)
    {
        SyncRunnerSettings();
        var stopwatch = Stopwatch.StartNew();
        _logger.LogDebug("FetchVideoInfoAsync started for URL: {Url}", item.Url);

        try
        {
            item.Status = Models.DownloadStatus.Queued;
            item.ProgressInfo = "Fetching video info...";

            _logger.LogInformation("Fetching video metadata: URL={Url}", item.Url);

            var (route, connection) = await LeaseFetchRouteAsync(item, cancellationToken);
            using var lease = connection;
            var fetchOptions = await FetchOptionsAsync(item, route, cancellationToken);
            var result = await _ytdl.RunVideoDataFetchAsync(item.Url, overrideOptions: fetchOptions, ct: cancellationToken);

            if ((!result.Success || result.Data == null) && _mirrorService.TryGetDownloadFallbackUrl(item.Url) is { } mirrorFetchUrl)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var primaryFetchResult = result;
                StripThirdPartyAuth(fetchOptions);
                _logger.LogWarning("Metadata fetch failed for {Url}; retrying via mirror fallback {MirrorUrl}",
                    item.Url, mirrorFetchUrl);
                var mirrorResult = await _ytdl.RunVideoDataFetchAsync(mirrorFetchUrl, overrideOptions: fetchOptions, ct: cancellationToken);
                if (mirrorResult.Success && mirrorResult.Data != null)
                {
                    result = mirrorResult;
                    _logger.LogInformation("Metadata fetch succeeded via mirror fallback: OriginalUrl={Url}, MirrorUrl={MirrorUrl}",
                        item.Url, mirrorFetchUrl);
                }
                else
                {
                    result = primaryFetchResult;
                    _logger.LogWarning("Mirror metadata fetch also failed for {MirrorUrl}; preserving primary YouTube error.",
                        mirrorFetchUrl);
                }
            }

            if (result.Success && result.Data != null)
            {
                // Update item with video info
                item.Title = result.Data.Title ?? "Unknown Title";
                item.ThumbnailUrl = route == null ? result.Data.Thumbnail ?? "" : "";

                stopwatch.Stop();
                _logger.LogPerformance("FetchVideoInfo", stopwatch.Elapsed, new
                {
                    Url = item.Url,
                    Title = item.Title,
                    Duration = result.Data.Duration,
                    Uploader = result.Data.Uploader,
                    ViewCount = result.Data.ViewCount
                });

                _logger.LogInformation("Video metadata fetched successfully: Title={Title}, Duration={Duration}s, Uploader={Uploader}",
                    item.Title, result.Data.Duration, result.Data.Uploader);

                return result.Data;
            }
            else
            {
                stopwatch.Stop();
                item.Status = Models.DownloadStatus.Failed;
                item.ErrorMessage = "Failed to fetch video info";

                _logger.LogWarning("Failed to fetch video metadata: URL={Url}, Duration={Duration}ms",
                    item.Url, stopwatch.ElapsedMilliseconds);

                return null;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            item.Status = Models.DownloadStatus.Failed;
            item.ErrorMessage = "Cancelled";
            _logger.LogInformation("Fetching video metadata was cancelled: URL={Url}", item.Url);
            return null;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            item.Status = Models.DownloadStatus.Failed;
            item.ErrorMessage = ex.Message;

            _logger.LogError(ex, "Exception while fetching video metadata: URL={Url}, Duration={Duration}ms, ErrorType={ErrorType}",
                item.Url, stopwatch.ElapsedMilliseconds, ex.GetType().Name);

            return null;
        }
    }

    /// <summary>
    /// Download a video with progress tracking and database persistence
    /// </summary>
    public async Task<bool> DownloadVideoAsync(
        DownloadItem item,
        CancellationToken cancellationToken = default)
    {
        return await DownloadVideoAsync(item, profile: null, terminal: null, cancellationToken);
    }

    /// <summary>
    /// Shows on the item which channel and playlists its video belongs to, when the library knows.
    /// </summary>
    public async Task FillSourceAsync(DownloadItem item)
    {
        try
        {
            await LoadLibraryDefaultsAsync(item);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not look up the channel and playlists of {Url}: {Error}", item.Url, ex.Message);
        }

        await FillProfileNameAsync(item);
    }

    /// <summary>The library folder chosen for a video this download adds to the library; null when none was, or it is gone.</summary>
    private async Task<int?> ChosenFolderAsync(DownloadItem item)
    {
        if (item.LibraryFolderId is not int folderId || await _videoRepository.GetFolderDefaultsAsync(folderId) != null)
            return item.LibraryFolderId;
        _logger.LogWarning("The library folder {FolderId} chosen for {Url} no longer exists; the video goes in none", folderId, item.Url);
        return null;
    }

    /// <summary>A new video that goes into a favourite library folder is a favourite, like one a check finds there.</summary>
    private async Task MarkFavoriteOfFolderAsync(DownloadItem item, Video video)
    {
        if (item.SkipLibrary || !await _videoRepository.IsInFavoriteFolderAsync(video.FolderId))
            return;
        video.IsFavorite = true;
        video.FavoriteChangedAt = DateTime.UtcNow;
        _logger.LogDebug("{Url} is a favourite: it goes into favourite library folder {FolderId}", item.Url, video.FolderId);
    }

    private async Task LoadLibraryDefaultsAsync(DownloadItem item)
    {
        if (item.SkipLibrary && item.Unlisted == null || item.LibraryDefaults != null)
            return;

        item.LibraryDefaults = item.Unlisted is { } unlisted
            ? (await _videoRepository.GetUnlistedSourceAsync(unlisted))?.Defaults
            : await _videoRepository.GetDownloadDefaultsAsync(item.Url)
              ?? (item.LibraryFolderId is int folderId ? await _videoRepository.GetFolderDefaultsAsync(folderId) : null);
        if (item.LibraryDefaults?.Source is { } source)
            item.Source = source;
        if (item.ProfileId == null)
            item.ProfileName = item.LibraryDefaults?.ProfileName;
    }

    /// <summary>
    /// Shows on the item the name of the profile chosen for it. A profile deleted since shows nothing; the
    /// download then follows Settings.
    /// </summary>
    private async Task FillProfileNameAsync(DownloadItem item)
    {
        if (item.ProfileId is not int profileId || _profileRepository == null)
            return;

        try
        {
            var profile = await _profileRepository.GetByIdAsync(profileId);
            item.ProfileName = profile?.Name;
            if (profile == null)
                _logger.LogWarning("The profile {ProfileId} chosen for {Url} no longer exists; it will download with Settings",
                    profileId, item.Url);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not look up profile {ProfileId} for {Url}: {Error}", profileId, item.Url, ex.Message);
        }
    }

    /// <summary>
    /// Resume a previously interrupted download
    /// </summary>
    /// <param name="item">Download item to resume</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>True if download resumed and completed successfully, false otherwise</returns>
    public async Task<bool> ResumeDownloadAsync(
        DownloadItem item,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("ResumeDownloadAsync called: URL={Url}, Title={Title}", item.Url, item.Title);

        // Check if video exists in database
        if (item.SkipLibrary) return await DownloadVideoAsync(item, cancellationToken);

        var videoEntity = await _videoRepository.GetByUrlAsync(item.Url);

        if (videoEntity == null)
        {
            _logger.LogWarning("Cannot resume: Video not found in database: URL={Url}", item.Url);
            return await DownloadVideoAsync(item, profile: null, terminal: null, cancellationToken);
        }

        // Check if partial file exists and is valid
        if (string.IsNullOrEmpty(videoEntity.PartialFilePath) || !File.Exists(videoEntity.PartialFilePath))
        {
            _logger.LogWarning("Cannot resume: No valid partial file found: URL={Url}, PartialFilePath={PartialFilePath}",
                item.Url, videoEntity.PartialFilePath ?? "null");
            return await DownloadVideoAsync(item, profile: null, terminal: null, cancellationToken);
        }

        var partialFileInfo = new FileInfo(videoEntity.PartialFilePath);
        if (partialFileInfo.Length == 0)
        {
            _logger.LogWarning("Cannot resume: Partial file is empty: URL={Url}, PartialFilePath={PartialFilePath}",
                item.Url, videoEntity.PartialFilePath);

            // Delete empty partial file
            CleanupPartialFile(videoEntity.PartialFilePath, "Empty partial file detected in resume attempt");
            videoEntity.PartialFilePath = null;
            await _videoRepository.UpdateAsync(videoEntity);

            return await DownloadVideoAsync(item, profile: null, terminal: null, cancellationToken);
        }

        _logger.LogInformation("Resuming download: URL={Url}, PartialFilePath={PartialFilePath}, PartialFileSize={PartialFileSize}MB",
            item.Url, videoEntity.PartialFilePath, partialFileInfo.Length / 1024.0 / 1024.0);

        // Use the normal download flow which will detect and resume from the partial file
        return await DownloadVideoAsync(item, profile: null, terminal: null, cancellationToken);
    }

    /// <summary>
    /// Download a video with progress tracking, database persistence, and optional profile
    /// </summary>
    /// <param name="item">The download item</param>
    /// <param name="profile">Optional download profile for quality/format settings</param>
    /// <param name="terminal">Optional terminal instance for output. If null, one will be acquired from pool.</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>
    /// True if the download succeeded, or if it only had to check the video (<see cref="DownloadItem.CheckedOnly"/>);
    /// false otherwise
    /// </returns>
    public async Task<bool> DownloadVideoAsync(
        DownloadItem item,
        DownloadProfile? profile,
        TerminalInstance? terminal = null,
        CancellationToken cancellationToken = default)
    {
        using var activity = new LibraryActivity();
        var ownTerminal = terminal == null;
        var initialTitle = GetInitialTerminalTitle(item);
        terminal ??= await TerminalService.Instance.AcquireTerminalAsync(initialTitle)
                     ?? TerminalService.Instance.CreateTerminal(initialTitle);
        var run = item.BeginAttempt(terminal);
        terminal.Mirror = run.Append;
        // A retry of a skipped download uses the same item: what was ignored then says nothing about this attempt
        item.IgnoredError = null;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", "DownloadAttemptStarted",
            new { item.QueueId, Attempt = run.Number, TerminalId = terminal.Id, run.RunId });

        try
        {
            // youtube-dl cannot download a part of a video: without this the whole one would be saved as the clip
            if (DownloaderChoice.IsFiltered(_settings) && !string.IsNullOrWhiteSpace(item.DownloadSections))
            {
                var downloaderProblem = Loc.Saved("Download.ClipNeedsYtDlp", DownloaderChoice.Name(_settings.YtDlpPath));
                _logger.LogError("Clip not started: the downloader {Downloader} is not yt-dlp. URL={Url}", _settings.YtDlpPath, item.Url);
                terminal.AppendLine(downloaderProblem);
                item.Status = Models.DownloadStatus.Failed;
                item.ErrorMessage = downloaderProblem;
                item.ErrorType = YtDlpErrorType.Unknown;
                return false;
            }

            await LoadLibraryDefaultsAsync(item);
            // Looked up at each start, as Tartube does: the switch may have changed since the download was queued
            item.CheckedOnly = false;
            if (item.CheckOnly)
                item.Simulated = new SimulatedDownload((await _videoRepository.GetByUrlAsync(item.Url))?.Id ?? 0, null, AddsToLibrary: true);
            else
                item.Simulated = AlwaysSimulate.AppliesTo(item) ? await _videoRepository.FindAlwaysSimulateAsync(item.Url) : null;
            if (item is { Simulated: null, LibraryFolderId: int folderId } && AlwaysSimulate.AppliesTo(item) &&
                (await _videoRepository.GetFolderDefaultsAsync(folderId))?.SimulatingFolder is { } simulating &&
                await _videoRepository.GetByUrlAsync(item.Url) == null)
                item.Simulated = new SimulatedDownload(0, simulating, AddsToLibrary: true);
            var automaticRoutes = item.VpnRoute == null
                ? VpnRoutes.Automatic(_settings.VpnGateways, item.QueueId)
                : Array.Empty<VpnRouteEndpoint>();
            if (automaticRoutes.Count == 0)
            {
                var route = VpnRoutes.IsDirect(item.VpnRoute) ? null : item.VpnRoute;
                // Without a VPN route, the proxy list (when on) gives this download its proxy. A download on a
                // VPN route never uses the list: the route replaces every proxy, so there is no proxy over a route.
                var proxies = route == null ? SettingsProxy.List(_settings) : null;
                if (proxies != null)
                    return await DownloadThroughProxyListAsync(item, profile, terminal, proxies, cancellationToken);
                // A pinned connection is still one job at a time
                using var pinnedLease = route == null ? null : await LeaseConnectionAsync(item, [route], cancellationToken);
                item.ActiveVpnRoute = route ?? VpnRoutes.Direct;
                var triedServers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // A pinned Proton connection moves to another server when its server fails, up to three servers
                for (var server = 1; ; server++)
                {
                    AppendRoute(terminal, route, switching: server > 1);
                    var routeAttempt = new RouteAttempt();
                    if (await TryRouteAsync(item, profile, terminal, route, triedServers, routeAttempt, cancellationToken))
                        return true;
                    // A stopped (paused, cancelled) download ends here: its route is not blamed and no other server is tried
                    // So does one skipped for an error that Settings ignore
                    if (cancellationToken.IsCancellationRequested || item.IgnoredError != null || StopsForUnprovenFile(item, terminal, routeAttempt))
                        return false;
                    RememberTriedServer(item, triedServers);
                    await RotateRouteAfterFailureAsync(route, item, cancellationToken);
                    if (cancellationToken.IsCancellationRequested ||
                        route == null || item.ErrorType != YtDlpErrorType.VpnRouteUnavailable)
                        return false;
                    // A start that failed on this computer fails with every server
                    if (server >= MaxServersPerPinnedRoute || !IsPoolConnection(route) || ServerUntried(route) || HasStartedRecording(item))
                    {
                        DescribeNoRouteWorked(item, terminal, [route]);
                        return false;
                    }

                    _logger.LogWarning("Pinned route {Route} failed; moving it to another server (try {Try}/{Max}): {Url}",
                        route, server + 1, MaxServersPerPinnedRoute, item.Url);
                    terminal.AppendLine($"VPN route {route} failed. Moving it to another server and resuming...");
                    item.ProgressInfo = $"Moving {route} to another server...";
                    item.Status = Models.DownloadStatus.Downloading;
                    item.ErrorMessage = string.Empty;
                }
            }

            // One download per connection: each attempt takes a free connection, a retry takes another one.
            // A route that fails (dead tunnel, SOCKS error, no progress) does not use up one of the three
            // attempts: the download moves to the next route and resumes from its part files.
            var connections = automaticRoutes.Select(candidate => candidate.Name).ToList();
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var serversTried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var failedRoutes = new List<string>();
            var attempts = 0;
            string? previousRoute = null;
            while (true)
            {
                var candidates = connections.Where(name => !tried.Contains(name)).ToList();
                if (candidates.Count == 0)
                    break;
                using var lease = await LeaseConnectionAsync(item, candidates, cancellationToken);
                var route = lease?.Route ?? candidates[0];
                tried.Add(route);
                if (previousRoute != null)
                {
                    // The last route's error stays until another route is tried, for the "no route worked" message
                    item.ErrorMessage = string.Empty;
                    terminal.AppendLine($"Switching VPN server: {previousRoute} -> {route}");
                    item.ProgressInfo = $"Switching from {previousRoute} to {route}...";
                }
                item.ActiveVpnRoute = route;
                AppendRoute(terminal, route, switching: previousRoute != null);
                var routeAttempt = new RouteAttempt();
                if (await TryRouteAsync(item, profile, terminal, route, serversTried, routeAttempt, cancellationToken))
                    return true;
                // A stopped (paused, cancelled) download ends here: its route is not blamed
                // So does one skipped for an error that Settings ignore
                if (cancellationToken.IsCancellationRequested || item.IgnoredError != null || StopsForUnprovenFile(item, terminal, routeAttempt))
                    return false;

                RememberTriedServer(item, serversTried);
                await RotateRouteAfterFailureAsync(route, item, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var routeFailed = item.ErrorType == YtDlpErrorType.VpnRouteUnavailable;
                if (routeFailed)
                    failedRoutes.Add(route);
                else
                    attempts++;
                _logger.LogInformation(
                    "Route attempt failed: Url={Url}, Route={Route}, ErrorType={ErrorType}, RouteFailure={RouteFailure}, Attempts={Attempts}/{MaxAttempts}, RoutesLeft={RoutesLeft}",
                    item.Url, route, item.ErrorType, routeFailed, attempts, MaxAttemptsAcrossRoutes, connections.Count - tried.Count);
                if (!ShouldCycleRoute(item.Url, item.ErrorType) || attempts >= MaxAttemptsAcrossRoutes)
                    return false;
                // Another server would start the recording again from nothing
                if (HasStartedRecording(item))
                {
                    _logger.LogWarning("Not switching VPN server for a recording that has started: {Url}", item.Url);
                    return false;
                }

                previousRoute = route;
                item.Status = Models.DownloadStatus.Downloading;
            }

            if (failedRoutes.Count > 0 && item.ErrorType == YtDlpErrorType.VpnRouteUnavailable)
                DescribeNoRouteWorked(item, terminal, failedRoutes);
            return false;
        }
        finally
        {
            item.ActiveProxy = null;
            terminal.Mirror = null;
            item.EndAttempt(run, item.Status);
            if (ownTerminal)
                TerminalService.Instance.ReleaseTerminal(terminal, item.Status == Models.DownloadStatus.Complete);
        }
    }

    private async Task<bool> DownloadVideoOnceAsync(
        DownloadItem item,
        DownloadProfile? profile,
        TerminalInstance terminal,
        string? activeRoute,
        RouteAttempt routeAttempt,
        CancellationToken cancellationToken)
    {
        if (item.Simulated is { } simulated)
            return await CheckInsteadAsync(item, simulated, profile, terminal, activeRoute, cancellationToken);

        // yt-dlp would download every video of it, and the library would show one video with the channel's address.
        // Outside the library that is what was asked for, as in Tartube's Classic Mode.
        if (!item.SkipLibrary && SubscriptionUrls.IsListPage(item.Url))
        {
            FailCheck(item, terminal, YtDlpErrorType.ExtractorError, Loc.Saved("Queue.CannotAddAList"));
            return false;
        }

        SyncRunnerSettings();
        var stopwatch = Stopwatch.StartNew();
        var downloadId = Guid.NewGuid();
        var initialTitle = GetInitialTerminalTitle(item);
        profile ??= await FindChosenProfileAsync(item);

        var attempt = item.LatestAttempt;
        terminal.AppendLine(AttemptHeader(item, attempt, activeRoute));
        terminal.AppendLine($"Starting download: {initialTitle}");
        terminal.AppendLine($"URL: {item.Url}");
        terminal.AppendLine($"Profile: {profile?.Name ?? "Default"}");
        terminal.AppendLine(new string('-', 50));

        _logger.LogInformation("Download started: DownloadId={DownloadId}, URL={Url}, Profile={ProfileName}, VpnRoute={VpnRoute}",
            downloadId, item.Url, profile?.Name ?? "Default", activeRoute ?? VpnRoutes.Direct);

        SyncThrottleCapacity();
        // Recordings have their own limit in the queue, so one long stream does not hold a download slot
        var throttled = !item.IsLiveRecording;
        if (throttled)
            await _throttle.WaitAsync(cancellationToken);
        else
            cancellationToken.ThrowIfCancellationRequested();
        _logger.LogDebug("Throttle acquired: DownloadId={DownloadId}, AvailableSlots={Available}",
            downloadId, _throttle.CurrentCount);

        Video? videoEntity = null;
        AppliedLogin? login = null;
        // The chosen file name, which no other download may use while this one runs
        string? heldName = null;
        // Set while a part is downloaded as a whole video that is cut afterwards; the file once yt-dlp finished it
        WholeVideoForParts? whole = null;
        string? wholeFile = null;
        // This run's own lines: closed when it ends, so a stopped process cannot write into the next download
        var output = new DownloadOutput(terminal, attempt, attempt?.RunId, _settings);
        var outputCapture = new OutputCaptureProgress(output);
        long? fileSizeBytes = null;
        double? durationSeconds = null;
        // One file access for this attempt: a drive the check found unresponsive is skipped by the failure accounting
        var files = CreateFileAccess();

        try
        {
            // Classic downloads use transient metadata even if the URL exists in the library.
            _logger.LogInformation("Download destination: SkipLibrary={SkipLibrary}, SaveFolder={SaveFolder}",
                item.SkipLibrary, item.SaveFolder ?? DownloadFolder);
            videoEntity = item.SkipLibrary ? null : await _videoRepository.GetByUrlAsync(item.Url);

            if (item.IsTemporary && videoEntity != null && TemporaryVideos.HasOwnFile(videoEntity))
                return RefuseTemporary(item, videoEntity, terminal);

            if (videoEntity != null)
                await BeginRedownloadAsync(item, videoEntity, cancellationToken);

            // Check for partial file to resume
            bool isResuming = false;
            string? partialFilePath = null;

            if (videoEntity == null)
            {
                videoEntity = new Video
                {
                    Url = item.Url,
                    Title = item.Title ?? "Unknown Title",
                    ThumbnailUrl = activeRoute == null ? item.ThumbnailUrl : null,
                    Status = Models.Data.DownloadStatus.Downloading,
                    DownloadProfileId = profile?.Id,
                    CreatedAt = DateTime.UtcNow,
                    IsTemporary = item.IsTemporary,
                    FolderId = await ChosenFolderAsync(item)
                };
                await MarkFavoriteOfFolderAsync(item, videoEntity);
                if (!item.SkipLibrary)
                    videoEntity = await _videoRepository.AddAsync(videoEntity);
                await UseUnlistedSourceAsync(item, videoEntity);
            }

            else
            {
                if (item.IsTemporary && !videoEntity.IsTemporary)
                {
                    // A temporary download of a video already in the library: one that was only listed keeps its entry,
                    // as Tartube's temporary download does; one with a file of its own never gets here
                    videoEntity.IsTemporary = true;
                    videoEntity.TemporaryEntry = TemporaryVideos.EntryOf(videoEntity);
                    _logger.LogInformation("VideoId={VideoId} is downloaded into the Temporary folder and is now temporary", videoEntity.Id);
                }

                KeepEarlierRecording(item, videoEntity, terminal);

                // Check if there's a partial file we can resume from
                if (!string.IsNullOrEmpty(videoEntity.PartialFilePath) &&
                    File.Exists(videoEntity.PartialFilePath))
                {
                    var partialFileInfo = new FileInfo(videoEntity.PartialFilePath);
                    if (partialFileInfo.Length > 0)
                    {
                        isResuming = true;
                        partialFilePath = videoEntity.PartialFilePath;
                        _logger.LogInformation("Resuming download from partial file: VideoId={VideoId}, PartialFilePath={PartialFilePath}, PartialFileSize={PartialFileSize}MB",
                            videoEntity.Id, partialFilePath, partialFileInfo.Length / 1024.0 / 1024.0);
                    }
                    else
                    {
                        _logger.LogWarning("Partial file is empty, starting fresh download: VideoId={VideoId}, PartialFilePath={PartialFilePath}",
                            videoEntity.Id, videoEntity.PartialFilePath);
                        // Delete empty partial file
                        try
                        {
                            File.Delete(videoEntity.PartialFilePath);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning("Failed to delete empty partial file: {PartialFilePath}, Error={Error}", videoEntity.PartialFilePath, ex.Message);
                        }
                        videoEntity.PartialFilePath = null;
                    }
                }

                // Update existing video status
                _logger.LogInformation("Updating existing video entity: VideoId={VideoId}, PreviousStatus={PreviousStatus}, IsResuming={IsResuming}",
                    videoEntity.Id, videoEntity.Status, isResuming);
                videoEntity.Status = Models.Data.DownloadStatus.Downloading;
                if (profile != null && videoEntity.DownloadProfileId == null)
                    videoEntity.DownloadProfileId = profile.Id;
                videoEntity = await _videoRepository.UpdateAsync(videoEntity);
            }

            // The profile chosen for this download, else the video's, the channel's, then a playlist's.
            // Without any of them the download follows Settings: a default profile never applies by itself.
            if (profile == null)
            {
                (profile, var from) = await FindLibraryProfileAsync(item, videoEntity);
                if (profile != null)
                {
                    _logger.LogInformation("Using profile from {Source}: ProfileId={ProfileId}, ProfileName={ProfileName}, Url={Url}",
                        from ?? "video", profile.Id, profile.Name, item.Url);
                    terminal.AppendLine($"Profile: {profile.Name} (from the {from})");
                }
                else
                {
                    _logger.LogDebug("No profile for {Url}: following Settings", item.Url);
                }
            }

            item.SkipListAfterErrors = ProfileAdvancedOptions.ErrorsBeforeSkipping(profile);

            // Paused or cancelled while the download got ready (the row already showed Pause): that status stays,
            // and the run ends here instead of starting yt-dlp
            if (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInformation("Download stopped before yt-dlp started: Url={Url}, Status={Status}", item.Url, item.Status);
                cancellationToken.ThrowIfCancellationRequested();
            }

            item.ErrorType = YtDlpErrorType.Unknown;
            item.Status = Models.DownloadStatus.Downloading;
            item.ProgressInfo = isResuming ? "Resuming download..." : "Starting download...";

            var lastProgressLog = DateTime.UtcNow;
            // The speed shown is measured from the bytes that arrived, so the speeds of all downloads add up to the total
            var speed = new SpeedMeter();
            var useStreamlink = false;
            var fileSize = 0L;
            var fraction = 0.0;
            void ShowSpeed()
            {
                if (Volatile.Read(ref useStreamlink) || item.Status != Models.DownloadStatus.Downloading)
                {
                    return;
                }

                item.DownloadSpeedBytesPerSecond = speed.BytesPerSecond(Time.GetUtcNow().UtcDateTime);
                item.EstimatedTimeRemaining = SpeedMeter.Remaining(fraction, fileSize, item.DownloadSpeedBytesPerSecond);
            }

            // Also while yt-dlp is silent, so a stalled download drops to 0; on the same thread as the progress reports
            var progressContext = SynchronizationContext.Current;
            using var speedRefresh = Time.CreateTimer(_ =>
            {
                if (progressContext == null)
                    ShowSpeed();
                else
                    progressContext.Post(_ => ShowSpeed(), null);
            }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            // Watches a run through a VPN route for progress (see RunWatchedAsync)
            RouteStallWatchdog? watchdog = null;
            var watchdogLock = new object();
            using var progressReporter = new OperationProgress<DownloadProgress>(p =>
            {
                // yt-dlp's errors and warnings come with the progress, not with its output
                if (p.State == DownloadState.Error && p.Data != null)
                    output.ReportError(p.Data);
                // Update download item with progress
                if (p.State == DownloadState.PostProcessing)
                {
                    item.ProgressInfo = "Processing...";
                    lock (watchdogLock)
                        watchdog?.ReportPostProcessing();
                }
                else if (p.Progress > 0)
                {
                    item.Progress = p.Progress * 100;
                    item.ProgressInfo = DownloadingText(item.Progress);
                    item.TotalBytes = YtDlpOutput.ParseSize(p.TotalDownloadSize) ?? item.TotalBytes;
                    item.DownloadedBytes = (long)(item.TotalBytes * p.Progress);
                    fraction = p.Progress;
                    fileSize = item.TotalBytes;
                    var receivedAt = Time.GetUtcNow().UtcDateTime;
                    lock (watchdogLock)
                        watchdog?.ReportBytes(item.DownloadedBytes, receivedAt);
                    speed.Report(fraction, fileSize, receivedAt);
                    ShowSpeed();

                    // Log progress every 10% or every 10 seconds
                    var now = DateTime.UtcNow;
                    if (item.Progress % 10 < 1 || (now - lastProgressLog).TotalSeconds > 10)
                    {
                        _logger.LogDebug("Download progress: DownloadId={DownloadId}, Progress={Progress}%, Speed={Speed} B/s (yt-dlp reports {YtDlpSpeed})",
                            downloadId, item.Progress, (long)item.DownloadSpeedBytesPerSecond, p.DownloadSpeed ?? "Unknown");
                        lastProgressLog = now;
                    }
                }
            });

            // Build options from profile or use defaults
            SyncRunnerSettings();
            _logger.LogDebug("Building download options: Profile={ProfileName}, IsResuming={IsResuming}", profile?.Name ?? "Default", isResuming);
            var onlyOwnOptions = profile?.OnlyCustomArguments == true;
            var external = onlyOwnOptions ? null : ExternalDownloaderDetector.Resolve(_settings, profile, _logger);
            // File names: the channel's own rules, else those of a playlist that holds the video (its place there
            // also fills the playlist fields of the name)
            var playlistPlace = !item.SkipLibrary && videoEntity.Id > 0
                ? await _videoRepository.GetPlaylistPlaceAsync(videoEntity.Id)
                : UnlistedPlace(item);
            // Outside the library only an unlisted download has a channel or playlist
            var subscriptionFileNames = videoEntity.Channel?.FileNameRules ?? playlistPlace?.Rules;
            // A file name chosen in Add Download wins over every file-name rule
            if (ChosenFileName.Rules(item.FileName) is { } chosenName)
            {
                subscriptionFileNames = chosenName;
                _logger.LogInformation("File name chosen for the download: {FileName}, Url={Url}", item.FileName ?? string.Empty, item.Url);
            }
            else if (!string.IsNullOrWhiteSpace(item.FileName))
            {
                _logger.LogWarning("The file name chosen for {Url} is not used: {Problem}", item.Url, ChosenFileName.Validate(item.FileName) ?? string.Empty);
            }

            var fileNames = FileNameTemplate.Resolve(subscriptionFileNames, profile?.GetFileNameRules(), _settings.Download?.FileNames).Rules;
            var options = BuildDownloadOptions(profile, !DownloadArchive.AppliesTo(_settings.Download, item), external, subscriptionFileNames, playlistPlace,
                // Outside the library only the video is saved, as in Tartube's Classic Mode; a profile can still ask for more
                companionFiles: !item.SkipLibrary || item.Unlisted != null);
            ApplyPickedChoices(options, item, _logger);
            ApplyHighestResolution(options, profile);
            if (!onlyOwnOptions)
                ApplyOwnSpeedLimit(options, item, _settings, _logger);
            // A custom download (Tartube's custom downloads) adds its waits, a mirror to download from first and filters
            var customDownload = CustomDownloads.Find(_settings, item.CustomDownloadId);
            if (item.CustomDownloadId != null && customDownload == null)
                _logger.LogWarning("The custom download {CustomDownloadId} that queued {Url} was removed; it downloads as usual", item.CustomDownloadId, item.Url);
            if (customDownload != null && !onlyOwnOptions && CustomDownloads.ApplyWaits(options, customDownload, profile?.CustomArguments) is { Count: > 0 } customWaits)
                _logger.LogInformation("Custom download {Name}: waits {Waits}", customDownload.Name, string.Join(" ", customWaits));
            var mirrorFirstUrl = MirrorFirstUrl(customDownload, item);
            AuthOptions? strippedAuth = null;
            if (mirrorFirstUrl == null)
            {
                login = onlyOwnOptions ? null : await ApplyAuthenticationOptions(item.Url, options);
            }
            else
            {
                // Logins and cookies never go to a mirror: they are put back if YouTube is tried after it
                strippedAuth = AuthOptions.Take(options);
                StripThirdPartyAuth(options);
            }
            output.Secret = login?.Secret;
            LiveRecording.ApplyOptions(options, item, _settings.Livestreams);
            var vpnGateways = _settings.VpnGateways;
            ApplyListProxy(options, item);
            foreach (var note in VpnRoutes.ApplyToDownload(options, vpnGateways, activeRoute))
            {
                _logger.LogInformation("{Note}: {Url}", note, item.Url);
                terminal.AppendLine(note);
            }

            // Videos of a channel or playlist go into its own folder (for Tartube imports, the folder Tartube used).
            // A channel without a saved folder is given one: where its other videos already are, else a folder
            // named after it in the library (next to the other channels' folders, or Tartube's data folder).
            var channelFolder = videoEntity.Channel?.DownloadFolder;
            if (string.IsNullOrWhiteSpace(channelFolder) && videoEntity.ChannelId is int channelId)
            {
                channelFolder = await _videoRepository.GetChannelFolderAsync(channelId, DownloadFolder, TartubeLibraryFolder());
                _logger.LogInformation("Channel {ChannelId} had no download folder; it now uses {ChannelFolder}",
                    channelId, channelFolder ?? "(none found, the app's download folder)");
            }
            var playlistFolder = !item.SkipLibrary && string.IsNullOrWhiteSpace(channelFolder)
                ? await _videoRepository.GetPlaylistDownloadFolderAsync(videoEntity.Id)
                : string.IsNullOrWhiteSpace(channelFolder) ? item.UnlistedPlaylist?.DownloadFolder : null;
            var currentOutput = options.Output ?? Path.Combine(DownloadFolder, "%(title)s.%(ext)s");
            var organizedOutput = string.IsNullOrWhiteSpace(item.SaveFolder)
                ? OrganizeOutputPath(currentOutput, DownloadFolder, videoEntity.Channel?.Name, channelFolder, playlistFolder)
                : Path.Combine(Path.GetFullPath(item.SaveFolder.Trim()), Path.GetFileName(currentOutput));
            if (organizedOutput != currentOutput)
            {
                options.Output = organizedOutput;
                _logger.LogInformation(
                    "Organizing download: Channel={ChannelName}, ChannelFolder={ChannelFolder}, PlaylistFolder={PlaylistFolder}, OutputPath={OutputPath}",
                    videoEntity.Channel?.Name ?? "(none)", channelFolder ?? "(default)",
                    playlistFolder ?? "(none)", options.Output);
            }
            else
            {
                _logger.LogInformation("Download is not organized into a folder: ChannelId={ChannelId}, OutputPath={OutputPath}",
                    videoEntity.ChannelId?.ToString() ?? "(none)", currentOutput);
            }

            // yt-dlp would take a file that has the chosen name already for this video
            if (ChosenFileName.Rules(item.FileName) != null && ChosenFileName.Normalize(item.FileName) is { } wantedName)
            {
                var chosenFolder = Path.GetDirectoryName(Path.GetFullPath(organizedOutput))!;
                var freeName = await HoldFreeNameAsync(chosenFolder,
                    item.IsLiveRecording ? null : FileTypeNames.TemporaryFolder(fileNames, chosenFolder), wantedName, videoEntity);
                heldName = Path.Combine(chosenFolder, freeName);
                if (freeName != wantedName)
                {
                    _logger.LogInformation("Another file has the chosen name {FileName}; saving as {FreeName}: {Url}", wantedName, freeName, item.Url);
                    terminal.AppendLine($"Another file is named \"{wantedName}\" already. This one is saved as \"{freeName}\".");
                    fileNames.Template = freeName.Replace("%", "%%", StringComparison.Ordinal) + ".%(ext)s";
                    options.Output = Path.Combine(Path.GetDirectoryName(organizedOutput)!, fileNames.Template);
                }
            }

            if (!onlyOwnOptions)
                DownloadArchive.ApplyBesideVideos(options, _settings.Download, item);
            ApplyRedownload(options, item, videoEntity);

            // Typed output templates need the video's final folder.
            ApplyTypeOutputs(options, profile, fileNames, options.Output ?? currentOutput);

            // A folder on a disconnected drive must not silently send the video somewhere else
            var videoFolder = Path.GetDirectoryName(options.Output ?? currentOutput);
            if (IsDriveMissing(videoFolder))
            {
                _logger.LogWarning("Not starting {Url}: the drive of {Folder} is not connected", item.Url, videoFolder);
                throw new DirectoryNotFoundException(Loc.Saved("Saved.DriveNotConnected", videoFolder));
            }

            // A drive below the free-space limit (Settings > Storage) stops the download before yt-dlp runs
            var lowSpace = DiskSpace.BelowLimit(options.Output ?? currentOutput, _settings.PauseDownloadsBelowFreeGb, DriveSpace);
            if (lowSpace != null)
            {
                _logger.LogWarning("Not starting {Url}: drive {Drive} has {Free} free, below the limit of {Limit} GB",
                    item.Url, lowSpace.Root, DiskSpace.Format(lowSpace.FreeBytes), _settings.PauseDownloadsBelowFreeGb);
                throw Exceptions.DownloadException.InsufficientDiskSpace(
                    item.Url, DiskSpace.GbToBytes(_settings.PauseDownloadsBelowFreeGb),
                    DiskSpace.LowSpaceMessage(lowSpace, _settings.PauseDownloadsBelowFreeGb));
            }

            // The queue watches these drives while the download runs
            var unfinishedFolder = string.IsNullOrEmpty(videoFolder) || item.IsLiveRecording ? null : FileTypeNames.TemporaryFolder(fileNames, videoFolder);
            item.WritesTo = new[] { videoFolder, unfinishedFolder }.OfType<string>().Where(f => f.Length > 0).ToList();

            // yt-dlp writes the final path into a file as UTF-8 (each run its own file, see RunDownloadAsync). Console
            // output can lose non-Latin characters (Arabic titles came back blank), so it is not trusted for the saved path.

            // A crash can leave the database with only a predicted path. Let yt-dlp
            // find the partials using the output template and selected formats.
            options.AddCustomOption("--no-force-overwrites", true);
            options.AddCustomOption("--continue", true);

            var videoOutput = options.Output ?? currentOutput;
            // Streamlink applies neither a site's login nor a time range (see below)
            var usesStreamlink = external?.IsStreamlink == true && login == null && item.DownloadSections == null;
            whole = WholeVideoFor(item, options, activeRoute, videoOutput, fileNames, usesStreamlink, terminal);
            string? archiveForPart = null;
            if (whole != null)
                archiveForPart = ApplyWholeVideo(options, whole, item, terminal);
            else
                ApplyDownloadSections(options, item.DownloadSections);

            // Fetch video metadata before download
            _logger.LogInformation("Fetching video metadata before download: DownloadId={DownloadId}", downloadId);
            var fetchOptions = BuildFetchOptions(profile);
            ApplyListProxy(fetchOptions, item);
            VpnRoutes.Apply(fetchOptions, vpnGateways, activeRoute);
            fetchOptions.Format = options.Format;
            login?.ApplyTo(fetchOptions);
            if (mirrorFirstUrl != null)
                StripThirdPartyAuth(fetchOptions);
            var routed = activeRoute != null && !VpnRoutes.IsDirect(activeRoute);
            bool IsRouteFailure(RunResult<VideoData>? fetched) =>
                routed && fetched is { Success: false } &&
                ParseYtDlpError(fetched.ErrorOutput, item.Url) == YtDlpErrorType.VpnRouteUnavailable;
            bool IsRouteFailedRun(RunResult<string> run) =>
                routed && !run.Success && ParseYtDlpError(run.ErrorOutput, item.Url) == YtDlpErrorType.VpnRouteUnavailable;

            // The address yt-dlp downloads from: the video's own, or a mirror's when a custom download says so
            var downloadUrl = mirrorFirstUrl ?? item.Url;
            if (mirrorFirstUrl != null)
            {
                _logger.LogInformation("Custom download {Name}: downloading from the mirror first: DownloadId={DownloadId}, OriginalUrl={Url}, MirrorUrl={MirrorUrl}",
                    customDownload!.Name, downloadId, item.Url, mirrorFirstUrl);
                terminal.AppendLine($"Custom download \"{customDownload.Name}\": downloading from the mirror first: {mirrorFirstUrl}");
            }

            var metadataResult = await FetchMetadataAsync(downloadUrl, fetchOptions, activeRoute, cancellationToken);
            VideoData? videoData = metadataResult?.Data;
            // The video this download is for, from the request's own address. A file is only ever checked against it:
            // metadata a fallback client or a mirror returns later never redefines what the file must be
            var expectedVideo = mirrorFirstUrl == null ? videoData : null;
            // Later metadata named another video (another ID, or another length): no failed run is accepted any more
            string? identityConflict = null;

            void CompareIdentity(VideoData? fetched, string source, bool sameAddress)
            {
                if (fetched == null)
                    return;
                if (expectedVideo == null)
                {
                    // Only the request's own address may say which video it is; a mirror never does
                    if (sameAddress)
                        expectedVideo = fetched;
                    return;
                }

                var conflict = ConflictingIdentity(expectedVideo, fetched);
                if (conflict == null)
                    return;
                identityConflict ??= $"{source} {conflict}";
                _logger.LogWarning("Metadata from {Source} does not match the requested video; a failed run will not be accepted as complete: DownloadId={DownloadId}, Url={Url}, Conflict={Conflict}",
                    source, downloadId, item.Url, conflict);
            }

            // A route that cannot even load the page will not download the video: fail now and let the caller
            // move to another route, instead of letting yt-dlp spend minutes more on it
            RunResult<string>? routeFailedEarly = null;
            if (IsRouteFailure(metadataResult))
            {
                _logger.LogWarning("Route {Route} failed while loading the video page; not starting the download: {Url}",
                    activeRoute, item.Url);
                routeFailedEarly = new RunResult<string>(false, metadataResult!.ErrorOutput, null!);
            }

            if (videoData != null)
            {
                durationSeconds = videoData.Duration;
                _logger.LogInformation("Metadata fetched: Title={Title}, Duration={Duration}s",
                    videoData.Title, videoData.Duration);

                if (!string.IsNullOrWhiteSpace(videoData.Title))
                {
                    item.Title = videoData.Title;
                    terminal.SetTitle(videoData.Title);
                }

                // Track expected partial file path for resume capability
                if (!item.SkipLibrary && !isResuming)
                {
                    // Predict the partial file path from the file-name rules, as yt-dlp will name it
                    var extension = videoData.Extension ?? "mp4";
                    var expectedFileName = FileNameTemplate.PredictFileName(fileNames, videoData, extension, playlistPlace);
                    var outputFolder = whole is { HasPartFolders: true } ? whole.Folder : Path.GetDirectoryName(whole?.Output ?? organizedOutput)!;
                    var expectedPartialPath = Path.Combine(
                        (item.IsLiveRecording || whole != null || DownloaderChoice.IsFiltered(_settings) ? null : FileTypeNames.TemporaryFolder(fileNames, outputFolder)) ?? outputFolder, $"{expectedFileName}.part");

                    videoEntity.PartialFilePath = expectedPartialPath;
                    await SaveVideoAsync(item, videoEntity);

                    _logger.LogDebug("Tracked expected partial file path: PartialFilePath={PartialFilePath}",
                        expectedPartialPath);
                }
            }

            // A custom download's filters: a video without the subtitles it asks for, or of the wrong livestream kind,
            // is skipped (not failed), and stays not downloaded
            if (customDownload is { HasFilters: true } && !item.IsLiveRecording && routeFailedEarly == null &&
                CustomDownloads.WhyLeftOut(customDownload, videoData) is { } leftOut)
            {
                stopwatch.Stop();
                videoEntity.Status = Models.Data.DownloadStatus.Cancelled;
                videoEntity.ErrorMessage = null;
                videoEntity.PartialFilePath = null;
                var liveStatus = LiveStatusText.FromVideoData(videoData!);
                KeepLiveStatus(videoEntity, videoData!, liveStatus);
                await SaveVideoAsync(item, videoEntity);
                if (!item.SkipLibrary)
                    await _videoRepository.SaveLeftOutAsync(videoEntity.Id, customDownload, CustomDownloads.CanChange(customDownload, liveStatus), DateTime.UtcNow);
                else if (item.Unlisted != null)
                    await _videoRepository.SaveUnlistedLeftOutAsync(item.Url, customDownload, CustomDownloads.CanChange(customDownload, liveStatus), DateTime.UtcNow);

                _logger.LogInformation("Download skipped by its custom download: DownloadId={DownloadId}, URL={Url}, CustomDownload={Name}, Reason={Reason}",
                    downloadId, item.Url, customDownload.Name, leftOut);
                item.IgnoredError = leftOut;
                item.Status = Models.DownloadStatus.Cancelled;
                item.ErrorMessage = string.Empty;
                item.Warnings = Loc.InEnglish(leftOut);
                item.ProgressInfo = Loc.Saved("Queue.SkippedByCustomDownload");
                terminal.AppendLine(new string('-', 50));
                terminal.AppendLine($"Download skipped: {leftOut}");
                return false;
            }

            _logger.LogInformation("Starting video download: DownloadId={DownloadId}, Title={Title}, OutputFolder={OutputFolder}",
                downloadId, videoData?.Title ?? item.Title, Path.GetDirectoryName(organizedOutput) ?? DownloadFolder);

            var downloadStartUtc = DateTime.UtcNow;
            // Guarded as a whole, so no line of this run updates the download or its output after the run ended
            IProgress<string> lineOutput = output.Guard(item.IsLiveRecording ? new LiveRecording.ProgressOutput(item, outputCapture) : NoteMadeFiles(item, outputCapture));
            var configuredDownloader = string.IsNullOrWhiteSpace(profile?.ExternalDownloader)
                ? _settings.Download?.ExternalDownloader
                : profile.ExternalDownloader;
            if (external == null && !onlyOwnOptions && !string.IsNullOrWhiteSpace(configuredDownloader) &&
                !configuredDownloader.Trim().Equals("native", StringComparison.OrdinalIgnoreCase))
            {
                terminal.AppendLine($"External downloader '{configuredDownloader.Trim()}' was not found; using built-in yt-dlp.");
            }
            var runStreamlink = external?.IsStreamlink == true;
            if (runStreamlink && (login != null || item.DownloadSections != null))
            {
                _logger.LogWarning("Using yt-dlp because Streamlink cannot apply site login or clip time-range options");
                terminal.AppendLine("Using built-in yt-dlp because Streamlink cannot apply site login or clip time-range options.");
                runStreamlink = false;
            }
            Volatile.Write(ref useStreamlink, runStreamlink);
            if (runStreamlink && routed)
            {
                (external, var streamlinkLeftOut) = external!.ForRoute();
                foreach (var option in streamlinkLeftOut)
                {
                    _logger.LogInformation("VPN route {Route}: Streamlink's {Option} is left out: {Url}", activeRoute!, option, item.Url);
                    terminal.AppendLine($"VPN route {activeRoute}: Streamlink's {option} is left out, it could name another proxy");
                }
            }

            if (!onlyOwnOptions && profile is { AudioOnly: true } && AudioQuality.AllowMoreForOpus(options, profile, videoData) is { } raised)
                _logger.LogInformation("Opus at {Rate}: every sound format of the video has at least two channels. DownloadId={DownloadId}", raised, downloadId);

            NameSubtitleLanguages(options, videoData);

            // Settings → Downloads → Audio tracks: every language, or the chosen ones, merged into the video. A format
            // picked in Add Download or written in the profile is the user's own choice and is left as it is
            var mergedAudio = 0;
            if (!runStreamlink && !onlyOwnOptions && !item.IsLiveRecording && mirrorFirstUrl == null && string.IsNullOrWhiteSpace(item.FormatSelector) &&
                profile is not { AudioOnly: true } && string.IsNullOrWhiteSpace(profile?.FormatString) &&
                _settings.Download is { AudioTracks: not AudioTrackChoice.Best } audioSettings)
            {
                // youtube-dl merges one audio track only
                var tracks = DownloaderChoice.IsFiltered(_settings) ? [] : MultiAudio.Apply(options, videoData, audioSettings);
                mergedAudio = tracks.Count;
                if (tracks.Count > 0)
                {
                    var languages = string.Join(", ", tracks.Select(t => t.Language));
                    _logger.LogInformation("Audio tracks merged into the video: DownloadId={DownloadId}, Languages={Languages}, Format={Format}",
                        downloadId, languages, options.Format);
                    terminal.AppendLine($"Audio tracks: {languages}");
                }
                else
                {
                    _logger.LogInformation("Audio tracks setting is {Choice}, but the video has no other audio languages to add: DownloadId={DownloadId}",
                        audioSettings.AudioTracks, downloadId);
                }
            }
            if (external != null && (!external.IsStreamlink || runStreamlink))
                _logger.LogInformation("ExternalDownloader={ExternalDownloader}, Arguments={Arguments}",
                    external.Executable, string.IsNullOrEmpty(external.Arguments) ? "(none)" : "[redacted]");
            var restartedRange = false;
            var droppedSideFiles = false;
            var sideFileNotes = new List<string>();

            // One yt-dlp run. Through a VPN route it is watched: no progress for a while checks the route, and no
            // progress for longer stops the run so the caller continues on another route from the part files.
            async Task<RunResult<string>> RunWatchedAsync(string url, OptionSet downloadOptions)
            {
                output.ReportCommand(downloadOptions, url);
                if (!routed || item.IsLiveRecording)
                {
                    if (item.IsLiveRecording)
                        return await RunRecordingAsync(item, terminal, end => _ytdl.RunVideoDownloadAsync(url, progress: progressReporter,
                            output: lineOutput, ct: end, overrideOptions: downloadOptions), cancellationToken);
                    // Not through a route: watched for a stall when Settings → Downloads restarts stalled downloads
                    if (StalledAfter(item, external, downloadOptions) is { } stallLimit)
                        return await RunStallWatchedAsync(url, downloadOptions, stallLimit);
                    return await _ytdl.RunVideoDownloadAsync(url, progress: progressReporter,
                        output: lineOutput, ct: cancellationToken, overrideOptions: downloadOptions);
                }

                using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                string? stallReason = null;
                var checking = 0;
                Task? probe = null;
                var dog = new RouteStallWatchdog(Time.GetUtcNow().UtcDateTime, StallLimit, StallCheckAfter);
                lock (watchdogLock)
                    watchdog = dog;

                void Stop(string reason)
                {
                    if (Interlocked.CompareExchange(ref stallReason, reason, null) != null)
                        return;
                    try
                    {
                        stalled.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }

                using (var timer = Time.CreateTimer(_ =>
                {
                    StallDecision decision;
                    TimeSpan quiet;
                    lock (watchdogLock)
                    {
                        var now = Time.GetUtcNow().UtcDateTime;
                        decision = dog.Evaluate(now);
                        quiet = dog.SinceProgress(now);
                    }

                    if (decision == StallDecision.SwitchRoute)
                    {
                        Stop($"No progress through VPN route {activeRoute} for {(int)quiet.TotalSeconds} seconds.");
                    }
                    else if (decision == StallDecision.CheckRoute && _vpnGatewayManager != null &&
                             Interlocked.Exchange(ref checking, 1) == 0)
                    {
                        _logger.LogInformation("No progress through {Route} for {Seconds}s; checking the route: {Url}",
                            activeRoute, (int)quiet.TotalSeconds, url);
                        // A fresh check: the result cached by the check before the download says nothing about now
                        Volatile.Write(ref probe, Task.Run(async () =>
                        {
                            try
                            {
                                var error = await _vpnGatewayManager.CheckRouteHealthAsync(activeRoute, fresh: true, stalled.Token);
                                if (error != null)
                                    Stop($"VPN route {activeRoute} stopped answering during the download: {error}");
                            }
                            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
                            {
                            }
                            finally
                            {
                                Volatile.Write(ref checking, 0);
                            }
                        }));
                    }
                }, null, StallCheckInterval, StallCheckInterval))
                {
                    try
                    {
                        var run = await _ytdl.RunVideoDownloadAsync(url, progress: progressReporter,
                            output: lineOutput, ct: stalled.Token, overrideOptions: downloadOptions);
                        if (Volatile.Read(ref stallReason) is not { } reason || cancellationToken.IsCancellationRequested)
                            return run;
                        return StalledRun(reason);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
                                                             Volatile.Read(ref stallReason) != null)
                    {
                        return StalledRun(Volatile.Read(ref stallReason)!);
                    }
                    finally
                    {
                        lock (watchdogLock)
                            watchdog = null;
                        // No new check starts once the timer is gone. A check still running belongs to this run: end
                        // it and wait for it, so it cannot act on the next run or on a route that moved meanwhile
                        await timer.DisposeAsync();
                        if (Volatile.Read(ref probe) is { IsCompleted: false } pending)
                        {
                            try
                            {
                                stalled.Cancel();
                                await pending;
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                _logger.LogDebug("Route check ended with {Error} after the run: {Url}", ex.Message, url);
                            }
                            catch (OperationCanceledException)
                            {
                            }
                        }
                    }
                }

                RunResult<string> StalledRun(string reason)
                {
                    _logger.LogWarning("Event: {Event}, Route={Route}, Url={Url}, Reason={Reason}",
                        LogEvents.VpnRouteStalled, activeRoute, url, reason);
                    terminal.AppendLine($"{reason} Stopping here; the part files are kept so another route resumes them.");
                    return new RunResult<string>(false, [$"ERROR: VPN route unavailable: {reason}"], null!);
                }
            }

            // One yt-dlp run that is stopped when it receives nothing for stallLimit, so RunAsync can restart it from its
            // part file. Merging or converting afterwards needs no data and is never stopped.
            async Task<RunResult<string>> RunStallWatchedAsync(string url, OptionSet downloadOptions, TimeSpan stallLimit)
            {
                using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                string? stallReason = null;
                var dog = new RouteStallWatchdog(Time.GetUtcNow().UtcDateTime, stallLimit, checkAfter: TimeSpan.MaxValue, minimumProgressBytes: 1);
                lock (watchdogLock)
                    watchdog = dog;

                var interval = StallCheckInterval < stallLimit ? StallCheckInterval : stallLimit;
                using (var timer = Time.CreateTimer(_ =>
                {
                    StallDecision decision;
                    TimeSpan quiet;
                    lock (watchdogLock)
                    {
                        var now = Time.GetUtcNow().UtcDateTime;
                        decision = dog.Evaluate(now);
                        quiet = dog.SinceProgress(now);
                    }

                    if (decision != StallDecision.SwitchRoute ||
                        Interlocked.CompareExchange(ref stallReason, DescribeStall(quiet), null) != null)
                        return;
                    try
                    {
                        stalled.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }, null, interval, interval))
                {
                    try
                    {
                        var run = await _ytdl.RunVideoDownloadAsync(url, progress: progressReporter,
                            output: lineOutput, ct: stalled.Token, overrideOptions: downloadOptions);
                        if (Volatile.Read(ref stallReason) is not { } reason || cancellationToken.IsCancellationRequested)
                            return run;
                        return StalledDownloadRun(reason);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
                                                             Volatile.Read(ref stallReason) != null)
                    {
                        return StalledDownloadRun(Volatile.Read(ref stallReason)!);
                    }
                    finally
                    {
                        lock (watchdogLock)
                            watchdog = null;
                        await timer.DisposeAsync();
                    }
                }

                RunResult<string> StalledDownloadRun(string reason)
                {
                    _logger.LogWarning("Event: {Event}, Url={Url}, Reason={Reason}", LogEvents.DownloadStalled, url, reason);
                    terminal.AppendLine($"{reason} Stopping yt-dlp; the part file is kept.");
                    return new RunResult<string>(false, [$"{StalledErrorPrefix} {reason}"], null!);
                }
            }

            // Each run's own record of its finished file (yt-dlp's after_move print), kept with that run's result
            var runRecords = new Dictionary<RunResult<string>, string?>(ReferenceEqualityComparer.Instance);
            // Failed runs whose file was proven complete: the file as it was checked, which is the one saved
            var verifiedRuns = new Dictionary<RunResult<string>, (RunResult<string> Failed, CompletionCheck Check)>(ReferenceEqualityComparer.Instance);
            // A failed run (of this attempt or an earlier one of this queue item) left a finished file that could not
            // be proven either way: nothing of it is deleted, and no other attempt that starts the download again runs.
            // The flag lives on the queue item, so the retry loops and later attempts see it too

            async Task<RunResult<string>> RunDownloadAsync(string url, OptionSet downloadOptions)
            {
                // Without a format yt-dlp's own choice applies, which is for "Use only these options"
                if (!onlyOwnOptions)
                    downloadOptions.Format ??= BestFormat;

                async Task<RunResult<string>> RunOnceAsync()
                {
                    // Every run writes its own record, under a name no other run (or earlier attempt) used
                    var record = Path.Combine(Path.GetTempPath(), $"mio-final-path-{downloadId:N}-{Guid.NewGuid():N}.txt");
                    downloadOptions.DeleteCustomOption(FinalPathOption);
                    AddFinalPathOutput(downloadOptions, record);
                    // From here the attempt may write the video's files: an unproven file then keeps it on this route
                    routeAttempt.TransferStarted = true;
                    // A recording stays in the video's folder: stopping it finishes the file where it is
                    // A part has its own folder, in the temporary one already
                    var backToVideoFolder = item.IsLiveRecording || whole != null ? null : UseTemporaryFolder(downloadOptions, fileNames, DownloaderChoice.IsFiltered(_settings));
                    try
                    {
                        var run = await RunWatchedAsync(url, downloadOptions);
                        runRecords[run] = ReadFinalPath(record, _logger);
                        NoteMadeFile(item, runRecords[run]);
                        return run;
                    }
                    finally
                    {
                        backToVideoFolder?.Invoke();
                    }
                }

                // A run that stalled is started again, and resumes from its part file, up to the restarts set in
                // Settings → Downloads. Then the download fails with a message that says so; its part files are kept.
                async Task<RunResult<string>> RunAsync()
                {
                    var run = await RunOnceAsync();
                    var maxRestarts = Math.Max(0, _settings.Pacing?.MaxStallRestarts ?? 0);
                    var restarts = 0;
                    while (IsStalledRun(run) && !cancellationToken.IsCancellationRequested)
                    {
                        if (restarts >= maxRestarts || item.KeepUnprovenFiles)
                        {
                            var message = StalledFailureMessage(run, restarts, item.KeepUnprovenFiles);
                            _logger.LogWarning("Stalled download failed: DownloadId={DownloadId}, Url={Url}, Restarts={Restarts}/{MaxRestarts}, KeepUnprovenFiles={KeepUnprovenFiles}",
                                downloadId, item.Url, restarts, maxRestarts, item.KeepUnprovenFiles);
                            var failed = new RunResult<string>(false, [message], null!);
                            runRecords[failed] = runRecords.GetValueOrDefault(run);
                            return failed;
                        }

                        restarts++;
                        _logger.LogWarning("Event: {Event}, DownloadId={DownloadId}, Url={Url}, Restart={Restart}/{MaxRestarts}, Resume={Resume}",
                            LogEvents.DownloadStallRestart, downloadId, item.Url, restarts, maxRestarts, true);
                        terminal.AppendLine($"Restarting the stalled download ({restarts} of {maxRestarts}); it continues from its part file...");
                        item.ProgressInfo = $"Stalled: restarting ({restarts}/{maxRestarts})...";
                        downloadStartUtc = DateTime.UtcNow;
                        run = await RunOnceAsync();
                    }

                    if (restarts > 0 && run.Success)
                        _logger.LogInformation("Stalled download finished after {Restarts} restart(s): DownloadId={DownloadId}, Url={Url}",
                            restarts, downloadId, item.Url);
                    return run;
                }

                var settled = await RunUntilSettledAsync();
                if (settled.Success)
                    return settled;
                return await AcceptVerifiedCompletionAsync(settled, downloadOptions);

                async Task<RunResult<string>> RunUntilSettledAsync()
                {
                    var attempt = await RunAsync();

                    // Subtitles, a thumbnail or a description that could not be fetched never fail a download: fetch the
                    // video again without them, and say what is missing
                    if (!attempt.Success && !droppedSideFiles && !item.IsLiveRecording && !item.StopRecordingRequested &&
                        YtDlpDiagnostics.OnlySideFileErrors(attempt.ErrorOutput))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        droppedSideFiles = true;
                        var notes = YtDlpDiagnostics.DescribeSideFileProblems(attempt.ErrorOutput);
                        sideFileNotes.AddRange(notes);
                        _logger.LogWarning("Only companion files failed ({Notes}); downloading without them: DownloadId={DownloadId}",
                            string.Join("; ", notes), downloadId);
                        terminal.AppendLine($"Only a companion file failed ({string.Join("; ", notes)}). Downloading the video without it...");
                        DropSideFiles(downloadOptions);
                        downloadStartUtc = DateTime.UtcNow;
                        attempt = await RunAsync();
                    }

                    // A restart without resume would replace the parts of a finished file that could not be checked
                    if (attempt.Success || restartedRange || item.IsLiveRecording ||
                        item.StopRecordingRequested || item.KeepUnprovenFiles || !YtDlpOutput.IsRangeRejected(attempt.ErrorOutput))
                        return attempt;

                    cancellationToken.ThrowIfCancellationRequested();
                    restartedRange = true;
                    // Let yt-dlp restart the incomplete transfer. Keep completed files and the chosen route.
                    downloadOptions.DeleteCustomOption("--continue");
                    downloadOptions.AddCustomOption("--no-continue", true);
                    _logger.LogWarning("HTTP 416 while resuming. Restarting without resume: DownloadId={DownloadId}", downloadId);
                    terminal.AppendLine("The server rejected the resume position (HTTP 416). Restarting this download without resuming.");
                    downloadStartUtc = DateTime.UtcNow;
                    return await RunAsync();
                }
            }

            // yt-dlp exited with an error, but the run may have finished the file before that (a request it retried, a
            // late warning). Only a positive check of the file this run recorded turns the run into a success.
            async Task<RunResult<string>> AcceptVerifiedCompletionAsync(RunResult<string> failed, OptionSet downloadOptions)
            {
                if (cancellationToken.IsCancellationRequested || item.IsLiveRecording || item.StopRecordingRequested ||
                    !runRecords.TryGetValue(failed, out var recordedPath) || string.IsNullOrWhiteSpace(recordedPath))
                    return failed;

                if (identityConflict != null)
                {
                    // The file may hold the other video: not proven, so it and its parts are kept and nothing is accepted
                    item.KeepUnprovenFiles = true;
                    terminal.AppendLine($"yt-dlp reported an error. The file it finished could not be checked ({identityConflict}). " +
                                        "It and its part files are kept, and the download stays failed.");
                    _logger.LogWarning("Failed run stays failed: the requested video's identity is in doubt: DownloadId={DownloadId}, Path={Path}, Conflict={Conflict}",
                        downloadId, recordedPath, identityConflict);
                    return failed;
                }

                var (expectsVideo, expectsAudio) = CompletedDownloadVerifier.ExpectedStreams(expectedVideo, downloadOptions.Format, downloadOptions.ExtractAudio);
                var (width, height) = CompletedDownloadVerifier.ExpectedPicture(expectedVideo, downloadOptions.ExtractAudio);
                CompletionCheck check;
                try
                {
                    check = await CompletionVerifier.VerifyAsync(new CompletionExpectation
                    {
                        CandidatePath = recordedPath,
                        VideoId = expectedVideo?.ID,
                        DurationSeconds = expectedVideo?.Duration,
                        ExpectsVideo = expectsVideo,
                        ExpectsAudio = expectsAudio,
                        ExpectedWidth = width,
                        ExpectedHeight = height,
                        IsClip = whole is not { IsCut: true } && !string.IsNullOrWhiteSpace(item.DownloadSections),
                        // Only the names: the verifier looks for them on disk with its time limits, off this thread
                        UnfinishedFiles = output.UnfinishedCandidates()
                    }, cancellationToken, files);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning("Could not check the finished file after a failed run: DownloadId={DownloadId}, Path={Path}, Error={Error}",
                        downloadId, recordedPath, ex.Message);
                    item.KeepUnprovenFiles = true;
                    return failed;
                }

                var errorText = LoginConfigFiles.Redact(string.Join(" | ", YtDlpDiagnostics.FatalErrors(failed.ErrorOutput)), login?.Secret);
                if (!check.IsComplete)
                {
                    if (check.Verdict == CompletionVerdict.Inconclusive)
                    {
                        item.KeepUnprovenFiles = true;
                        terminal.AppendLine($"yt-dlp reported an error. The file it finished could not be checked ({check.Reason}) " +
                                            "It and its part files are kept, and the download stays failed.");
                    }

                    _logger.LogInformation("Failed run stays failed: DownloadId={DownloadId}, Path={Path}, Verdict={Verdict}, Reason={Reason}, Error={Error}",
                        downloadId, recordedPath, check.Verdict, check.Reason, errorText);
                    return failed;
                }

                _logger.LogWarning("Event: {Event}, DownloadId={DownloadId}, Url={Url}, Path={Path}, Reason={Reason}, Error={Error}",
                    LogEvents.DownloadVerifiedComplete, downloadId, item.Url, recordedPath, check.Reason, errorText);
                terminal.AppendLine($"yt-dlp reported an error, but the file is complete: {check.Reason} Saving it as downloaded.");
                var accepted = new RunResult<string>(true, failed.ErrorOutput, check.FilePath ?? recordedPath);
                verifiedRuns[accepted] = (failed, check);
                return accepted;
            }

            if (routeFailedEarly == null)
                await SetOldCopyAsideAsync(item, videoEntity);
            if (routeFailedEarly == null && runStreamlink)
                routeAttempt.TransferStarted = true;
            var result = routeFailedEarly ?? (runStreamlink
                ? await RecordWithStreamlinkAsync(external!, item, videoEntity, Path.GetDirectoryName(organizedOutput)!, options.Proxy, output, terminal, cancellationToken)
                : await RunDownloadAsync(downloadUrl, options));
            // Fallbacks below go through the same route: no use when the route itself failed
            bool RouteFailed() => IsRouteFailedRun(result);

            var usedFallback = false;
            var ownExtractorArguments = ExtractorArguments.Read(options);
            if (!useStreamlink && !result.Success && !item.KeepUnprovenFiles && !RouteFailed() && IsYouTube(downloadUrl) && YtDlpOutput.IsForbidden(result.ErrorOutput))
            {
                cancellationToken.ThrowIfCancellationRequested();
                _logger.LogWarning("YouTube refused the download, trying the fallback client: DownloadId={DownloadId}, URL={Url}",
                    downloadId, item.Url);
                terminal.AppendLine("YouTube refused this quality, which happens when yt-dlp is out of date. Trying a lower quality...");

                usedFallback = true;
                foreach (var file in output.FindUnfinishedFiles())
                {
                    CleanupPartialFile(file, "The download starts again in another quality");
                }

                ExtractorArguments.UseFallbackClients(options);
                ExtractorArguments.UseFallbackClients(fetchOptions);
                metadataResult = await FetchMetadataAsync(item.Url, fetchOptions, activeRoute, cancellationToken);
                CompareIdentity(metadataResult?.Data, "The fallback client", sameAddress: true);
                videoData = metadataResult?.Data ?? videoData;
                if (IsRouteFailure(metadataResult))
                {
                    // The route died meanwhile: the caller moves to another one
                    result = new RunResult<string>(false, metadataResult!.ErrorOutput, null!);
                }
                else
                {
                    downloadStartUtc = DateTime.UtcNow;
                    result = await RunDownloadAsync(item.Url, options);
                }
            }

            var activeUrl = downloadUrl;
            var usedMirrorFallback = false;

            // FFmpeg could not merge the video and audio. Either the container cannot take this mix (e.g. AV1
            // with a dubbed audio track into WebM), so merge into MKV, which takes any combination; or yt-dlp
            // reused part files ("has already been downloaded") left by an earlier, unfinished download, which
            // are cut short and fail in every container, so delete them and download them again.
            var reusedParts = outputCapture.GetReusedParts();
            if (!runStreamlink && !result.Success && !item.KeepUnprovenFiles && !item.StopRecordingRequested && IsMergeFailure(result.ErrorOutput, outputCapture.MergedInto, reusedParts.Count > 0))
            {
                cancellationToken.ThrowIfCancellationRequested();
                _logger.LogWarning("FFmpeg could not merge into {Container}; merging into MKV instead: DownloadId={DownloadId}, URL={Url}, ReusedParts={ReusedParts}, Error={Error}",
                    Path.GetExtension(outputCapture.MergedInto), downloadId, activeUrl, string.Join(" | ", reusedParts), LoginConfigFiles.Redact(string.Join(" ", result.ErrorOutput ?? []), login?.Secret));
                if (reusedParts.Count > 0)
                {
                    terminal.AppendLine("FFmpeg could not merge the video and audio. Parts left by an earlier, unfinished download were reused and may be damaged; downloading them again:");
                    foreach (var part in reusedParts)
                    {
                        try
                        {
                            File.Delete(part);
                            terminal.AppendLine($"  deleted {Path.GetFileName(part)}");
                            _logger.LogInformation("Deleted reused part file before downloading it again: {Path}", part);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            terminal.AppendLine($"  could not delete {Path.GetFileName(part)}: {ex.Message}");
                            _logger.LogWarning("Could not delete reused part file {Path}: {Error}", part, ex.Message);
                        }
                    }
                }
                else
                {
                    terminal.AppendLine($"FFmpeg could not merge the video and audio into {Path.GetExtension(outputCapture.MergedInto)}. Merging them into .mkv instead...");
                }

                options.MergeOutputFormat = YoutubeDLSharp.Options.DownloadMergeFormat.Mkv;
                downloadStartUtc = DateTime.UtcNow;
                result = await RunDownloadAsync(activeUrl, options);
            }

            // The mirror a custom download tried first failed: YouTube itself is tried, with the logins and cookies
            if (mirrorFirstUrl != null && !runStreamlink && !result.Success && !item.KeepUnprovenFiles && !item.StopRecordingRequested && !RouteFailed())
            {
                cancellationToken.ThrowIfCancellationRequested();
                _logger.LogWarning("Mirror download failed; trying YouTube: DownloadId={DownloadId}, MirrorUrl={MirrorUrl}, Url={Url}",
                    downloadId, mirrorFirstUrl, item.Url);
                terminal.AppendLine($"The mirror could not download it. Trying YouTube: {item.Url}");
                foreach (var file in output.FindUnfinishedFiles())
                {
                    CleanupPartialFile(file, "The mirror failed; downloading from YouTube");
                }

                strippedAuth?.PutBack(options);
                login = onlyOwnOptions ? null : await ApplyAuthenticationOptions(item.Url, options);
                output.Secret = login?.Secret;
                var youTubeFetchOptions = BuildFetchOptions(profile);
                ApplyListProxy(youTubeFetchOptions, item);
                VpnRoutes.Apply(youTubeFetchOptions, vpnGateways, activeRoute);
                youTubeFetchOptions.Format = options.Format;
                login?.ApplyTo(youTubeFetchOptions);
                activeUrl = item.Url;
                var youTubeMetadata = await FetchMetadataAsync(item.Url, youTubeFetchOptions, activeRoute, cancellationToken);
                CompareIdentity(youTubeMetadata?.Data, "YouTube", sameAddress: true);
                videoData = youTubeMetadata?.Data ?? videoData;
                if (IsRouteFailure(youTubeMetadata))
                {
                    result = new RunResult<string>(false, youTubeMetadata!.ErrorOutput, null!);
                }
                else
                {
                    downloadStartUtc = DateTime.UtcNow;
                    result = await RunDownloadAsync(item.Url, options);
                }

                _logger.LogInformation("YouTube after the mirror: DownloadId={DownloadId}, Success={Success}", downloadId, result.Success);
            }
            else if (mirrorFirstUrl == null && !runStreamlink && !result.Success && !item.KeepUnprovenFiles && !item.StopRecordingRequested && !RouteFailed() && _mirrorService.TryGetDownloadFallbackUrl(item.Url) is { } mirrorDownloadUrl)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var primaryResult = result;
                var activeMirror = _mirrorService.GetActiveMirror();
                _logger.LogWarning(
                    "Primary download failed; retrying via mirror fallback: DownloadId={DownloadId}, MirrorName={MirrorName}, OriginalUrl={Url}, MirrorUrl={MirrorUrl}",
                    downloadId, activeMirror?.Name ?? "mirror", item.Url, mirrorDownloadUrl);
                terminal.AppendLine($"YouTube download failed. Retrying via mirror ({activeMirror?.Name ?? mirrorDownloadUrl}): {mirrorDownloadUrl}");

                foreach (var file in output.FindUnfinishedFiles())
                {
                    CleanupPartialFile(file, "Retrying download via mirror fallback");
                }

                if (usedFallback)
                    ExtractorArguments.Restore(options, ownExtractorArguments);

                // Never forward YouTube login credentials or cookies to a third-party mirror host.
                var mirrorFetchOptions = BuildFetchOptions(profile);
                ApplyListProxy(mirrorFetchOptions, item);
                VpnRoutes.Apply(mirrorFetchOptions, vpnGateways, activeRoute);
                mirrorFetchOptions.Format = options.Format;
                StripThirdPartyAuth(mirrorFetchOptions);

                var mirrorOptions = options;
                if (login?.ConfigFile != null || login?.OtherConfigFile != null)
                {
                    mirrorOptions = BuildOptionsFromProfile(profile, mirrorDownloadUrl);
                    LiveRecording.ApplyOptions(mirrorOptions, item, _settings.Livestreams);
                    ApplyListProxy(mirrorOptions, item);
                    ApplyPickedChoices(mirrorOptions, item, _logger);
                    ApplyHighestResolution(mirrorOptions, profile);
                    VpnRoutes.ApplyToDownload(mirrorOptions, vpnGateways, activeRoute);
                    mirrorOptions.Output = videoOutput;
                    if (!onlyOwnOptions)
                        DownloadArchive.ApplyBesideVideos(mirrorOptions, _settings.Download, item);
                    ApplyRedownload(mirrorOptions, item, videoEntity);
                    mirrorOptions.MergeOutputFormat = options.MergeOutputFormat;
                    ApplyTypeOutputs(mirrorOptions, profile, fileNames, videoOutput);
                    mirrorOptions.AddCustomOption("--no-force-overwrites", true);
                    mirrorOptions.AddCustomOption("--continue", true);
                    if (whole != null)
                        ApplyWholeVideo(mirrorOptions, whole, item, terminal);
                    else
                        ApplyDownloadSections(mirrorOptions, item.DownloadSections);
                }
                StripThirdPartyAuth(mirrorOptions);

                activeUrl = mirrorDownloadUrl;
                var mirrorMetadata = await FetchMetadataAsync(mirrorDownloadUrl, mirrorFetchOptions, activeRoute, cancellationToken);
                CompareIdentity(mirrorMetadata?.Data, "The mirror", sameAddress: false);
                videoData = mirrorMetadata?.Data ?? videoData;
                RunResult<string> mirrorResult;
                if (IsRouteFailure(mirrorMetadata))
                {
                    mirrorResult = new RunResult<string>(false, mirrorMetadata!.ErrorOutput, null!);
                }
                else
                {
                    NameSubtitleLanguages(mirrorOptions, mirrorMetadata?.Data);
                    downloadStartUtc = DateTime.UtcNow;
                    mirrorResult = await RunDownloadAsync(mirrorDownloadUrl, mirrorOptions);
                }

                if (mirrorResult.Success)
                {
                    result = mirrorResult;
                    usedMirrorFallback = true;
                    _logger.LogInformation(
                        "Download succeeded via mirror fallback: DownloadId={DownloadId}, MirrorName={MirrorName}, OriginalUrl={Url}, MirrorUrl={MirrorUrl}",
                        downloadId, activeMirror?.Name ?? "mirror", item.Url, mirrorDownloadUrl);
                }
                else if (IsRouteFailedRun(mirrorResult))
                {
                    // The route failed while trying the mirror: that is what the caller acts on (another route)
                    result = mirrorResult;
                    _logger.LogWarning(
                        "Mirror fallback failed because VPN route {Route} failed; reporting the route failure: DownloadId={DownloadId}, MirrorUrl={MirrorUrl}",
                        activeRoute, downloadId, mirrorDownloadUrl);
                }
                else
                {
                    result = primaryResult;
                    _logger.LogWarning(
                        "Mirror fallback download also failed; preserving primary YouTube error: DownloadId={DownloadId}, MirrorName={MirrorName}, MirrorUrl={MirrorUrl}",
                        downloadId, activeMirror?.Name ?? "mirror", mirrorDownloadUrl);
                }
            }

            progressReporter.Dispose();
            await speedRefresh.DisposeAsync();

            // A file proven complete after a failed run is saved only as it was checked: no other path, no search
            string? verifiedPath = null;
            if (verifiedRuns.TryGetValue(result, out var verified))
            {
                if (await StillSameFileAsync(verified.Check, files, cancellationToken))
                {
                    verifiedPath = verified.Check.FilePath;
                }
                else
                {
                    _logger.LogWarning("The checked file changed or is gone before it was saved; the download stays failed: DownloadId={DownloadId}, Path={Path}",
                        downloadId, verified.Check.FilePath ?? "(none)");
                    terminal.AppendLine("The checked file changed before it was saved. The download stays failed, and its files are kept.");
                    item.KeepUnprovenFiles = true;
                    result = verified.Failed;
                }
            }

            if (result.Success && result.Data == null)
                await EnsureNewFileAsync(item, null, outputCapture.ReusedFinishedFile);

            if (result.Success && result.Data != null)
            {
                // yt-dlp's own UTF-8 record of the final file beats the console-reported path, which can lose
                // non-Latin characters
                string outputPath;
                if (verifiedPath != null)
                {
                    outputPath = verifiedPath;
                    fileSizeBytes = verified.Check.SizeBytes;
                }
                else
                {
                    var reportedPath = (runRecords.TryGetValue(result, out var record) ? record : null) ?? result.Data;
                    outputPath = await FindUnmergedVideoAsync(reportedPath, options, outputCapture, videoData, cancellationToken)
                        ?? ResolveCompletedFilePath(reportedPath, options.Output, outputCapture, downloadStartUtc);
                }

                var sideFiles = output.SideFiles();
                if (whole != null && !string.IsNullOrWhiteSpace(outputPath))
                {
                    wholeFile = outputPath;
                    (outputPath, sideFiles) = whole.IsCut
                        ? await CutPartsAsync(whole, item, outputPath, sideFiles, options, terminal, cancellationToken)
                        : MoveParts(whole, item, outputPath, sideFiles, options, terminal);
                    whole = null;
                    // The part is a new file, whatever was checked or there before
                    verifiedPath = null;
                    ListInArchive(archiveForPart, videoData);
                }

                await EnsureNewFileAsync(item, outputPath, wholeFile == null && outputCapture.ReusedFinishedFile);
                if (verifiedPath == null)
                {
                    fileSizeBytes = !string.IsNullOrWhiteSpace(outputPath) && File.Exists(outputPath)
                        ? new FileInfo(outputPath).Length
                        : null;
                }

                var previousFilePath = videoEntity.FilePath;
                var previousFileSize = videoEntity.FileSizeBytes;
                videoEntity.FilePath = outputPath;
                videoEntity.FileSizeBytes = fileSizeBytes;

                var (ownThumbnail, ownInfo) = (videoEntity.ThumbnailFilePath, videoEntity.InfoJsonPath);
                DiscoverSidecarFiles(videoEntity, outputPath, sideFiles);
                // Dubbed tracks merged into the video are not saved again as files of their own
                if (!runStreamlink && !onlyOwnOptions && mergedAudio == 0 && (_settings.Download?.DownloadDubs ?? true))
                    await DownloadDubsAsync(item.Url, videoData, options, outputPath, routed ? activeRoute : null, terminal, cancellationToken, login);
                // Before Settings move or delete the .info.json they are in
                var comments = await ReadCommentsToStoreAsync(item, videoEntity, cancellationToken);
                ArrangeCompanionFiles(videoEntity, outputPath, profile, terminal);
                if (item.IsTemporary)
                {
                    var temporary = Path.Combine(DownloadFolder, TemporaryVideos.FolderName);
                    videoEntity.ThumbnailFilePath = TemporaryVideos.KeepOwn(ownThumbnail, videoEntity.ThumbnailFilePath, temporary);
                    videoEntity.InfoJsonPath = TemporaryVideos.KeepOwn(ownInfo, videoEntity.InfoJsonPath, temporary);
                }

                // Use metadata if available
                if (videoData != null)
                {
                    videoEntity.SetTitleFromSite(videoData.Title);
                    // The saved file's own extension: a remux or re-encode after the download changes it (Tartube #714)
                    videoEntity.Format = FormatOfSavedFile(outputPath, videoData.Extension);
                    videoEntity.Quality = videoData.Format;
                    videoEntity.Duration = videoData.Duration.HasValue
                        ? TimeSpan.FromSeconds(videoData.Duration.Value)
                        : null;
                    videoEntity.Uploader = videoData.Uploader;
                    videoEntity.UploadDate = videoData.UploadDate;
                    videoEntity.ViewCount = videoData.ViewCount;
                    videoEntity.AgeLimit = videoData.AgeLimit ?? videoEntity.AgeLimit;
                    videoEntity.LikeCount = videoData.LikeCount;
                    videoEntity.Description = videoData.Description;
                }

                // Dubbed tracks can take minutes: the verified file is looked at once more right before it is saved
                if (verifiedPath != null && !await StillSameFileAsync(verified.Check, files, cancellationToken))
                {
                    _logger.LogWarning("The checked file changed or is gone before it was saved; the download stays failed: DownloadId={DownloadId}, Path={Path}",
                        downloadId, verified.Check.FilePath ?? "(none)");
                    terminal.AppendLine("The checked file changed before it was saved. The download stays failed, and its files are kept.");
                    item.KeepUnprovenFiles = true;
                    videoEntity.FilePath = previousFilePath;
                    videoEntity.FileSizeBytes = previousFileSize;
                    result = verified.Failed;
                }
                else
                {
                    videoEntity.Status = Models.Data.DownloadStatus.Complete;
                    videoEntity.DownloadedAt = DateTime.UtcNow;
                    VideoMarks.MarkNew(videoEntity, videoEntity.DownloadedAt.Value);
                    await MarkRecordingFinishedAsync(videoEntity, item);
                    videoEntity.FileRemovedAt = null;

                    // Cleanup partial file on successful download. The completed file itself is never removed, and
                    // a part kept because an earlier run's finished file could not be checked stays (it is not this file)
                    if (!string.IsNullOrEmpty(videoEntity.PartialFilePath))
                    {
                        if (SamePath(videoEntity.PartialFilePath, outputPath))
                        {
                            videoEntity.PartialFilePath = null;
                        }
                        else if (item.KeepUnprovenFiles)
                        {
                            _logger.LogInformation("Keeping an earlier part after the download completed: an unchecked finished file's parts are never deleted: VideoId={VideoId}, PartialFilePath={PartialFilePath}, OutputPath={OutputPath}",
                                videoEntity.Id, videoEntity.PartialFilePath, outputPath);
                            terminal.AppendLine($"Kept an earlier part, because an earlier finished file could not be checked: {videoEntity.PartialFilePath}");
                        }
                        else
                        {
                            CleanupPartialFile(videoEntity.PartialFilePath, "Download completed successfully");
                            videoEntity.PartialFilePath = null;
                        }
                    }

                    // What went wrong on the side stays on the video (its details and a marker on its row) until a
                    // later download goes without it
                    videoEntity.WarningMessage = NotableWarnings(sideFileNotes, result.ErrorOutput, login?.Secret);
                    await SaveVideoAsync(item, videoEntity);
                    await RememberUnlistedAsync(item);
                    if (comments.Count > 0)
                        await StoreCommentsAsync(videoEntity.Id, comments);
                    await SplitIntoClipsAsync(customDownload, item, videoEntity, videoData, options, sideFileNotes, terminal, cancellationToken);

                    stopwatch.Stop();

                    // Log detailed completion statistics
                    _logger.LogPerformance("DownloadVideo", stopwatch.Elapsed, new
                    {
                        DownloadId = downloadId,
                        VideoId = videoEntity.Id,
                        Title = videoEntity.Title,
                        Duration = durationSeconds,
                        FileSize = fileSizeBytes,
                        Uploader = videoEntity.Uploader,
                        Profile = profile?.Name,
                        Url = item.Url
                    });

                    _logger.LogInformation("Download completed successfully: DownloadId={DownloadId}, VideoId={VideoId}, Title={Title}, Duration={Duration}s, FileSize={FileSize}MB, DownloadTime={DownloadTime}s",
                        downloadId, videoEntity.Id, videoEntity.Title, durationSeconds, fileSizeBytes / 1024.0 / 1024.0, stopwatch.Elapsed.TotalSeconds);

                    // What went wrong on the side stays visible as a note; it does not make the download a failure.
                    // Lines with a text Settings ignore are not shown
                    var ignored = IgnoredMessages.From(_settings.Download);
                    var printed = ignored.Without(YtDlpDiagnostics.Clean(result.ErrorOutput));
                    var shownNotes = ignored.Without(sideFileNotes);
                    var warnings = DescribeWarnings(shownNotes, printed);
                    // Only something the user would miss (a subtitle, an error yt-dlp printed) changes the status text;
                    // yt-dlp's routine warnings stay in the collapsed Warnings section
                    var notable = shownNotes.Count > 0 || YtDlpDiagnostics.DescribeSideFileProblems(printed).Count > 0 ||
                                  YtDlpDiagnostics.FatalErrors(printed).Count > 0;
                    if (notable)
                    {
                        _logger.LogWarning("Download completed with warnings: DownloadId={DownloadId}, Url={Url}, Warnings={Warnings}",
                            downloadId, item.Url, LoginConfigFiles.Redact(warnings, login?.Secret));
                    }

                    item.FilePath = outputPath;
                    item.ErrorMessage = string.Empty;
                    item.Warnings = LoginConfigFiles.Redact(warnings, login?.Secret);
                    item.PartialBytes = 0;
                    item.Status = Models.DownloadStatus.Complete;
                    item.Progress = 100;
                    item.CompletedDate = DateTime.Now;
                    item.TotalBytes = fileSizeBytes ?? item.TotalBytes;
                    item.DownloadedBytes = item.TotalBytes;
                    item.FileSizeBytes = fileSizeBytes ?? 0;
                    item.ProgressInfo = string.IsNullOrEmpty(outputPath) && DownloadArchive.IsUsedBy(options)
                        ? DownloadArchive.SkippedInfo
                        : usedMirrorFallback
                        ? "Complete (via mirror)"
                        : usedFallback
                            ? "Complete in low quality. Update yt-dlp for the best quality"
                            : notable ? "Complete with warnings" : "Complete";

                    terminal.AppendLine(new string('-', 50));
                    terminal.AppendLine($"Download completed successfully!");
                    terminal.AppendLine($"Output: {videoEntity.FilePath}");

                    return true;
                }
            }

            if (item.IsLiveRecording && item.StopRecordingRequested)
            {
                return await KeepStoppedRecordingAsync(videoEntity, output, item, terminal);
            }
            else
            {
                stopwatch.Stop();
                MarkRecordingInterrupted(videoEntity, item);

                // The fatal ERROR line decides what failed and is what the user reads. Warnings printed before it
                // (retried requests, JS challenge notes) are kept apart, so they are not mistaken for the reason.
                var errorType = ParseYtDlpError(result.ErrorOutput, item.Url);
                var fatalLine = YtDlpDiagnostics.FatalLine(result.ErrorOutput);
                var errorMessage = fatalLine != null
                    ? LoginConfigFiles.Redact(fatalLine, login?.Secret)
                    : YtDlpDiagnostics.NonWarnings(result.ErrorOutput) is { Count: > 0 } printed
                        ? LoginConfigFiles.Redact(string.Join("\n", printed.TakeLast(3)), login?.Secret)
                        : "Download failed";
                if (!routed && FFmpegProxy.Ignored(options) is { } ignoredProxy && FFmpegProxy.WasStopped(result.ErrorOutput))
                {
                    // Fails the same way every time, with any proxy of this kind
                    errorType = YtDlpErrorType.FormatUnavailable;
                    errorMessage = $"{FFmpegProxy.Explain(ignoredProxy, item.IsLiveRecording || videoData?.IsLive == true)}\n{errorMessage}";
                }

                var isRetryable = IsRetryableError(errorType);

                _logger.LogWarning("Download error classified: DownloadId={DownloadId}, ErrorType={ErrorType}, IsRetryable={IsRetryable}",
                    downloadId, errorType, isRetryable);

                // An error Settings ignore skips the video instead of failing it (Tartube's "ignore errors")
                if (!item.IsLiveRecording && IgnoredMessages.From(_settings.Download).Match(fatalLine) is { } ignoredText)
                {
                    stopwatch.Stop();
                    videoEntity.Status = Models.Data.DownloadStatus.Cancelled;
                    videoEntity.ErrorMessage = null;
                    await SaveVideoAsync(item, videoEntity);

                    _logger.LogInformation("Download skipped, its error is ignored in Settings: DownloadId={DownloadId}, URL={Url}, Ignored={Ignored}, Error={ErrorMessage}",
                        downloadId, item.Url, ignoredText, errorMessage);
                    item.IgnoredError = errorMessage;
                    item.Status = Models.DownloadStatus.Cancelled;
                    item.ErrorMessage = string.Empty;
                    item.ErrorType = errorType;
                    item.Warnings = errorMessage;
                    item.ProgressInfo = Loc.Saved("Queue.SkippedIgnoredError");

                    terminal.AppendLine(new string('-', 50));
                    terminal.AppendLine($"Download skipped: the error has '{ignoredText}', which Settings ignore ({errorMessage})");
                    return false;
                }

                videoEntity.Status = Models.Data.DownloadStatus.Failed;
                if (errorType == YtDlpErrorType.VideoUnavailable)
                {
                    videoEntity.IsMissing = true;
                    videoEntity.MissingDetectedAt ??= DateTime.UtcNow;
                    videoEntity.MissingReason = MissingVideoDetector.UnavailableOnlineReason;
                }

                // Handle partial file based on KeepPartialDownloads setting. A finished file that could not be
                // checked keeps its parts whatever the setting: only a positive check may lead to deleting them
                SettleWholeVideo(whole, wholeFile, item, videoEntity, terminal, cancelled: false);
                await TrackUnfinishedFilesAsync(videoEntity, output, item.KeepUnprovenFiles, files);
                if (!_settings.KeepPartialDownloads && !item.KeepUnprovenFiles && !string.IsNullOrEmpty(videoEntity.PartialFilePath))
                {
                    CleanupPartialFile(videoEntity.PartialFilePath, "Download failed and KeepPartialDownloads is false");
                    videoEntity.PartialFilePath = null;
                }
                else if (!string.IsNullOrEmpty(videoEntity.PartialFilePath))
                {
                    _logger.LogInformation("Preserving partial file for resume: VideoId={VideoId}, PartialFilePath={PartialFilePath}",
                        videoEntity.Id, videoEntity.PartialFilePath);
                }

                // What is really left on disk: also the parts kept because a finished file could not be checked
                var keptBytes = _settings.KeepPartialDownloads || item.KeepUnprovenFiles ? await KeptBytesAsync(output, files) : 0;
                if (errorType == YtDlpErrorType.VpnRouteUnavailable)
                {
                    // "Connection through VPN route Proton 1 timed out while downloading the video (gave up after
                    // 10 retries). 229 MB kept for resume." and yt-dlp's own line under it
                    var plain = YtDlpDiagnostics.DescribeProxyFailure(fatalLine ?? errorMessage, activeRoute, keptBytes);
                    errorMessage = $"{plain}\n{errorMessage}";
                }
                else if (keptBytes > 0)
                {
                    errorMessage = $"{errorMessage}\n{YtDlpDiagnostics.FormatBytes(keptBytes)} kept for resume.";
                }

                errorMessage = ErrorMessageProvider.DescribeYtDlpFailure(errorType, errorMessage);
                var warningText = LoginConfigFiles.Redact(DescribeWarnings([],
                    IgnoredMessages.From(_settings.Download).Without(YtDlpDiagnostics.Warnings(result.ErrorOutput))), login?.Secret);
                videoEntity.ErrorMessage = $"[{errorType}] {errorMessage}";
                videoEntity.WarningMessage = string.IsNullOrWhiteSpace(warningText) ? null : warningText;
                await SaveVideoAsync(item, videoEntity);

                _logger.LogError("Download failed: DownloadId={DownloadId}, URL={Url}, Route={Route}, Duration={Duration}s, ErrorType={ErrorType}, Error={ErrorMessage}, KeptBytes={KeptBytes}, Warnings={Warnings}",
                    downloadId, item.Url, activeRoute ?? VpnRoutes.Direct, stopwatch.Elapsed.TotalSeconds, errorType, errorMessage, keptBytes, warningText);

                item.Status = Models.DownloadStatus.Failed;
                item.ErrorMessage = errorMessage;
                item.ErrorType = errorType;
                item.Warnings = warningText;
                item.PartialBytes = keptBytes;

                terminal.AppendLine(new string('-', 50));
                terminal.AppendLine($"Download FAILED [{errorType}]: {errorMessage}");
                terminal.AppendLine($"Retryable: {(isRetryable ? "Yes" : "No")}");

                return false;
            }
        }
        catch (OperationCanceledException) when (item.IsLiveRecording && item.StopRecordingRequested && videoEntity != null)
        {
            return await KeepStoppedRecordingAsync(videoEntity, output, item, terminal);
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            if (videoEntity != null)
                MarkRecordingInterrupted(videoEntity, item);

            _logger.LogWarning("Download cancelled: DownloadId={DownloadId}, URL={Url}, VideoId={VideoId}, Duration={Duration}s",
                downloadId, item.Url, videoEntity?.Id, stopwatch.Elapsed.TotalSeconds);

            // Update video entity with cancelled status
            if (videoEntity != null)
            {
                // A paused download, or one that continues at the next start, still has to be downloaded
                videoEntity.Status = item.Status switch
                {
                    Models.DownloadStatus.Paused => Models.Data.DownloadStatus.Paused,
                    Models.DownloadStatus.Queued => Models.Data.DownloadStatus.Queued,
                    _ => Models.Data.DownloadStatus.Cancelled
                };

                // Handle partial file based on KeepPartialDownloads setting. Parts kept because a finished file could
                // not be checked stay whatever the setting
                SettleWholeVideo(whole, wholeFile, item, videoEntity, terminal, cancelled: true);
                await TrackUnfinishedFilesAsync(videoEntity, output, item.KeepUnprovenFiles, files);
                if (!_settings.KeepPartialDownloads && !item.KeepUnprovenFiles && !string.IsNullOrEmpty(videoEntity.PartialFilePath))
                {
                    CleanupPartialFile(videoEntity.PartialFilePath, "Download cancelled and KeepPartialDownloads is false");
                    videoEntity.PartialFilePath = null;
                }
                else if (!string.IsNullOrEmpty(videoEntity.PartialFilePath))
                {
                    _logger.LogInformation("Preserving partial file for resume: VideoId={VideoId}, PartialFilePath={PartialFilePath}",
                        videoEntity.Id, videoEntity.PartialFilePath);
                }

                await SaveVideoAsync(item, videoEntity);
                _logger.LogDebug("Video entity updated to {Status} status: VideoId={VideoId}", videoEntity.Status, videoEntity.Id);
            }

            // Pausing, and closing the application, stop it in the same way but set their own status first
            if (item.Status == Models.DownloadStatus.Downloading)
            {
                item.Status = Models.DownloadStatus.Cancelled;
                item.ProgressInfo = "Cancelled";
            }

            terminal.AppendLine(new string('-', 50));
            terminal.AppendLine("Download CANCELLED by user.");

            return false;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();

            _logger.LogError(ex, "Download exception: DownloadId={DownloadId}, URL={Url}, VideoId={VideoId}, Duration={Duration}s, ErrorType={ErrorType}, Message={Message}",
                downloadId, item.Url, videoEntity?.Id, stopwatch.Elapsed.TotalSeconds, ex.GetType().Name, ex.Message);

            // Update video entity with failure
            if (videoEntity != null)
            {
                videoEntity.Status = Models.Data.DownloadStatus.Failed;
                videoEntity.ErrorMessage = ex.Message;
                videoEntity.WarningMessage = null;

                // Handle partial file based on KeepPartialDownloads setting. Parts kept because a finished file could
                // not be checked stay whatever the setting
                SettleWholeVideo(whole, wholeFile, item, videoEntity, terminal, cancelled: false);
                await TrackUnfinishedFilesAsync(videoEntity, output, item.KeepUnprovenFiles, files);
                if (!_settings.KeepPartialDownloads && !item.KeepUnprovenFiles && !string.IsNullOrEmpty(videoEntity.PartialFilePath))
                {
                    CleanupPartialFile(videoEntity.PartialFilePath, "Download exception and KeepPartialDownloads is false");
                    videoEntity.PartialFilePath = null;
                }
                else if (!string.IsNullOrEmpty(videoEntity.PartialFilePath))
                {
                    _logger.LogInformation("Preserving partial file for resume: VideoId={VideoId}, PartialFilePath={PartialFilePath}",
                        videoEntity.Id, videoEntity.PartialFilePath);
                }

                await SaveVideoAsync(item, videoEntity);
                _logger.LogDebug("Video entity updated to Failed status: VideoId={VideoId}, ErrorMessage={ErrorMessage}",
                    videoEntity.Id, ex.Message);
            }

            item.Status = Models.DownloadStatus.Failed;
            item.ErrorMessage = ex.Message;
            item.ErrorType = ex switch
            {
                Exceptions.DownloadException { ErrorType: Exceptions.DownloadErrorType.InsufficientDiskSpace } => YtDlpErrorType.InsufficientDiskSpace,
                // Fails the same way on every route, until the profile is changed
                Exceptions.DownloadException { ErrorType: Exceptions.DownloadErrorType.OptionLeavesRoute } => YtDlpErrorType.FormatUnavailable,
                Exceptions.DownloadException { ErrorType: Exceptions.DownloadErrorType.PartNotCut } => YtDlpErrorType.ConversionFailed,
                _ => ParseYtDlpError([ex.Message], item.Url)
            };
            item.ProgressInfo = "Failed";

            terminal.AppendLine(new string('-', 50));
            terminal.AppendLine($"Download EXCEPTION: {ex.GetType().Name}");
            terminal.AppendLine(ex.Message);

            return false;
        }
        finally
        {
            output.Close();
            await ReleaseChosenNameAsync(heldName);
            // Skipped, or already in the library's archive: nothing continues it
            if (whole != null && !item.KeepUnprovenFiles && item.Status is Models.DownloadStatus.Complete or Models.DownloadStatus.Cancelled)
                DeleteWholeVideo(whole, terminal);
            // Also after a failure or a cancel; a crash leaves it for RemoveLeftovers at the next start
            LoginConfigFiles.Delete(login?.ConfigFile);
            LoginConfigFiles.Delete(login?.OtherConfigFile);
            if (throttled)
                _throttle.Release();
            _logger.LogDebug("Throttle released: DownloadId={DownloadId}, AvailableSlots={Available}",
                downloadId, _throttle.CurrentCount);
        }
    }

    /// <summary>
    /// The first line of each yt-dlp run in a download's output: which video, which attempt and which route, so a
    /// log read later says whose it is.
    /// </summary>
    internal static string AttemptHeader(DownloadItem item, DownloadAttempt? attempt, string? route)
    {
        var id = DuplicateDetectionService.VideoIdOf(item.Url) ?? item.Url;
        var title = DownloadItem.IsPlaceholderTitle(item.Title) ? id : item.Title;
        return $"=== {title} [{id}] · attempt {attempt?.Number ?? 1} · route {route ?? VpnRoutes.Direct} ===";
    }

    /// <summary>
    /// A temporary download of a video that has a file of its own fails before anything changes: its entry would name
    /// the temporary file, and leave the library with it.
    /// </summary>
    private bool RefuseTemporary(DownloadItem item, Video video, TerminalInstance terminal)
    {
        var why = Loc.Saved("Download.TemporaryHasFile", video.FilePath);
        _logger.LogWarning("Not downloaded into the Temporary folder: VideoId={VideoId} has a file of its own ({FilePath}, Status={Status})",
            video.Id, video.FilePath ?? string.Empty, video.Status);
        item.Status = Models.DownloadStatus.Failed;
        item.ErrorMessage = why;
        // Trying again would find the same file
        item.ErrorType = YtDlpErrorType.HasOwnFile;
        item.ProgressInfo = "Failed";
        terminal.AppendLine(why);
        return false;
    }

    private Task SaveVideoAsync(DownloadItem item, Video video)
    {
        if (video.Status == Models.Data.DownloadStatus.Complete)
        {
            video.IsMissing = false;
            video.MissingDetectedAt = null;
            video.MissingReason = null;
            video.ErrorMessage = null;
        }

        return item.SkipLibrary ? Task.CompletedTask : _videoRepository.UpdateAsync(video);
    }

    /// <param name="profile">The download's profile, whose own timeout, retries, source address and IP version are used.</param>
    private OptionSet BuildFetchOptions(DownloadProfile? profile = null)
    {
        var options = new OptionSet();

        options.AddCustomOption("--encoding", "utf-8");
        // "Use only these options" leaves out the logins of Settings, for the details as for the download
        var usesLogins = profile?.OnlyCustomArguments != true;
        if (usesLogins)
            ApplyCookieAuthenticationFromSettings(options);
        ApplyNetworkSettings(options, limitSpeed: false, profile);
        ApplyJavaScriptRuntime(options);
        ProfileAdvancedOptions.ApplyToFetch(options, profile);
        if (usesLogins)
            DownloadExtras.ApplyNetrcAndConfigFile(options, _settings.OtherLogins, _logger);

        return options;
    }

    /// <summary>
    /// Build yt-dlp options from a download profile
    /// </summary>
    private OptionSet BuildOptionsFromProfile(DownloadProfile? profile)
    {
        return BuildOptionsFromProfile(profile, null);
    }

    /// <summary>
    /// Build yt-dlp options from a download profile with optional URL for credential lookup
    /// </summary>
    internal OptionSet BuildOptionsFromProfile(DownloadProfile? profile, string? url)
        => BuildDownloadOptions(profile, false, ExternalDownloaderDetector.Resolve(_settings, profile, _logger));

    private OptionSet BuildDownloadOptions(
        DownloadProfile? profile,
        bool skipArchive,
        ExternalDownloader? external,
        FileNameRules? subscriptionFileNames = null,
        PlaylistPlace? playlist = null,
        bool companionFiles = true)
    {
        var options = new OptionSet
        {
            Output = Path.Combine(DownloadFolder, "%(title)s.%(ext)s")
        };

        options.AddCustomOption("--encoding", "utf-8");
        if (profile?.OnlyCustomArguments == true)
        {
            // Tartube's "Use ONLY these options". Beside them stays what a profile's arguments cannot say themselves:
            // where the file goes and its name, the JavaScript runtime and the proxy of Settings
            _logger.LogInformation("Profile '{ProfileName}' ({ProfileId}): only its extra arguments are used", profile.Name, profile.Id);
            ApplyCustomArguments(profile, options);
            ExtractorArguments.Combine(options);
            ApplyFileNames(options, profile, subscriptionFileNames, playlist);
            ApplyProxyFromSettings(options);
            ApplyJavaScriptRuntime(options);
            ApplyOutputNeeds(options);
            return options;
        }

        // Companion files next to the video, laid out like Tartube's: Title.info.json, Title.description,
        // Title.jpg and Title.<lang>.vtt
        if (companionFiles && (_settings.Download?.WriteThumbnail ?? true))
        {
            options.WriteThumbnail = true;
            options.ConvertThumbnails = "jpg";
        }

        if (companionFiles && (_settings.Download?.WriteInfoJson ?? true))
        {
            options.WriteInfoJson = true;
        }

        if (companionFiles && (_settings.Download?.WriteDescription ?? true))
        {
            options.WriteDescription = true;
        }

        if (companionFiles && _settings.Download?.WriteComments == true)
            VideoComments.AddCommentOptions(options, _settings.Download.MaxComments);

        if (!skipArchive)
            ApplyDownloadArchive(options, _settings.Download);
        external?.Apply(options);

        ApplySubtitleArgs(options, GetSubtitleOptionsFromSettings(profile));
        ApplySponsorBlock(options, profile);

        if (profile == null)
        {
            options.Format = GetFormatForQuality(_settings.PreferredQuality);
            _logger.LogDebug("Using preferred quality: {Quality} -> {Format}", _settings.PreferredQuality, options.Format);
            // Without a profile, Settings decide what is embedded in the file
            if (_settings.Download?.EmbedThumbnail == true)
                options.EmbedThumbnail = true;
            if (_settings.Download?.EmbedMetadata == true)
                options.EmbedMetadata = true;
        }
        else
        {
            ApplyProfileSettings(profile, options);
            ExtractorArguments.Combine(options);
        }

        ApplyConcurrentFragments(options, profile, _settings.Download, _logger);
        ApplyFileNames(options, profile, subscriptionFileNames, playlist);
        DownloadExtras.ApplyFileRules(options, _settings.Download);
        DownloadExtras.ApplyShortcut(options, _settings.Download);

        // Apply cookie authentication from settings (for YouTube bot detection bypass)
        ApplyCookieAuthenticationFromSettings(options);
        ApplyNetworkSettings(options, limitSpeed: true, profile);
        ApplyJavaScriptRuntime(options);
        DownloadExtras.ApplyNetrcAndConfigFile(options, _settings.OtherLogins, _logger);

        ApplyOutputNeeds(options);

        // A site login is added by the download itself (ApplyAuthenticationOptions), which also removes its file
        return options;
    }

    /// <summary>
    /// What Jo3ba needs to follow a download: YoutubeDLSharp asks for the name of the file, which makes yt-dlp silent,
    /// and for files without ".part".
    /// </summary>
    private static void ApplyOutputNeeds(OptionSet options)
    {
        options.AddCustomOption("--no-quiet", true);
        options.AddCustomOption("--progress", true);
        options.AddCustomOption("--progress-delta", "1");
        options.AddCustomOption("--part", true);
    }

    /// <summary>Whether the "SponsorBlock skipped" notice was shown in this session.</summary>
    private static int _sponsorBlockNoticeShown;

    /// <summary>Shows a notice to the user; the app's notifications by default.</summary>
    internal static Action<string, string> ShowNotice { get; set; } = (title, message) =>
        (App.ServiceProvider?.GetService(typeof(INotificationService)) as INotificationService)?.ShowWarning(title, message, 10);

    /// <summary>
    /// Adds yt-dlp's <c>--download-archive</c> option when enabled in Settings.
    /// </summary>
    internal static void ApplyDownloadArchive(OptionSet options, DownloadSettings? download)
    {
        var archivePath = download?.ResolveDownloadArchivePath();
        if (string.IsNullOrWhiteSpace(archivePath))
            return;

        var dir = Path.GetDirectoryName(archivePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        options.AddCustomOption("--download-archive", DownloadArchive.EscapePath(archivePath));
    }

    /// <summary>
    /// The format and subtitle languages picked for this download in Add Download (DL29) win over the profile and
    /// Settings: <c>-f</c> becomes the picked format, and the picked languages are saved (with auto-generated
    /// subtitles when one of them is). Nothing picked leaves the options as they are.
    /// </summary>
    internal static void ApplyPickedChoices(OptionSet options, DownloadItem item, ILoggerService? logger = null)
    {
        if (!string.IsNullOrWhiteSpace(item.FormatSelector))
        {
            // A format string typed in Add Download that is not allowed is left out
            if (ProfileValidator.ValidateFormatString(item.FormatSelector) is { } problem)
            {
                logger?.LogWarning("The format chosen for {Url} is not used: {Problem}", item.Url, problem);
            }
            else
            {
                logger?.LogInformation("Format picked for this download: {Format} (instead of {Previous})",
                    item.FormatSelector, options.Format ?? "(yt-dlp default)");
                options.Format = item.FormatSelector.Trim();
            }
        }

        if (!string.IsNullOrWhiteSpace(item.SubtitleLanguages))
        {
            options.WriteSubs = true;
            options.SubLangs = item.SubtitleLanguages.Trim();
            if (item.AutoSubtitles)
                options.WriteAutoSubs = true;
            logger?.LogInformation("Subtitles picked for this download: {Languages}, Auto={Auto}",
                item.SubtitleLanguages, item.AutoSubtitles);
        }
    }

    /// <summary>
    /// Settings' highest resolution for all downloads: over the profile and the format picked for this download. Sound
    /// has none, and a profile that uses only its own options is left alone.
    /// </summary>
    private void ApplyHighestResolution(OptionSet options, DownloadProfile? profile)
    {
        if (options.ExtractAudio == true || profile?.OnlyCustomArguments == true)
            return;
        var limited = DownloadFormats.Limited(options.Format, _settings.Download?.HighestResolution);
        if (limited == options.Format)
            return;
        _logger.LogInformation("Highest resolution {Highest} for all downloads: {Format} (instead of {Previous})",
            _settings.Download!.HighestResolution, limited!, options.Format ?? "(yt-dlp default)");
        options.Format = limited;
    }

    /// <summary>
    /// The download's own speed limit (from the schedule that queued it) replaces the one of Settings → Network.
    /// None leaves the options as they are. When Settings say that a limit is for all downloads together, it is
    /// divided by how many of the schedule's downloads may run at once.
    /// </summary>
    internal static void ApplyOwnSpeedLimit(OptionSet options, DownloadItem item, AppSettings settings, ILoggerService? logger = null)
    {
        if (item.SpeedLimitKbps is not int kbps || kbps <= 0)
            return;

        var atOnce = DownloadsAtOnceNow(settings);
        if (item.BatchDownloadsAtOnce is int ofBatch && ofBatch > 0)
            atOnce = Math.Min(atOnce, ofBatch);
        kbps = settings.Bandwidth?.ShareKbps(kbps, atOnce) ?? kbps;

        options.DeleteCustomOption("--limit-rate");
        options.AddCustomOption("--limit-rate", $"{kbps}K");
        logger?.LogInformation("Speed limit of this download (its schedule's): {Kbps} KB/s, Url={Url}", kbps, item.Url);
    }

    /// <summary>
    /// Applies an optional clip section (<c>--download-sections</c>) to yt-dlp options.
    /// </summary>
    internal static void ApplyDownloadSections(OptionSet options, string? downloadSections)
    {
        if (string.IsNullOrWhiteSpace(downloadSections))
            return;

        options.AddCustomOption("--download-sections", downloadSections.Trim());
    }

    /// <summary>
    /// Marks or removes SponsorBlock segments as chosen in Settings, or in the profile (e.g. a channel's profile).
    /// A profile's own --sponsorblock-* arguments win over both. The categories always come from Settings.
    /// Skipped, with a warning, when FFmpeg cannot be found, since both need it.
    /// </summary>
    private void ApplySponsorBlock(OptionSet options, DownloadProfile? profile)
    {
        var fromProfile = SponsorBlockArguments(profile?.CustomArguments);
        if (fromProfile.Count > 0)
        {
            // They reach yt-dlp with the profile's other custom arguments; the setting is not added on top
            _logger.LogInformation("SponsorBlock from profile {Profile}: {Arguments}", profile!.Name,
                string.Join(" ", fromProfile.Select(a => $"{a.Option} {a.Value}".Trim())));
            return;
        }

        var download = _settings.Download;
        var mode = profile?.SponsorBlockMode ?? download?.SponsorBlockMode ?? SponsorBlockMode.Off;
        if (profile?.SponsorBlockMode != null)
            _logger.LogInformation("SponsorBlock from profile {Profile}: {Mode}", profile.Name, mode);
        if (mode == SponsorBlockMode.Off)
            return;

        var categories = SponsorBlockCategory.All
            .Where(c => (download?.SponsorBlockCategories ?? [.. SponsorBlockCategory.Defaults]).Contains(c.Id, StringComparer.OrdinalIgnoreCase))
            .Select(c => c.Id)
            .ToList();
        if (categories.Count == 0)
        {
            _logger.LogWarning("SponsorBlock is {Mode} but no category is ticked; nothing to do", mode);
            return;
        }

        if (!IsToolAvailable(_settings.FFmpegPath))
        {
            _logger.LogWarning("SponsorBlock skipped: FFmpeg not found at {FFmpegPath}. Downloading without it", _settings.FFmpegPath ?? "");
            if (Interlocked.Exchange(ref _sponsorBlockNoticeShown, 1) == 0)
                ShowNotice(Loc.T("Notice.SponsorBlockSkippedTitle"), Loc.T("Notice.SponsorBlockSkippedMessage"));
            return;
        }

        var modeOption = mode == SponsorBlockMode.Remove ? "--sponsorblock-remove" : "--sponsorblock-mark";
        options.AddCustomOption(modeOption, string.Join(",", categories));
        if (!string.IsNullOrWhiteSpace(download?.SponsorBlockApiUrl))
            options.AddCustomOption("--sponsorblock-api", download.SponsorBlockApiUrl.Trim());
        _logger.LogDebug("SponsorBlock: {Option} {Categories}", modeOption, string.Join(",", categories));
    }

    /// <summary>Whether the "chapters skipped" notice was shown in this session.</summary>
    private static int _chaptersNoticeShown;

    /// <summary>The folder and file names of chapter files, under the video's folder. See <see cref="ChapterOutput"/>.</summary>
    internal const string ChapterFileTemplate = "%(title)s - chapters/%(section_number)03d %(section_title)s.%(ext)s";

    /// <summary>
    /// yt-dlp's "chapter:" output template for a video saved as <paramref name="videoOutput"/>: a
    /// "&lt;title&gt; - chapters" folder next to the video, with one numbered file per chapter.
    /// </summary>
    internal static string ChapterOutput(string videoOutput)
    {
        var folder = Path.GetDirectoryName(videoOutput);
        return "chapter:" + (string.IsNullOrEmpty(folder) ? ChapterFileTemplate : Path.Combine(folder, ChapterFileTemplate));
    }

    /// <summary>
    /// The profile's chapter choices: "Split into chapters" (--split-chapters, files in the video's folder) and
    /// "Remove chapters matching" (--remove-chapters, cut out of the file). Both need FFmpeg: without it they are
    /// skipped with a warning and the video downloads whole. A profile's own extra arguments for them win.
    /// </summary>
    internal void ApplyTypeOutputs(OptionSet options, DownloadProfile? profile, FileNameRules fileNames, string videoOutput)
    {
        var chapterOutput = FileTypeNames.Apply(options, fileNames, videoOutput, _logger);
        if (profile == null)
            return;
        var customSplit = HasCustomArgument(profile, "--split-chapters");
        if (customSplit && chapterOutput != null)
            options.AddCustomOption("--output", chapterOutput);
        if (profile.OnlyCustomArguments)
            return;
        var split = profile.SplitChapters && !customSplit;
        var remove = string.IsNullOrWhiteSpace(profile.RemoveChapters) || HasCustomArgument(profile, "--remove-chapters")
            ? null
            : profile.RemoveChapters.Trim();
        if (!split && remove == null)
            return;

        if (!IsToolAvailable(_settings.FFmpegPath))
        {
            _logger.LogWarning("Chapters skipped for profile {Profile}: FFmpeg not found at {FFmpegPath}. Downloading the whole video",
                profile.Name, _settings.FFmpegPath ?? "");
            if (Interlocked.Exchange(ref _chaptersNoticeShown, 1) == 0)
                ShowNotice(Loc.T("Notice.ChaptersSkippedTitle"), Loc.T("Notice.ChaptersSkippedMessage"));
            return;
        }

        if (remove != null)
        {
            var problem = ProfileValidator.ValidateRemoveChapters(remove);
            if (problem != null)
            {
                _logger.LogWarning("Profile {Profile}: chapters are not removed. {Problem}", profile.Name, problem);
            }
            else
            {
                options.AddCustomOption("--remove-chapters", remove);
                _logger.LogInformation("Profile {Profile}: removing chapters matching {Pattern}", profile.Name, remove);
            }
        }

        if (split)
        {
            var output = chapterOutput ?? ChapterOutput(videoOutput);
            options.AddCustomOption("--split-chapters", true);
            options.AddCustomOption("--output", output);
            _logger.LogInformation("Profile {Profile}: splitting into chapters, {Output}", profile.Name, output);
        }
    }

    private static bool HasCustomArgument(DownloadProfile profile, string flag)
    {
        try
        {
            return ProfileValidator.ParseArguments(profile.CustomArguments)
                .Any(a => a.Flag.Equals(flag, StringComparison.OrdinalIgnoreCase));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>The --sponsorblock-* options in a profile's custom arguments, each with its value when it has one.</summary>
    internal static IReadOnlyList<(string Option, string? Value)> SponsorBlockArguments(string? customArguments)
    {
        var parts = (customArguments ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = new List<(string, string?)>();
        for (var index = 0; index < parts.Length; index++)
        {
            if (!parts[index].StartsWith("--sponsorblock-", StringComparison.OrdinalIgnoreCase)
                && !parts[index].Equals("--no-sponsorblock", StringComparison.OrdinalIgnoreCase))
                continue;
            var hasValue = index + 1 < parts.Length && !parts[index + 1].StartsWith('-');
            found.Add((parts[index], hasValue ? parts[++index] : null));
        }

        return found;
    }

    /// <summary>
    /// Whether a tool such as FFmpeg is there: a file or the folder it is in, or a bare name found on the PATH.
    /// </summary>
    internal static bool IsToolAvailable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        var tool = path.Trim().Trim('"');
        if (Path.IsPathRooted(tool) || tool.Contains(Path.DirectorySeparatorChar) || tool.Contains(Path.AltDirectorySeparatorChar))
            return File.Exists(tool) || Directory.Exists(tool);

        var extensions = OperatingSystem.IsWindows() && !Path.HasExtension(tool)
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE").Split(';', StringSplitOptions.RemoveEmptyEntries)
            : [string.Empty];
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(folder => extensions.Any(extension =>
            {
                try
                {
                    return File.Exists(Path.Combine(folder.Trim('"'), tool + extension));
                }
                catch (ArgumentException)
                {
                    return false;
                }
            }));
    }

    /// <summary>
    /// Apply cookie authentication from app settings to OptionSet
    /// </summary>
    /// <returns>True if cookies are being used, false otherwise</returns>
    private bool ApplyCookieAuthenticationFromSettings(OptionSet options)
    {
        if (_settings.Download == null ||
            string.IsNullOrEmpty(_settings.Download.CookiesFromBrowser) ||
            _settings.Download.CookiesFromBrowser == "none")
        {
            return false;
        }

        if (!_settings.Download.Validate())
        {
            _logger.LogWarning("Invalid cookie browser setting: {Browser}", _settings.Download.CookiesFromBrowser);
            return false;
        }

        // "browser", "browser:profile" or, with a Linux keyring, "browser+KEYRING:profile"
        var cookiesBrowser = _settings.Download.CookiesFromBrowserValue()!;
        options.CookiesFromBrowser = cookiesBrowser;
        _logger.LogInformation("Cookie authentication enabled: {CookiesBrowser}", cookiesBrowser);
        return true;
    }

    // bestvideo+bestaudio avoids the yt-dlp warning about "-f best"; falls back when merging is not possible
    /// <summary>
    /// yt-dlp uses Deno by itself, but Node.js only when asked to. Without one of them YouTube formats are missing.
    /// Settings → Tools can choose the runtime and its path (<see cref="DownloadExtras.ApplyJavaScriptRuntime"/>).
    /// </summary>
    private void ApplyJavaScriptRuntime(OptionSet options) => DownloadExtras.ApplyJavaScriptRuntime(options, _settings, _logger);

    /// <summary>
    /// Matches the number of download slots to the current setting. Raising it frees slots at once;
    /// lowering it takes slots back as running downloads finish. Before, the startup value stayed for good.
    /// </summary>
    private void SyncThrottleCapacity()
    {
        // The timed limits of Settings → Network may allow another number of downloads during their hours
        var desired = DownloadsAtOnceNow(_settings);
        lock (_throttleSync)
        {
            var delta = desired - _throttleCapacity;
            if (delta == 0)
                return;
            _logger.LogInformation("Download slots changed: {Old} -> {New}", _throttleCapacity, desired);
            _throttleCapacity = desired;
            if (delta > 0)
            {
                _throttle.Release(delta);
            }
            else
            {
                _ = Task.Run(async () =>
                {
                    for (var taken = 0; taken < -delta; taken++)
                        await _throttle.WaitAsync();
                });
            }
        }
    }

    /// <summary>
    /// One download through the proxy list: it takes the next proxy that is not resting. When that proxy is
    /// blocked, rate-limited or cannot connect, the proxy rests (10 minutes, then 30, then 2 hours) and the download
    /// moves to the next proxy and resumes from its part files. Moving does not use up one of the download's
    /// attempts; each proxy is tried once per download. Other failures (a missing video, a format error) end it.
    /// </summary>
    private async Task<bool> DownloadThroughProxyListAsync(
        DownloadItem item,
        DownloadProfile? profile,
        TerminalInstance terminal,
        IReadOnlyList<string> proxies,
        CancellationToken cancellationToken)
    {
        item.ActiveVpnRoute = VpnRoutes.Direct;
        if (proxies.Count == 0)
        {
            var empty = Loc.Saved("Download.ProxyListEmpty");
            _logger.LogWarning("The proxy list is on but has no usable proxy; not downloading without one: {Url}", item.Url);
            item.ErrorMessage = empty;
            item.ErrorType = YtDlpErrorType.NetworkError;
            item.Status = Models.DownloadStatus.Failed;
            item.ProgressInfo = "Failed";
            terminal.AppendLine(empty);
            return false;
        }

        var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? previous = null;
        while (true)
        {
            var proxy = ProxyRotator.Next(proxies, tried);
            if (proxy == null)
            {
                DescribeNoProxyLeft(item, terminal, proxies.Count, tried.Count);
                return false;
            }

            tried.Add(proxy);
            item.ActiveProxy = proxy;
            var shown = ProxyList.Redact(proxy);
            if (previous != null)
            {
                // The last proxy's error stays until another proxy is tried, for the "no proxy worked" message
                item.ErrorMessage = string.Empty;
                terminal.AppendLine($"Switching proxy: {ProxyList.Redact(previous)} -> {shown}");
                item.ProgressInfo = Loc.Saved("Download.SwitchingToNextProxy");
            }

            AppendRoute(terminal, null, switching: false);
            terminal.AppendLine($"Proxy from the list: {shown}");
            _logger.LogInformation("Download uses a proxy from the list: Url={Url}, Proxy={Proxy}, Try={Try}, Proxies={Count}, Resting={Resting}",
                item.Url, shown, tried.Count, proxies.Count, ProxyRotator.RestingCount(proxies));

            var routeAttempt = new RouteAttempt();
            if (await TryRouteAsync(item, profile, terminal, null, Array.Empty<string>(), routeAttempt, cancellationToken))
                return true;
            // A stopped (paused, cancelled) download ends here: its proxy is not blamed. A finished file that could
            // not be checked is kept, and no other proxy starts the download again
            // So does one skipped for an error that Settings ignore
            if (cancellationToken.IsCancellationRequested || item.IgnoredError != null || StopsForUnprovenFile(item, terminal, routeAttempt))
                return false;
            if (!ShouldRotateProxy(item.ErrorType))
            {
                _logger.LogInformation("Download failed through proxy {Proxy} with {ErrorType}; another proxy would not help: {Url}",
                    shown, item.ErrorType, item.Url);
                return false;
            }

            var rest = ProxyRotator.Rest(proxy, item.ErrorType.ToString());
            _logger.LogWarning("Proxy {Proxy} failed with {ErrorType}; it rests for {Minutes} minutes and the download moves to the next proxy: {Url}",
                shown, item.ErrorType, rest.TotalMinutes, item.Url);
            terminal.AppendLine($"Proxy {shown} failed ({DescribeProxyBlock(item.ErrorType)}). It rests for {FormatRest(rest)}.");
            // Another proxy would start the recording again from nothing
            if (HasStartedRecording(item))
            {
                _logger.LogWarning("Not switching proxy for a recording that has started: {Url}", item.Url);
                return false;
            }

            previous = proxy;
            item.Status = Models.DownloadStatus.Downloading;
        }
    }

    /// <summary>Hands out the proxies of the proxy list in turn and keeps blocked ones resting.</summary>
    internal ProxyRotator ProxyRotator { get; } = new();

    /// <summary>Failures after which the download moves to the next proxy of the list, and the proxy rests.</summary>
    internal static bool ShouldRotateProxy(YtDlpErrorType errorType) => errorType is
        YtDlpErrorType.VpnRouteUnavailable or YtDlpErrorType.NetworkError or
        YtDlpErrorType.AccessBlocked or YtDlpErrorType.BotDetection or YtDlpErrorType.RateLimited;

    private static string DescribeProxyBlock(YtDlpErrorType errorType) => errorType switch
    {
        YtDlpErrorType.RateLimited => "too many requests",
        YtDlpErrorType.BotDetection => "the site asked to confirm it is not a bot",
        YtDlpErrorType.AccessBlocked => "the site blocked it",
        _ => "could not connect"
    };

    internal static string DownloadingText(double percent) => FormattableString.Invariant($"Downloading... {percent:F1}%");

    internal static string FormatRest(TimeSpan rest) => rest.TotalHours >= 1
        ? FormattableString.Invariant($"{rest.TotalHours:0.#} hour{(rest.TotalHours == 1 ? "" : "s")}")
        : FormattableString.Invariant($"{rest.TotalMinutes:0} minutes");

    /// <summary>No proxy of the list is left for this download: all are resting, or all were tried.</summary>
    private void DescribeNoProxyLeft(DownloadItem item, TerminalInstance terminal, int count, int tried)
    {
        var summary = tried == 0
            ? Loc.Saved("Download.EveryProxyResting", count)
            : tried == 1
                ? Loc.Saved("Download.OnlyProxyFailed")
                : Loc.Saved("Download.NoProxyWorked", tried);
        var last = item.ErrorMessage;
        item.ErrorMessage = string.IsNullOrWhiteSpace(last) || tried == 0 ? summary : Loc.Saved("Download.LastError", summary, last);
        if (tried == 0)
            item.ErrorType = YtDlpErrorType.NetworkError;
        item.Status = Models.DownloadStatus.Failed;
        item.ProgressInfo = "Failed";
        terminal.AppendLine(summary);
        _logger.LogWarning("No proxy from the list is left: Url={Url}, Proxies={Count}, Tried={Tried}", item.Url, count, tried);
    }

    /// <summary>The proxy of the proxy list this download uses, unless a VPN route replaces it later.</summary>
    private static void ApplyListProxy(OptionSet options, DownloadItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.ActiveProxy))
            options.Proxy = item.ActiveProxy;
    }

    /// <summary>Failed attempts (other than a failed route) before a download gives up on switching routes.</summary>
    internal const int MaxAttemptsAcrossRoutes = 3;

    /// <summary>Servers a pinned Proton connection tries before the download fails.</summary>
    internal const int MaxServersPerPinnedRoute = 3;

    /// <summary>
    /// One attempt on one route: start its gateway, check that it passes traffic, then download. A route that
    /// cannot start or does not answer fails at once as <see cref="YtDlpErrorType.VpnRouteUnavailable"/>,
    /// before yt-dlp spends minutes on it.
    /// </summary>
    private async Task<bool> TryRouteAsync(
        DownloadItem item,
        DownloadProfile? profile,
        TerminalInstance terminal,
        string? route,
        IReadOnlyCollection<string> avoidServers,
        RouteAttempt routeAttempt,
        CancellationToken cancellationToken)
    {
        try
        {
            var endpoint = VpnRoutes.Endpoint(_settings.VpnGateways, route);
            var available = await EnsureRouteRunningAsync(route, avoidServers, cancellationToken);
            if (!available.Success)
            {
                SetRouteFailure(item, terminal, route, available.ErrorMessage);
                return false;
            }

            // Another program had the route's port, so it moved while it started
            if (VpnRoutes.Endpoint(_settings.VpnGateways, route) != endpoint)
                AppendRoute(terminal, route, switching: false);

            // The server is known before the check, so a failed check moves the route off this server only
            ShowActiveServer(item, terminal, route);

            // Only the routes this app runs are checked (see CheckRouteHealthAsync); Direct is never checked
            if (route != null && _vpnGatewayManager != null)
            {
                item.ProgressInfo = $"Checking VPN route {route}...";
                var unhealthy = await _vpnGatewayManager.CheckRouteHealthAsync(route, fresh: false, cancellationToken);
                if (unhealthy != null)
                {
                    _logger.LogWarning("Route {Route} failed its check before the download; trying another: {Error}, Url={Url}",
                        route, unhealthy, item.Url);
                    SetRouteFailure(item, terminal, route, unhealthy);
                    return false;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Paused or cancelled while the route started or was checked: nothing was downloaded, nothing failed
            _logger.LogInformation("Download stopped while VPN route {Route} was being prepared: Url={Url}, Status={Status}",
                route ?? VpnRoutes.Direct, item.Url, item.Status);
            if (item.Status == Models.DownloadStatus.Downloading)
            {
                item.Status = Models.DownloadStatus.Cancelled;
                item.ProgressInfo = "Cancelled";
            }

            return false;
        }

        return await DownloadVideoOnceAsync(item, profile, terminal, route, routeAttempt, cancellationToken);
    }

    /// <summary>
    /// Why metadata fetched later (a fallback client, a mirror) is not the requested video: another ID, or a length
    /// further from the requested one than a finished file's may be. Null when nothing conflicts or too little is known.
    /// </summary>
    internal static string? ConflictingIdentity(VideoData expected, VideoData fetched)
    {
        if (!string.IsNullOrWhiteSpace(expected.ID) && !string.IsNullOrWhiteSpace(fetched.ID) &&
            !string.Equals(expected.ID, fetched.ID, StringComparison.Ordinal))
            return $"names another video ({fetched.ID}, not {expected.ID})";
        if (expected.Duration is > 0 && fetched.Duration is > 0 &&
            Math.Abs(expected.Duration.Value - fetched.Duration.Value) > CompletedDownloadVerifier.ToleranceSeconds(expected.Duration.Value))
            return string.Create(CultureInfo.InvariantCulture,
                $"gives another length ({fetched.Duration.Value:0.#} s, not {expected.Duration.Value:0.#} s)");
        return null;
    }

    /// <summary>What one attempt on one route did, for the decision whether another route may take the download over.</summary>
    internal sealed class RouteAttempt
    {
        /// <summary>A download run (yt-dlp or Streamlink) started: until then only the route was prepared and checked.</summary>
        public bool TransferStarted { get; set; }
    }

    /// <summary>
    /// True when a failed run left a finished file that could not be checked (<see cref="DownloadItem.KeepUnprovenFiles"/>):
    /// the download ends on this route. Its error does not move the route to another server, and no other route starts
    /// it again. A route that failed before any transfer (it would not start, failed its check or could not load the
    /// page) wrote nothing, so the next usable route is still tried; nothing of the kept files is deleted there either.
    /// </summary>
    private bool StopsForUnprovenFile(DownloadItem item, TerminalInstance terminal, RouteAttempt routeAttempt)
    {
        if (!item.KeepUnprovenFiles)
            return false;
        if (!routeAttempt.TransferStarted)
        {
            _logger.LogInformation("Route failed before any transfer; the kept unchecked files stay, and the next route is tried: Url={Url}, Route={Route}, ErrorType={ErrorType}",
                item.Url, item.ActiveVpnRoute ?? VpnRoutes.Direct, item.ErrorType);
            return false;
        }

        _logger.LogWarning("Not changing route: a finished file could not be checked and is kept: Url={Url}, Route={Route}, ErrorType={ErrorType}",
            item.Url, item.ActiveVpnRoute ?? VpnRoutes.Direct, item.ErrorType);
        terminal.AppendLine("The finished file could not be checked. It is kept, and the download is not started again on another route.");
        return true;
    }

    /// <summary>The server a failed attempt used, so the next attempt of this download is not put on it again.</summary>
    private static void RememberTriedServer(DownloadItem item, HashSet<string> tried)
    {
        if (item.ErrorType == YtDlpErrorType.VpnRouteUnavailable || ShouldCycleRoute(item.Url, item.ErrorType))
        {
            if (!string.IsNullOrWhiteSpace(item.ActiveVpnServer))
                tried.Add(item.ActiveVpnServer);
        }
    }

    private bool IsPoolConnection(string route) =>
        (_vpnGatewayManager?.GetRoutes() ?? [])
            .Any(candidate => candidate.IsProtonPool && candidate.Name.Equals(route, StringComparison.OrdinalIgnoreCase));

    private bool ServerUntried(string route) =>
        (_vpnGatewayManager?.GetRoutes() ?? [])
            .Any(candidate => candidate.ServerUntried && candidate.Name.Equals(route, StringComparison.OrdinalIgnoreCase));

    private static bool HasStartedRecording(DownloadItem item) => item.IsLiveRecording && item.DownloadedBytes > 0;

    /// <summary>
    /// Every route tried failed. Says so, and why the download does not go direct instead: it was set to use the
    /// VPN, and there is no setting that allows falling back to a direct connection.
    /// </summary>
    private void DescribeNoRouteWorked(DownloadItem item, TerminalInstance terminal, IReadOnlyList<string> failedRoutes)
    {
        var names = failedRoutes.Count == 1
            ? failedRoutes[0]
            : $"{string.Join(", ", failedRoutes.Take(failedRoutes.Count - 1))} and {failedRoutes[^1]}";
        var summary = failedRoutes.Count == 1
            ? $"VPN route {names} failed and no other route is available."
            : $"No VPN route worked: {names} all failed.";
        var direct = "Not falling back to a direct connection: this download is set to go through the VPN. " +
                     "Choose Direct as its route to download without the VPN.";
        var last = item.ErrorMessage;
        item.ErrorMessage = string.IsNullOrWhiteSpace(last) ? $"{summary} {direct}" : $"{summary} {direct}\nLast error: {last}";
        item.ErrorType = YtDlpErrorType.VpnRouteUnavailable;
        item.Status = Models.DownloadStatus.Failed;
        item.ProgressInfo = "Failed";
        terminal.AppendLine($"{summary} {direct}");
        _logger.LogWarning("No VPN route worked: Url={Url}, FailedRoutes={Routes}, DirectFallback={DirectFallback}",
            item.Url, string.Join(", ", failedRoutes), false);
    }

    /// <summary>
    /// Takes one of <paramref name="candidates"/> for this download alone, waiting while all are busy.
    /// Null without a gateway manager (manual gateways only), where connections are not tracked.
    /// </summary>
    private async Task<RouteLease?> LeaseConnectionAsync(DownloadItem item, IReadOnlyList<string> candidates, CancellationToken cancellationToken)
    {
        if (_vpnGatewayManager == null || candidates.Count == 0)
            return null;
        if (_vpnGatewayManager.LeasedRouteCount >= candidates.Count)
            item.ProgressInfo = "Waiting for a free VPN connection...";
        return await _vpnGatewayManager.LeaseRouteAsync(candidates, cancellationToken);
    }

    /// <summary>Shows on the download card which server the route is using right now.</summary>
    private void ShowActiveServer(DownloadItem item, TerminalInstance terminal, string? route)
    {
        var server = string.IsNullOrWhiteSpace(route) || VpnRoutes.IsDirect(route)
            ? null
            : (_vpnGatewayManager?.GetRoutes() ?? [])
                .FirstOrDefault(candidate => candidate.Name.Equals(route, StringComparison.OrdinalIgnoreCase))?.CurrentServer;
        item.ActiveVpnServer = server;
        if (server != null)
            terminal.AppendLine($"VPN server: {server}");
    }

    /// <summary>
    /// The started route for a fetch besides a download (comments, side files, a playlist's list): App default (null)
    /// takes a connection of the VPN pool. Null is direct, and only when there is no pool. Throws when no route starts.
    /// </summary>
    internal async Task<string?> UseRouteAsync(string? choice, CancellationToken cancellationToken)
    {
        string? error = null;
        var routes = SubscriptionService.CheckRoutes(choice, _settings.VpnGateways);
        foreach (var route in routes)
        {
            if (route == null || VpnRoutes.IsDirect(route))
                return route;
            var started = await EnsureRouteRunningAsync(route, cancellationToken);
            if (started.Success)
                return route;
            error = $"VPN route unavailable: '{route}'. {started.ErrorMessage ?? "The gateway could not start."}";
            _logger.LogWarning("Route not started: Route={Route}, Error={Error}", route, started.ErrorMessage ?? "");
        }

        throw new InvalidOperationException(error);
    }

    private async Task<(bool Success, string? ErrorMessage)> EnsureRouteRunningAsync(
        string? route,
        CancellationToken cancellationToken) =>
        await EnsureRouteRunningAsync(route, Array.Empty<string>(), cancellationToken);

    private async Task<(bool Success, string? ErrorMessage)> EnsureRouteRunningAsync(
        string? route,
        IReadOnlyCollection<string> avoidServers,
        CancellationToken cancellationToken)
    {
        if (_vpnGatewayManager == null)
            return (true, null);
        // The first try of a download has nothing to avoid
        return avoidServers.Count == 0
            ? await _vpnGatewayManager.EnsureRouteRunningAsync(route, cancellationToken)
            : await _vpnGatewayManager.EnsureRouteRunningAsync(route, avoidServers, cancellationToken);
    }

    private void AppendRoute(TerminalInstance terminal, string? route, bool switching)
    {
        if (route == null)
        {
            terminal.AppendLine("Route: Direct");
            return;
        }
        var endpoint = VpnRoutes.Endpoint(_settings.VpnGateways, route) ?? "endpoint unavailable";
        terminal.AppendLine($"{(switching ? "Retrying with VPN server" : "VPN server")}: {route} ({endpoint})");
    }

    private static void SetRouteFailure(
        DownloadItem item,
        TerminalInstance terminal,
        string? route,
        string? error)
    {
        var message = $"VPN route unavailable: '{route ?? VpnRoutes.Direct}'. {error ?? "The gateway could not start."}";
        item.Status = Models.DownloadStatus.Failed;
        item.ErrorType = YtDlpErrorType.VpnRouteUnavailable;
        item.ErrorMessage = message;
        item.ProgressInfo = "Failed";
        terminal.AppendLine(message);
    }

    /// <summary>
    /// After a failed attempt on a Proton pool connection, moves that connection to another server.
    /// A YouTube block marks the server blocked for good; a tunnel or network failure only skips it this session.
    /// Other failures (missing video, format errors) keep the server.
    /// </summary>
    private async Task RotateRouteAfterFailureAsync(string? route, DownloadItem item, CancellationToken cancellationToken)
    {
        if (_vpnGatewayManager == null || string.IsNullOrWhiteSpace(route) || VpnRoutes.IsDirect(route) ||
            !ShouldCycleRoute(item.Url, item.ErrorType))
        {
            return;
        }

        // Another download on the same connection may have moved it already: the server it has now did not fail
        var current = (_vpnGatewayManager.GetRoutes() ?? [])
            .FirstOrDefault(candidate => candidate.Name.Equals(route, StringComparison.OrdinalIgnoreCase))?.CurrentServer;
        if (item.ActiveVpnServer != null && current != null &&
            !current.Equals(item.ActiveVpnServer, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation("Route {Route} already moved from {Failed} to {Current}; not moving it again: {Url}",
                route, item.ActiveVpnServer, current, item.Url);
            return;
        }

        var blocked = IsServerBlock(item.Url, item.ErrorType);
        try
        {
            await _vpnGatewayManager.RotateRouteAsync(route, blocked, item.ErrorType.ToString(), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Could not move VPN route {Route} to another server: {Error}", route, ex.Message);
        }
    }

    internal static bool IsServerBlock(string url, YtDlpErrorType errorType) =>
        errorType is YtDlpErrorType.AccessBlocked or YtDlpErrorType.BotDetection or YtDlpErrorType.RateLimited &&
        IsYouTube(url);

    internal static bool ShouldCycleRoute(string url, YtDlpErrorType errorType) => errorType switch
    {
        YtDlpErrorType.VpnRouteUnavailable or YtDlpErrorType.NetworkError => true,
        YtDlpErrorType.AccessBlocked or YtDlpErrorType.BotDetection or YtDlpErrorType.RateLimited
            when IsYouTube(url) => true,
        _ => false
    };

    internal static bool IsYouTube(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Host is "youtu.be" or "youtube.com" || uri.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase));

    internal const string BestFormat = "bestvideo+bestaudio/best";

    internal const string BestAudioFormat = "bestaudio/best";

    /// <summary>What a download that extracts the sound fetches when no format is chosen: the video too when it is kept (-k).</summary>
    internal static string FormatForAudio(OptionSet options) => KeepsVideo(options) ? BestFormat : BestAudioFormat;

    /// <summary>Whether yt-dlp makes an audio file (-x), by a profile's setting or its extra arguments.</summary>
    internal static bool ExtractsAudio(OptionSet options) => options.ExtractAudio ||
        (options.CustomOptions ?? []).SelectMany(o => o.OptionStrings)
            .Any(flag => VpnRouteArguments.Means(flag, "--extract-audio", "--extract-") || VpnRouteArguments.HasShort(flag, 'x'));

    /// <summary>
    /// Translate a quality such as "best" or "1080p" to a yt-dlp format selector. Unknown values mean best.
    /// </summary>
    private static string GetFormatForQuality(string? quality) => DownloadFormats.SelectorFor(quality) ?? BestFormat;

    /// <summary>
    /// The profile chosen when the download was added. A profile deleted since is skipped with a warning, and the
    /// download goes on with the video's, channel's or playlist's profile, or Settings.
    /// </summary>
    private async Task<DownloadProfile?> FindChosenProfileAsync(DownloadItem item)
    {
        if (item.ProfileId is not int profileId)
            return null;
        if (_profileRepository == null)
        {
            _logger.LogWarning("Profile {ProfileId} was chosen for {Url}, but profiles are not available here", profileId, item.Url);
            return null;
        }

        try
        {
            var profile = await _profileRepository.GetByIdAsync(profileId);
            if (profile == null)
            {
                _logger.LogWarning("The profile {ProfileId} chosen for {Url} was deleted; downloading without it", profileId, item.Url);
                return null;
            }

            _logger.LogInformation("Using the profile chosen for the download: ProfileId={ProfileId}, ProfileName={ProfileName}, Url={Url}",
                profile.Id, profile.Name, item.Url);
            return profile;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read profile {ProfileId} for {Url}; downloading without it", profileId, item.Url);
            return null;
        }
    }

    /// <summary>
    /// Apply profile settings to OptionSet
    /// </summary>
    private void ApplyProfileSettings(DownloadProfile profile, OptionSet options)
    {
        if (profile.AudioOnly)
        {
            options.ExtractAudio = true;
            options.AudioFormat = ToAudioFormat(profile.AudioFormat);
            if (TryGetBitrate(profile.AudioQuality, out var kbps))
            {
                options.AddCustomOption("--audio-quality", AudioQuality.For(profile.AudioFormat, kbps, DownloaderChoice.IsFiltered(_settings)));
            }
        }
        else
        {
            // Video format
            if (!string.IsNullOrEmpty(profile.VideoQuality))
            {
                if (profile.VideoQuality == "worst")
                {
                    options.Format = "worstvideo+worstaudio/worst";
                }
                else if (profile.VideoQuality == "best" || DownloadFormats.TryParseQuality(profile.VideoQuality, out _, out _))
                {
                    options.Format = GetFormatForQuality(profile.VideoQuality);
                }
                else
                {
                    options.Format = profile.VideoQuality;
                }
            }
            else
            {
                options.Format = BestFormat;
            }

            // Merge output format
            var container = ToMergeFormat(profile.Format);
            if (container != DownloadMergeFormat.Unspecified)
            {
                options.MergeOutputFormat = container;
            }
            else if (IsOtherMergeContainer(profile.Format))
            {
                // YoutubeDLSharp has no name for these two
                options.AddCustomOption("--merge-output-format", profile.Format!.Trim().ToLowerInvariant());
            }
        }

        // The profile's own format string wins over its quality choice
        var choseFormat = !profile.AudioOnly && !string.IsNullOrEmpty(profile.VideoQuality) && profile.VideoQuality != "best";
        if (!string.IsNullOrWhiteSpace(profile.FormatString))
        {
            var problem = ProfileValidator.ValidateFormatString(profile.FormatString);
            if (problem == null)
            {
                options.Format = profile.FormatString.Trim();
                choseFormat = true;
                _logger.LogInformation("Profile '{ProfileName}' ({ProfileId}) format string: {Format}", profile.Name, profile.Id, options.Format);
            }
            else
            {
                _logger.LogWarning("Profile '{ProfileName}' ({ProfileId}) format string is not used: {Problem}", profile.Name, profile.Id, problem);
            }
        }

        // Embedding subtitles is part of the profile's subtitle choice (GetSubtitleOptionsFromSettings). The
        // profile decides embedding: Settings' embed switches are for downloads without a profile
        if (profile.EmbedThumbnail && !DownloadFormats.CanHoldThumbnail(profile.AudioOnly, profile.Format, profile.AudioFormat))
        {
            // yt-dlp fails the whole download when a file cannot hold a picture
            _logger.LogInformation("Profile '{ProfileName}': the thumbnail is not embedded, {Container} files cannot hold one",
                profile.Name, profile.AudioOnly ? profile.AudioFormat ?? "(best)" : profile.Format ?? "(any)");
        }
        else if (profile.EmbedThumbnail)
        {
            options.EmbedThumbnail = true;
        }

        if (profile.EmbedMetadata)
        {
            options.EmbedMetadata = true;
        }

        ApplyConversions(options, profile, _logger);
        if (ProfileAdvancedOptions.ApplyExtractorArguments(options, profile) is { Count: > 0 } extractorArguments)
            _logger.LogInformation("Profile '{ProfileName}': extractor arguments {Arguments}", profile.Name, YtDlpText.Hide(string.Join(" | ", extractorArguments)));
        ProfileAdvancedOptions.ApplyToDownload(options, profile, flag => HasCustomArgument(profile, flag), _logger);

        // The profile's file names are applied with the channel's and Settings' (ApplyFileNames)

        ApplyCustomArguments(profile, options);
        // As yt-dlp's own choice: the picture is not downloaded only to be thrown away
        if (!choseFormat && ExtractsAudio(options))
            options.Format = FormatForAudio(options);

        // Apply cookie authentication settings
        var cookieOptions = GetCookieOptionsFromSettings();
        if (cookieOptions.Count > 0)
        {
            _logger.LogDebug("Applying cookie authentication: {CookieOptions}", string.Join(" ", cookieOptions));
        }
    }

    /// <summary>
    /// The profile's remux, recode and thumbnail conversion (--remux-video, --recode-video, --convert-thumbnails). A
    /// value that is not allowed (any more) is left out with a warning, and so is one the profile's extra arguments
    /// already set. Remuxing and re-encoding are for videos: an audio-only profile leaves them out.
    /// </summary>
    internal static void ApplyConversions(OptionSet options, DownloadProfile profile, ILoggerService logger)
    {
        void Apply(string flag, string? value, Func<string?, string?> validate)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;
            if (HasCustomArgument(profile, flag))
            {
                logger.LogInformation("Profile '{ProfileName}': {Flag} comes from its extra arguments", profile.Name, flag);
                return;
            }

            if (validate(value) is { } problem)
            {
                logger.LogWarning("Profile '{ProfileName}': {Flag} {Value} is not used: {Problem}", profile.Name, flag, value, problem);
                return;
            }

            options.AddCustomOption(flag, value.Trim().ToLowerInvariant());
            logger.LogInformation("Profile '{ProfileName}': {Flag} {Value}", profile.Name, flag, value.Trim());
        }

        if (!profile.AudioOnly)
        {
            Apply("--remux-video", profile.RemuxVideo, ProfileValidator.ValidateRemuxVideo);
            Apply("--recode-video", profile.RecodeVideo, ProfileValidator.ValidateRecodeVideo);
        }

        Apply("--fixup", profile.FixupPolicy, ProfileValidator.ValidateFixupPolicy);
        if (profile.KeepVideo && !HasCustomArgument(profile, "--no-keep-video"))
        {
            options.AddCustomOption("--keep-video", true);
            logger.LogInformation("Profile '{ProfileName}': the files before merging or converting are kept", profile.Name);
        }

        if (!string.IsNullOrWhiteSpace(profile.PostProcessorArguments))
        {
            if (ProfileValidator.ValidatePostProcessorArguments(profile.PostProcessorArguments) is { } wrong)
            {
                logger.LogWarning("Profile '{ProfileName}': its post-processor arguments are not used: {Problem}", profile.Name, wrong);
            }
            else
            {
                var lines = ProfileValidator.PostProcessorLines(profile.PostProcessorArguments);
                foreach (var line in lines)
                    options.AddCustomOption("--ppa", line);
                logger.LogInformation("Profile '{ProfileName}': post-processor arguments {Arguments}", profile.Name, string.Join(" | ", lines));
            }
        }

        if (!string.IsNullOrWhiteSpace(profile.ConvertThumbnails) && !HasCustomArgument(profile, "--convert-thumbnails"))
        {
            if (ProfileValidator.ValidateConvertThumbnails(profile.ConvertThumbnails) is { } problem)
            {
                logger.LogWarning("Profile '{ProfileName}': thumbnail format {Value} is not used: {Problem}", profile.Name, profile.ConvertThumbnails, problem);
            }
            else
            {
                options.ConvertThumbnails = profile.ConvertThumbnails.Trim().ToLowerInvariant();
                logger.LogInformation("Profile '{ProfileName}': thumbnails converted to {Format}", profile.Name, options.ConvertThumbnails);
            }
        }
    }

    /// <summary>
    /// Fragments of one video downloaded at the same time (-N): the profile's number, else Settings'. 1 adds nothing,
    /// and nor does a profile whose extra arguments set it.
    /// </summary>
    internal static void ApplyConcurrentFragments(OptionSet options, DownloadProfile? profile, DownloadSettings? download, ILoggerService logger)
    {
        if (profile != null && (HasCustomArgument(profile, "-N") || HasCustomArgument(profile, "--concurrent-fragments")))
            return;
        var fragments = profile?.ConcurrentFragments ?? download?.ConcurrentFragments ?? 1;
        if (fragments <= 1)
            return;
        fragments = Math.Min(fragments, DownloadSettings.MaxConcurrentFragments);
        options.ConcurrentFragments = fragments;
        logger.LogDebug("Downloading {Fragments} fragments at the same time ({Source})", fragments,
            profile?.ConcurrentFragments != null ? $"profile '{profile.Name}'" : "Settings");
    }

    /// <summary>
    /// How the file is named: the channel's or playlist's file-name rules, else the profile's, else Settings'.
    /// A template is a file name only: the folder still comes from the channel or playlist (OrganizeOutputPath).
    /// </summary>
    private void ApplyFileNames(OptionSet options, DownloadProfile? profile, FileNameRules? subscriptionFileNames, PlaylistPlace? playlist)
    {
        var (rules, source) = FileNameTemplate.Resolve(subscriptionFileNames, profile?.GetFileNameRules(), _settings.Download?.FileNames);
        var template = FileNameTemplate.Apply(options, rules, DownloadFolder, _logger, playlist);
        _logger.LogInformation("File names from {Source}{Profile}: Template={Template}, {Rules}",
            source, source == FileNameSource.Profile ? $" '{profile!.Name}'" : string.Empty, template, rules);
    }

    /// <summary>
    /// The profile's extra yt-dlp options. Options that would move files or run programs are left out with a
    /// warning (profiles saved before the rules existed may have them).
    /// </summary>
    private void ApplyCustomArguments(DownloadProfile profile, OptionSet options)
    {
        if (string.IsNullOrWhiteSpace(profile.CustomArguments))
            return;

        IReadOnlyList<(string Flag, string? Value)> arguments;
        try
        {
            arguments = ProfileValidator.ParseArguments(profile.CustomArguments);
        }
        catch (FormatException ex)
        {
            _logger.LogWarning("Profile '{ProfileName}' ({ProfileId}) has extra arguments that are not used: {Problem}",
                profile.Name, profile.Id, ex.Message);
            return;
        }

        var applied = new List<string>();
        foreach (var (flag, value) in arguments)
        {
            if (ProfileValidator.IsForbidden(flag, value))
            {
                _logger.LogWarning("Profile '{ProfileName}' ({ProfileId}): {Argument} is not passed to yt-dlp, it cannot be used in a profile",
                    profile.Name, profile.Id, flag);
                continue;
            }

            if (value == null)
                options.AddCustomOption(flag, true);
            else
                options.AddCustomOption(flag, value);
            applied.Add(value == null ? flag : $"{flag} {value}");
        }

        _logger.LogInformation("Profile '{ProfileName}' ({ProfileId}) extra arguments: {Arguments}",
            profile.Name, profile.Id, YtDlpText.Hide(string.Join(" ", applied)));
    }

    private static AudioConversionFormat ToAudioFormat(string? format) => format?.Trim().ToLowerInvariant() switch
    {
        "mp3" => AudioConversionFormat.Mp3,
        "m4a" => AudioConversionFormat.M4a,
        "opus" => AudioConversionFormat.Opus,
        // yt-dlp's "aac" writes a bare stream without a container under the name .m4a; "m4a" is the same AAC in an MP4 file
        "aac" => AudioConversionFormat.M4a,
        "flac" => AudioConversionFormat.Flac,
        "vorbis" => AudioConversionFormat.Vorbis,
        "wav" => AudioConversionFormat.Wav,
        _ => AudioConversionFormat.Best
    };

    private static DownloadMergeFormat ToMergeFormat(string? container) => container?.Trim().ToLowerInvariant() switch
    {
        "mp4" => DownloadMergeFormat.Mp4,
        "mkv" => DownloadMergeFormat.Mkv,
        "webm" => DownloadMergeFormat.Webm,
        "flv" => DownloadMergeFormat.Flv,
        _ => DownloadMergeFormat.Unspecified
    };

    private static bool IsOtherMergeContainer(string? container) => container?.Trim().ToLowerInvariant() is "avi" or "mov";

    /// <summary>"192" or "192k" is a bitrate in kbps; "best" and empty leave the quality to yt-dlp.</summary>
    private static bool TryGetBitrate(string? quality, out int kbps) =>
        int.TryParse(quality?.Trim().TrimEnd('k', 'K'), out kbps) && kbps > 0;

    /// <summary>
    /// A site login applied to a download: the config file holding it (deleted when the download ends), the
    /// password to mask in what yt-dlp prints, or a cookies file.
    /// </summary>
    internal sealed record AppliedLogin(string Domain, string? ConfigFile, string? Secret, string? CookiesFile, string? OtherConfigFile = null)
    {
        /// <summary>Adds the login to other yt-dlp runs of the same download (metadata, dubbed audio).</summary>
        public void ApplyTo(OptionSet options)
        {
            if (ConfigFile != null)
                options.AddCustomOption("--config-locations", ConfigFile);
            if (OtherConfigFile != null)
                options.AddCustomOption("--config-locations", OtherConfigFile);
            if (CookiesFile != null)
            {
                options.Cookies = CookiesFile;
                options.CookiesFromBrowser = null;
            }
        }
    }

    /// <summary>
    /// The mirror a custom download downloads from first, for this download; null when it does not (no custom
    /// download, it does not ask for one, a livestream recording, not a YouTube address, or no usable mirror).
    /// </summary>
    internal string? MirrorFirstUrl(CustomDownload? set, DownloadItem item)
    {
        if (set is not { FromMirror: true } || item.IsLiveRecording)
            return null;

        var mirror = set.MirrorId == null
            ? _mirrorService.GetActiveMirror()
            : _settings.Mirror?.Instances?.FirstOrDefault(m => m.Id == set.MirrorId);
        if (mirror == null)
        {
            _logger.LogWarning("Custom download {Name} downloads from a mirror, but {Mirror} is not set up in Settings → Network; downloading from the video's own address",
                set.Name, set.MirrorId ?? "the active mirror");
            return null;
        }

        var url = _mirrorService.TryGetMirrorUrl(item.Url, mirror);
        return url == null || string.Equals(url, item.Url, StringComparison.Ordinal) ? null : url;
    }

    /// <summary>
    /// The login and cookie options of a download, kept while it goes to a mirror, to put back for YouTube (the
    /// login config files are made again by <see cref="ApplyAuthenticationOptions"/>).
    /// </summary>
    private sealed record AuthOptions(string? Cookies, string? CookiesFromBrowser, string? Username, string? Password)
    {
        public static AuthOptions Take(OptionSet options) =>
            new(options.Cookies, options.CookiesFromBrowser, options.Username, options.Password);

        public void PutBack(OptionSet options)
        {
            options.Cookies = Cookies;
            options.CookiesFromBrowser = CookiesFromBrowser;
            options.Username = Username;
            options.Password = Password;
        }
    }

    private static void StripThirdPartyAuth(OptionSet options)
    {
        options.Cookies = null;
        options.CookiesFromBrowser = null;
        options.Username = null;
        options.Password = null;
        options.ConfigLocations = null;
    }

    /// <summary>Domains whose saved password could not be read; the user is told once per session.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _unreadableLogins = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Adds the site login saved for the URL's domain and the other logins of Settings → Network (a video password, a
    /// two-factor code, Adobe Pass). Passwords and codes go into config files of their own, never on the command line,
    /// and are hidden in what yt-dlp prints.
    /// </summary>
    internal async Task<AppliedLogin?> ApplyAuthenticationOptions(string url, OptionSet options)
    {
        var site = await ApplySiteLoginAsync(url, options);
        var other = DownloadExtras.LoginArguments(_settings.OtherLogins, UnprotectOtherLogin);
        if (other.Count == 0)
            return site;

        var file = LoginConfigFiles.Create(other.Select(a => (a.Option, a.Value)));
        options.AddCustomOption("--config-locations", file);
        var secrets = DownloadExtras.Secrets(other, site?.Secret);
        // Only which options are used, never their values
        _logger.LogInformation("Using other logins: {Options}", string.Join(", ", other.Select(a => a.Option)));
        return site == null
            ? new AppliedLogin(string.Empty, null, secrets, null, file)
            : site with { Secret = secrets, OtherConfigFile = file };
    }

    /// <summary>Reads a password or code of Settings → Network → Other logins; null when it can't be read here.</summary>
    private string? UnprotectOtherLogin(string stored)
    {
        if (_credentialService == null)
        {
            _logger.LogWarning("Other logins are not used: there is no secret store");
            return null;
        }

        try
        {
            return _credentialService.DecryptPassword(stored);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("A password or code of Settings → Network → Other logins cannot be read on this computer ({ErrorType}); it is left out",
                ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// Adds the site login saved for the URL's domain, if any. A password goes into a config file of its own,
    /// never on the command line; a cookies file wins over the browser-cookies setting for this site only.
    /// </summary>
    private async Task<AppliedLogin?> ApplySiteLoginAsync(string url, OptionSet options)
    {
        if (_credentialService == null || string.IsNullOrEmpty(url))
        {
            return null;
        }

        string? domain = null;
        try
        {
            domain = _credentialService.ExtractDomain(url);
            if (string.IsNullOrEmpty(domain))
            {
                return null;
            }

            var credential = await _credentialService.GetCredentialForDomainAsync(domain);
            if (credential == null)
            {
                _logger.LogDebug("No login saved for {Domain}", domain);
                return null;
            }

            if (credential.UseCookies)
            {
                if (string.IsNullOrEmpty(credential.CookiesFilePath) || !File.Exists(credential.CookiesFilePath))
                {
                    _logger.LogWarning("Cookies file of the login for {Domain} not found: {CookiesFilePath}. Downloading without it",
                        domain, credential.CookiesFilePath ?? "");
                    return null;
                }

                var cookies = new AppliedLogin(domain, null, null, credential.CookiesFilePath);
                cookies.ApplyTo(options);
                _logger.LogInformation("Using login for {Domain}: cookies file {CookiesFilePath}", domain, credential.CookiesFilePath);
                return cookies;
            }

            string password;
            try
            {
                password = _credentialService.DecryptPassword(credential.EncryptedPassword);
            }
            catch (Secrets.SecretUnavailableException)
            {
                _logger.LogWarning("The saved password for {Domain} cannot be read on this computer; downloading without the login", domain);
                if (_unreadableLogins.TryAdd(domain, 0))
                    ShowNotice(Loc.F("Saved.ReEnterThePasswordFor", domain),
                        "The saved password cannot be read on this computer or by this user. Enter it again in Settings → Network → Site logins.");
                return null;
            }

            var login = new AppliedLogin(domain, LoginConfigFiles.Create(credential.Username, password), password, null);
            login.ApplyTo(options);
            _logger.LogInformation("Using login for {Domain} (user {Username})", domain, credential.Username);
            return login;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Could not apply the login for {Domain}: {ErrorType}", domain ?? url, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// Languages of dubbed audio tracks. YouTube marks the original track's format note "original"; every
    /// other audio language is a dub. Without an original track the video has a single language: no dubs.
    /// </summary>
    internal static IReadOnlyList<string> FindDubLanguages(IEnumerable<FormatData>? formats)
    {
        var audio = (formats ?? [])
            .Where(format => !string.IsNullOrWhiteSpace(format.Language) &&
                             string.Equals(format.VideoCodec, "none", StringComparison.OrdinalIgnoreCase) &&
                             !string.Equals(format.AudioCodec, "none", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var original = audio.FirstOrDefault(format =>
            format.FormatNote?.Contains("original", StringComparison.OrdinalIgnoreCase) == true)?.Language;
        if (original == null)
            return [];
        return audio
            .Select(format => format.Language!)
            .Where(language => !string.Equals(language, original, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Saves each dubbed audio track as Title.lang.ext next to the video. Uses the same route, cookies and
    /// client settings as the main download. A failed dub never fails the video itself.
    /// </summary>
    private async Task DownloadDubsAsync(
        string url,
        VideoData? videoData,
        OptionSet mainOptions,
        string? videoPath,
        string? route,
        TerminalInstance terminal,
        CancellationToken cancellationToken,
        AppliedLogin? login = null)
    {
        var languages = FindDubLanguages(videoData?.Formats);
        if (languages.Count == 0 || string.IsNullOrWhiteSpace(videoPath))
            return;

        var folder = Path.GetDirectoryName(videoPath)!;
        var stem = Path.GetFileNameWithoutExtension(videoPath);
        _logger.LogInformation("Downloading {Count} dubbed audio tracks: URL={Url}, Languages={Languages}",
            languages.Count, url, string.Join(",", languages));
        terminal.AppendLine($"Dubbed audio tracks: {string.Join(", ", languages)}");
        foreach (var language in languages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var options = BuildDubOptions(mainOptions, language, Path.Combine(folder, $"{stem}.{language}.%(ext)s"), route);
            ApplyJavaScriptRuntime(options);
            login?.ApplyTo(options);
            var result = await _ytdl.RunVideoDownloadAsync(url, ct: cancellationToken, overrideOptions: options);
            if (result.Success)
            {
                _logger.LogInformation("Saved dubbed audio: Language={Language}, Path={Path}", language, result.Data);
                terminal.AppendLine($"Saved {language} audio");
            }
            else
            {
                var error = LoginConfigFiles.Redact(string.Join(" ", result.ErrorOutput ?? []), login?.Secret);
                _logger.LogWarning("Could not save dubbed audio: Language={Language}, URL={Url}, Error={Error}", language, url, error);
                terminal.AppendLine($"Could not save {language} audio: {error}");
            }
        }
    }

    /// <summary>
    /// Whether a failed run failed in FFmpeg's merge of video and audio and is worth one more try: yt-dlp says
    /// "Conversion failed!" after a "[Merger] Merging formats into" line, and the merge was not yet into MKV
    /// (the fallback) or it used part files left by an earlier download (which are downloaded again).
    /// </summary>
    internal static bool IsMergeFailure(IEnumerable<string>? errorOutput, string? mergedInto, bool reusedParts = false) =>
        !string.IsNullOrEmpty(mergedInto) &&
        (reusedParts || !string.Equals(Path.GetExtension(mergedInto), ".mkv", StringComparison.OrdinalIgnoreCase)) &&
        (errorOutput ?? []).Any(line => line.Contains("Conversion failed", StringComparison.OrdinalIgnoreCase));

    /// <summary>No progress through a VPN route for this long moves the download to another route.</summary>
    internal TimeSpan StallLimit { get; set; } = RouteStallWatchdog.DefaultStallLimit;

    /// <summary>Replaces Settings → Downloads → "Stalled after" (minutes) in unit tests.</summary>
    internal TimeSpan? StalledAfterOverride { get; set; }

    /// <summary>The first words of the error line of a run stopped because it stalled.</summary>
    internal const string StalledErrorPrefix = "ERROR: Download stalled:";

    /// <summary>
    /// How long a run may receive nothing before it is stopped and restarted, or null when it is not watched: the
    /// switch in Settings → Downloads is off, it records a livestream, or an external downloader prints a progress
    /// yt-dlp does not pass on. yt-dlp's own waits before the download (Settings → Downloads) are added to it.
    /// </summary>
    private TimeSpan? StalledAfter(DownloadItem item, ExternalDownloader? external, OptionSet options)
    {
        var pacing = _settings.Pacing;
        if (pacing == null || !pacing.RestartStalledDownloads || item.IsLiveRecording || external != null)
            return null;
        var limit = StalledAfterOverride ?? TimeSpan.FromMinutes(Math.Clamp(pacing.StallMinutes, DownloadPacing.MinStallMinutes, DownloadPacing.MaxStallMinutes));
        var waits = (options.MaxSleepInterval ?? options.SleepInterval ?? 0) + 10 * (options.SleepRequests ?? 0);
        return limit + TimeSpan.FromSeconds(Math.Max(0, waits));
    }

    /// <summary>"No progress for 5 minutes."</summary>
    internal static string DescribeStall(TimeSpan quiet) => quiet.TotalSeconds >= 120
        ? $"No progress for {(int)Math.Round(quiet.TotalMinutes)} minutes."
        : $"No progress for {(int)Math.Round(quiet.TotalSeconds)} seconds.";

    internal static bool IsStalledRun(RunResult<string> run) =>
        !run.Success && run.ErrorOutput is { Length: > 0 } lines && lines[^1].StartsWith(StalledErrorPrefix, StringComparison.Ordinal);

    /// <summary>The error a download gets when it stalled after its last restart, or when its files must not be touched.</summary>
    internal static string StalledFailureMessage(RunResult<string> run, int restarts, bool keepsUnprovenFiles)
    {
        var reason = run.ErrorOutput?[^1][StalledErrorPrefix.Length..].Trim() ?? string.Empty;
        var after = keepsUnprovenFiles
            ? "It was not restarted because a file it finished could not be checked."
            : restarts == 0
                ? "Restarting stalled downloads is set to no restarts."
                : restarts == 1 ? "It stalled again after 1 restart." : $"It stalled again after {restarts} restarts.";
        return $"{StalledErrorPrefix} {reason} {after} Its part file is kept; retry the download to continue it.";
    }

    /// <summary>No progress through a VPN route for this long checks the route.</summary>
    internal TimeSpan StallCheckAfter { get; set; } = RouteStallWatchdog.DefaultCheckAfter;

    /// <summary>How often a download through a VPN route is checked for progress.</summary>
    internal TimeSpan StallCheckInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>The longest a metadata fetch through a VPN route may take before the route counts as failed.</summary>
    internal TimeSpan RoutedFetchLimit { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How many times longer a fetch may take that reads the comments too (in Tartube 5 minutes rather than 1).</summary>
    private const int CommentsFetchFactor = 5;

    /// <summary>
    /// Fetches the video's details. Through a VPN route the fetch has a time limit, so a dead route fails in
    /// minutes rather than after yt-dlp's own retries.
    /// </summary>
    private async Task<RunResult<VideoData>?> FetchMetadataAsync(string url, OptionSet fetchOptions, string? route, CancellationToken cancellationToken,
        bool withComments = false)
    {
        if (route == null || VpnRoutes.IsDirect(route))
            return await _ytdl.RunVideoDataFetchAsync(url, overrideOptions: fetchOptions, ct: cancellationToken);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var longest = withComments ? RoutedFetchLimit * CommentsFetchFactor : RoutedFetchLimit;
        limit.CancelAfter(longest);
        try
        {
            return await _ytdl.RunVideoDataFetchAsync(url, overrideOptions: fetchOptions, ct: limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var reason = $"No answer through VPN route {route} within {(int)longest.TotalSeconds} seconds while loading the video page.";
            _logger.LogWarning("Event: {Event}, Route={Route}, Url={Url}, Reason={Reason}", LogEvents.VpnRouteStalled, route, url, reason);
            return new RunResult<VideoData>(false, [$"ERROR: VPN route unavailable: {reason}"], null!);
        }
    }

    /// <summary>Turns off subtitles, thumbnail, description and comments for a second try without them.</summary>
    internal static void DropSideFiles(OptionSet options)
    {
        options.WriteSubs = false;
        options.WriteAutoSubs = false;
        options.EmbedSubs = false;
        options.WriteThumbnail = false;
        options.EmbedThumbnail = false;
        options.WriteDescription = false;
        options.DeleteCustomOption("--write-comments");
        // Last on the command line, so they win over a profile's own arguments
        options.AddCustomOption("--no-write-subs", true);
        options.AddCustomOption("--no-write-auto-subs", true);
        options.AddCustomOption("--no-write-thumbnail", true);
        options.AddCustomOption("--no-write-description", true);
    }

    /// <summary>
    /// The warnings to show beside a download: a plain line for each missing companion file ("subtitles for 'en'
    /// couldn't be downloaded (HTTP 429)"), then what yt-dlp printed. Empty when there is nothing to say.
    /// </summary>
    internal static string DescribeWarnings(IEnumerable<string> sideFileNotes, IEnumerable<string>? printed)
    {
        var lines = YtDlpDiagnostics.Clean(printed);
        var notes = sideFileNotes.Concat(YtDlpDiagnostics.DescribeSideFileProblems(lines)).Distinct().ToList();
        var parts = new List<string>();
        if (notes.Count > 0)
            parts.Add($"Completed with warnings: {string.Join("; ", notes)}");
        parts.AddRange(lines.Take(MaxWarningLines));
        if (lines.Count > MaxWarningLines)
            parts.Add($"... and {lines.Count - MaxWarningLines} more lines");
        return string.Join("\n", parts);
    }

    private const int MaxWarningLines = 40;

    /// <summary>
    /// The warnings kept on a video after a download: only those the user would miss (a missing subtitle or
    /// thumbnail, an error yt-dlp printed), with login details hidden. Null when there are none.
    /// </summary>
    internal static string? NotableWarnings(IReadOnlyCollection<string> sideFileNotes, IEnumerable<string>? printed, string? secret)
    {
        var lines = printed?.ToList();
        var notable = sideFileNotes.Count > 0 || YtDlpDiagnostics.DescribeSideFileProblems(lines).Count > 0 ||
                      YtDlpDiagnostics.FatalErrors(lines).Count > 0;
        return notable ? LoginConfigFiles.Redact(DescribeWarnings(sideFileNotes, lines), secret) : null;
    }

    /// <summary>
    /// Bytes in the unfinished files a later attempt resumes. Each look has a time limit, and a drive that stopped
    /// answering during this attempt is not looked at again: its files are not counted.
    /// </summary>
    private async Task<long> KeptBytesAsync(DownloadOutput output, BoundedFileSystem files)
    {
        long total = 0;
        foreach (var file in output.UnfinishedCandidates())
        {
            if (files.IsDead(file))
            {
                _logger.LogDebug("Not measuring a kept part on a drive that did not answer: {Path}", file);
                continue;
            }

            if (await files.GetFileAsync(file, CancellationToken.None) is { } info)
                total += info.Length;
        }

        return total;
    }

    private static readonly Regex FormatPartPattern = new(@"\.f[0-9A-Za-z_-]+\.[0-9A-Za-z]+$", RegexOptions.Compiled);

    /// <summary>Whether a path is one of yt-dlp's per-format parts ("Talk.f401.mp4"), which it merges and deletes.</summary>
    internal static bool IsFormatPart(string path) => FormatPartPattern.IsMatch(Path.GetFileName(path));

    /// <summary>
    /// Options for one dubbed audio track: best audio in that language, no companion files. On a VPN route it keeps to the
    /// formats yt-dlp downloads itself, as the video does.
    /// </summary>
    internal static OptionSet BuildDubOptions(OptionSet mainOptions, string language, string outputTemplate, string? route = null)
    {
        var format = $"ba[language={language}]";
        var options = new OptionSet
        {
            Format = route == null ? format : VpnRouteArguments.Filtered(format, route),
            Output = outputTemplate,
            // A proxy in the profile's extra arguments counts for the video, so for its tracks too
            Proxy = FFmpegProxy.Of(mainOptions),
            IgnoreConfig = mainOptions.IgnoreConfig,
            CookiesFromBrowser = mainOptions.CookiesFromBrowser,
            Cookies = mainOptions.Cookies,
            Downloader = mainOptions.Downloader
        };
        ExtractorArguments.Restore(options, ExtractorArguments.Read(mainOptions));
        if (route != null)
            VpnRoutes.KeepFFmpegOffTheNetwork(options);
        else
            FFmpegProxy.KeepTo(options);
        options.AddCustomOption("--encoding", "utf-8");
        options.AddCustomOption("--no-playlist", true);
        options.AddCustomOption("--no-quiet", true);
        return options;
    }

    /// <summary>All languages with auto-generated subtitles: asks for the ones made and spoken, not for every translation.</summary>
    private void NameSubtitleLanguages(OptionSet options, VideoData? video)
    {
        if (OriginalSubtitles.Apply(options, video) is { } languages)
            _logger.LogInformation("Subtitles of all languages without YouTube's machine translations: {Languages}, Auto={Auto}",
                languages, options.WriteAutoSubs);
    }

    /// <summary>
    /// Turns subtitle arguments (as built from settings or a profile) into yt-dlp options.
    /// </summary>
    internal static void ApplySubtitleArgs(OptionSet options, IReadOnlyList<string> args)
    {
        for (var index = 0; index < args.Count; index++)
        {
            var value = index + 1 < args.Count ? args[index + 1] : null;
            switch (args[index])
            {
                case "--write-subs":
                    options.WriteSubs = true;
                    break;
                case "--write-auto-subs":
                    options.WriteAutoSubs = true;
                    break;
                case "--embed-subs":
                    options.EmbedSubs = true;
                    break;
                case "--sub-langs" when value != null:
                    options.SubLangs = value;
                    index++;
                    break;
                case "--sub-format" when value != null:
                    options.SubFormat = value;
                    index++;
                    break;
                case "--convert-subs" when value != null:
                    options.ConvertSubs = value;
                    index++;
                    break;
            }
        }
    }

    /// <summary>
    /// The subtitle arguments: the profile's own when it has a choice (its languages, or none), otherwise
    /// Settings → Subtitles.
    /// </summary>
    private List<string> GetSubtitleOptionsFromSettings(DownloadProfile? profile)
    {
        if (profile?.BuildSubtitleOptions() is { } fromProfile)
        {
            _logger.LogDebug("Subtitles from profile {ProfileName} ({Mode}): {SubtitleOptions}",
                profile.Name, profile.SubtitleMode, fromProfile.Count == 0 ? "none" : string.Join(" ", fromProfile));
            return fromProfile;
        }

        var fromSettings = _settings.Subtitle?.ToYtDlpOptions() ?? [];
        _logger.LogDebug("Subtitles from Settings: {SubtitleOptions}", fromSettings.Count == 0 ? "none" : string.Join(" ", fromSettings));
        return fromSettings;
    }

    /// <summary>
    /// Get bandwidth limiting options from settings
    /// </summary>
    private List<string> GetBandwidthOptionsFromSettings()
    {
        if (_settings.Bandwidth == null)
        {
            return new List<string>();
        }

        return _settings.Bandwidth.ToYtDlpOptions(DateTime.Now, Math.Max(1, _settings.MaxConcurrentDownloads));
    }

    /// <summary>How many downloads may run at once now: the usual number, or that of the timed limits in their hours.</summary>
    private static int DownloadsAtOnceNow(AppSettings settings)
    {
        var usual = Math.Max(1, settings.MaxConcurrentDownloads);
        return Math.Max(1, settings.Bandwidth?.MaxDownloadsAt(usual, DateTime.Now) ?? usual);
    }

    /// <summary>
    /// The speed limit, proxy, timeouts, retries and IP choice of Settings → Network. A VPN route chosen for the
    /// download replaces the proxy and the limits later. The proxy list is applied per download
    /// (<see cref="ApplyListProxy"/>). Options a profile's extra arguments set are not added again.
    /// </summary>
    private void ApplyNetworkSettings(OptionSet options, bool limitSpeed, DownloadProfile? profile = null)
    {
        var bandwidthOptions = limitSpeed ? GetBandwidthOptionsFromSettings() : [];
        if (bandwidthOptions.Count == 2)
        {
            options.AddCustomOption(bandwidthOptions[0], bandwidthOptions[1]);
            _logger.LogDebug("Applying bandwidth limiting: {BandwidthOptions}", string.Join(" ", bandwidthOptions));
        }

        ApplyProxyFromSettings(options);

        // Reading a video's details does not take the profile's extra arguments, so nothing gives way to them there
        var extraArguments = limitSpeed ? profile?.CustomArguments : null;
        var network = NetworkArguments.Apply(options, NetworkArguments.ForProfile(_settings.Network, profile), extraArguments);
        if (network.Count > 0)
            _logger.LogDebug("Applying network options from Settings and the profile: {NetworkOptions}", string.Join(" ", network));

        var waits = PacingArguments.Apply(options, _settings.Pacing, extraArguments);
        if (waits.Count > 0)
            _logger.LogDebug("Applying yt-dlp waits from Settings: {Waits}", string.Join(" ", waits));
    }

    // In list mode each download takes its own proxy (ApplyListProxy); the one proxy is not used
    private void ApplyProxyFromSettings(OptionSet options) => SettingsProxy.ApplySingle(options, _settings, _logger);

    /// <summary>
    /// Get cookie authentication options from settings
    /// </summary>
    private List<string> GetCookieOptionsFromSettings()
    {
        if (_settings.Download == null)
        {
            return new List<string>();
        }

        // Validate cookie settings before using them
        if (!_settings.Download.Validate())
        {
            _logger.LogWarning("Cookie settings are invalid and will not be applied: Browser={Browser}",
                _settings.Download.CookiesFromBrowser);
            return new List<string>();
        }

        var options = _settings.Download.ToYtDlpOptions();

        if (options.Count > 0)
        {
            _logger.LogInformation("Cookie authentication configured for downloads: {CookieDescription}",
                _settings.Download.GetDescription());
        }

        return options;
    }

    /// <summary>
    /// Remember the file that the next attempt continues, or remove what is left when nothing is to be kept.
    /// </summary>
    /// <param name="video">The library entry.</param>
    /// <param name="output">What the runs printed.</param>
    /// <param name="keepAll">Keep every unfinished file whatever the setting (a finished file could not be checked).</param>
    /// <param name="files">This attempt's file access: each look has a time limit, and a drive that stopped answering is skipped.</param>
    private async Task TrackUnfinishedFilesAsync(Video video, DownloadOutput output, bool keepAll, BoundedFileSystem files)
    {
        var present = new List<string>();
        foreach (var file in output.UnfinishedCandidates())
        {
            if (files.IsDead(file))
            {
                _logger.LogInformation("Not looking at an unfinished file on a drive that did not answer; it is left as it is: {Path}", file);
                continue;
            }

            if (await files.FileExistsAsync(file, CancellationToken.None))
                present.Add(file);
        }

        if (!_settings.KeepPartialDownloads && !keepAll)
        {
            foreach (var file in present)
            {
                CleanupPartialFile(file, "KeepPartialDownloads is false");
            }
        }

        video.PartialFilePath = present.LastOrDefault() ?? video.PartialFilePath;
    }

    /// <summary>True when two paths name the same file (case ignored, as on Windows and macOS drives).</summary>
    private static bool SamePath(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
            return false;
        try
        {
            return string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// Clean up partial download file
    /// </summary>
    /// <param name="partialFilePath">Path to the partial file</param>
    /// <param name="reason">Reason for cleanup (for logging)</param>
    private void CleanupPartialFile(string partialFilePath, string reason)
    {
        if (string.IsNullOrEmpty(partialFilePath))
        {
            return;
        }

        try
        {
            if (File.Exists(partialFilePath))
            {
                File.Delete(partialFilePath);
                if (WholeVideoForParts.FolderOf(partialFilePath) is { } wholeFolder)
                    WholeVideoForParts.Delete(wholeFolder);
                _logger.LogInformation("Partial file deleted: FilePath={PartialFilePath}, Reason={Reason}",
                    partialFilePath, reason);
            }
            else
            {
                _logger.LogDebug("Partial file already deleted or does not exist: FilePath={PartialFilePath}",
                    partialFilePath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to delete partial file: FilePath={PartialFilePath}, Reason={Reason}, Error={Error}",
                partialFilePath, reason, ex.Message);
        }
    }

    /// <summary>
    /// Parse yt-dlp error output to determine the type of error
    /// </summary>
    /// <param name="errorOutput">Error output from yt-dlp</param>
    /// <returns>The classified error type</returns>
    public static YtDlpErrorType ParseYtDlpError(string[]? errorOutput, string? url = null)
    {
        var lines = YtDlpDiagnostics.Clean(errorOutput);
        if (lines.Count == 0)
        {
            return YtDlpErrorType.Unknown;
        }

        // Warnings can contain the same words as errors, and yt-dlp prints them for requests it retried and
        // recovered from. Only the fatal ERROR line decides: the last one, and a companion file (subtitles,
        // thumbnail) failing only when nothing else failed. An earlier ERROR (a SOCKS timeout yt-dlp got past)
        // never overrides the one that ended the run (a private video, a sign-in, a geo-block).
        // With no ERROR line, only what is not a warning counts.
        var fatal = YtDlpDiagnostics.FatalLine(lines);
        var combined = (fatal ?? string.Join(" ", YtDlpDiagnostics.NonWarnings(lines))).ToLowerInvariant();

        if (combined.StartsWith("download stalled:", StringComparison.Ordinal) ||
            combined.StartsWith("error: download stalled:", StringComparison.Ordinal))
            return YtDlpErrorType.Stalled;

        if (combined.StartsWith("vpn route unavailable:", StringComparison.Ordinal) ||
            combined.StartsWith("error: vpn route unavailable:", StringComparison.Ordinal))
            return YtDlpErrorType.VpnRouteUnavailable;

        // An option this yt-dlp does not know yet, e.g. SponsorBlock's on a very old one
        if (combined.Contains("no such option"))
            return YtDlpErrorType.OutdatedYtDlp;

        // The disk filled up while downloading (Linux/macOS "No space left on device", Windows "not enough space on the disk")
        if (combined.Contains("no space left on device") || combined.Contains("not enough space on the disk") ||
            combined.Contains("not enough free space on"))
            return YtDlpErrorType.InsufficientDiskSpace;

        // The SOCKS gateway (a VPN route) failed, not the site: Socks5Error "Host unreachable", "General SOCKS
        // server failure", or a SocksHTTPSConnectionPool read or connect timeout. Another route may work.
        if (YtDlpDiagnostics.IsProxyFailure(combined))
            return YtDlpErrorType.VpnRouteUnavailable;

        // Bot detection / sign-in required
        if ((combined.Contains("sign in") && combined.Contains("bot")) ||
            combined.Contains("confirm you're not a bot") ||
            combined.Contains("sign_in_to_confirm"))
        {
            return YtDlpErrorType.BotDetection;
        }

        // Rate limiting
        if (combined.Contains("http error 429") ||
            combined.Contains("too many requests") ||
            combined.Contains("rate limit") ||
            combined.Contains("ratelimit"))
        {
            return YtDlpErrorType.RateLimited;
        }

        // Authentication required
        if (combined.Contains("private video") ||
            combined.Contains("sign in to confirm your age") ||
            combined.Contains("age-restricted") ||
            combined.Contains("login required") ||
            combined.Contains("please sign in") ||
            combined.Contains("video is private") ||
            combined.Contains("logged-in") ||
            combined.Contains("to provide account credentials") ||
            combined.Contains("members-only"))
        {
            return YtDlpErrorType.AuthRequired;
        }

        // Geographic blocking
        if (combined.Contains("not available in your country") ||
            combined.Contains("geo") && combined.Contains("block") ||
            combined.Contains("uploader has not made this video available in"))
        {
            return YtDlpErrorType.GeoBlocked;
        }

        if (combined.Contains("channel does not exist") || combined.Contains("channel not found") ||
            combined.Contains("channel is no longer available") || combined.Contains("channel is unavailable") ||
            combined.Contains("channel has been removed") || combined.Contains("channel was deleted") ||
            combined.Contains("channel has been deleted") || combined.Contains("channel has been terminated") ||
            combined.Contains("account associated with this video has been terminated"))
        {
            return YtDlpErrorType.ChannelUnavailable;
        }

        if (combined.Contains("playlist does not exist") || combined.Contains("playlist not found") ||
            combined.Contains("playlist is unavailable") || combined.Contains("playlist has been removed") ||
            combined.Contains("playlist has been deleted"))
        {
            return YtDlpErrorType.PlaylistUnavailable;
        }

        if (combined.Contains("http error 403") || combined.Contains("http error 401") ||
            combined.Contains("access denied") || combined.Contains("forbidden") ||
            combined.Contains("ip address has been blocked") || combined.Contains("ip address has been banned") ||
            combined.Contains("ip has been blocked") || combined.Contains("ip has been banned"))
        {
            return YtDlpErrorType.AccessBlocked;
        }

        // A media server's HTTP 404 does not establish that the video was deleted.
        // YouTube words it several ways: "Video unavailable", "This video is unavailable", "This video isn't
        // available anymore", "This content isn't available", "This video is not available"
        if (combined.Contains("video unavailable") ||
            combined.Contains("video is unavailable") ||
            combined.Contains("video isn't available") || combined.Contains("video isn’t available") ||
            combined.Contains("video is not available") ||
            combined.Contains("content isn't available") || combined.Contains("content isn’t available") ||
            combined.Contains("content is not available") ||
            combined.Contains("video has been removed") ||
            combined.Contains("video is no longer available") ||
            combined.Contains("video has been deleted"))
        {
            return YtDlpErrorType.VideoUnavailable;
        }

        // Network errors
        if (combined.Contains("connection") ||
            combined.Contains("timed out") ||
            combined.Contains("timeout") ||
            combined.Contains("network") ||
            combined.Contains("socket") ||
            combined.Contains("ssl") ||
            combined.Contains("certificate") ||
            combined.Contains("name resolution") || combined.Contains("resolve host") ||
            combined.Contains("getaddrinfo") || combined.Contains("remote end closed"))
        {
            return YtDlpErrorType.NetworkError;
        }

        // Format unavailable
        if (combined.Contains("requested format is not available") ||
            combined.Contains("format not available") ||
            combined.Contains("no suitable format"))
        {
            return YtDlpErrorType.FormatUnavailable;
        }

        // Extractor errors
        if (combined.Contains("unsupported url") ||
            combined.Contains("no video formats found") ||
            combined.Contains("unable to extract") ||
            combined.Contains("extractor error"))
        {
            return YtDlpErrorType.ExtractorError;
        }

        if (combined.Contains("conversion failed") || combined.Contains("postprocessing:"))
        {
            return YtDlpErrorType.ConversionFailed;
        }

        if ((url != null && IsYouTube(url) || combined.Contains("[youtube")) &&
            (combined.Contains("unable to download") || combined.Contains("http error") ||
             combined.Contains("youtube said") || combined.Contains("no data")))
        {
            return YtDlpErrorType.YouTubeError;
        }

        return YtDlpErrorType.Unknown;
    }

    /// <summary>
    /// Determines if an error type is retryable
    /// </summary>
    /// <param name="errorType">The error type</param>
    /// <returns>True if the error is potentially retryable</returns>
    public static bool IsRetryableError(YtDlpErrorType errorType)
    {
        return errorType switch
        {
            YtDlpErrorType.NetworkError => true,     // Network issues often resolve themselves
            YtDlpErrorType.RateLimited => true,      // Wait and retry
            YtDlpErrorType.YouTubeError => true,
            YtDlpErrorType.Unknown => true,          // Unknown errors might be transient
            YtDlpErrorType.BotDetection => false,    // Needs authentication, not retry
            YtDlpErrorType.AuthRequired => false,    // Needs credentials
            YtDlpErrorType.GeoBlocked => false,      // Needs VPN/proxy
            YtDlpErrorType.VideoUnavailable => false, // Video is gone
            YtDlpErrorType.FormatUnavailable => false, // Format issue won't change
            YtDlpErrorType.ExtractorError => false,  // URL not supported
            YtDlpErrorType.ConversionFailed => false, // The same files fail the same way
            YtDlpErrorType.OutdatedYtDlp => false,   // Needs an update first
            YtDlpErrorType.InsufficientDiskSpace => false, // Needs free space; the queue pauses
            YtDlpErrorType.Stalled => false,         // Already restarted as often as Settings allow
            _ => false
        };
    }

    /// <summary>
    /// Check if yt-dlp is available
    /// </summary>
    public async Task<bool> CheckYtDlpAvailableAsync()
    {
        SyncRunnerSettings();
        var stopwatch = Stopwatch.StartNew();
        _logger.LogDebug("CheckYtDlpAvailableAsync started: YtDlpPath={YtDlpPath}", _ytdl.YoutubeDLPath);

        try
        {
            // Just try to fetch version, don't update
            var result = await _ytdl.RunVideoDataFetchAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ");

            stopwatch.Stop();
            var isAvailable = result != null;

            if (isAvailable)
            {
                _logger.LogInformation("yt-dlp is available: YtDlpPath={YtDlpPath}, CheckDuration={Duration}ms",
                    _ytdl.YoutubeDLPath, stopwatch.ElapsedMilliseconds);
            }
            else
            {
                _logger.LogWarning("yt-dlp check returned null result: YtDlpPath={YtDlpPath}, CheckDuration={Duration}ms",
                    _ytdl.YoutubeDLPath, stopwatch.ElapsedMilliseconds);
            }

            return isAvailable;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "yt-dlp is NOT available: YtDlpPath={YtDlpPath}, CheckDuration={Duration}ms, ErrorType={ErrorType}, Message={Message}",
                _ytdl.YoutubeDLPath, stopwatch.ElapsedMilliseconds, ex.GetType().Name, ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Computes an informative initial terminal tab title before metadata is fetched.
    /// </summary>
    internal static string GetInitialTerminalTitle(DownloadItem item)
    {
        if (!DownloadItem.IsPlaceholderTitle(item.Title))
        {
            return item.Title;
        }

        if (!string.IsNullOrWhiteSpace(item.Url) && Uri.TryCreate(item.Url, UriKind.Absolute, out var uri))
        {
            var query = uri.Query;
            var vIndex = query.IndexOf("v=", StringComparison.OrdinalIgnoreCase);
            if (vIndex >= 0)
            {
                var id = query[(vIndex + 2)..];
                var amp = id.IndexOf('&');
                if (amp >= 0) id = id[..amp];
                if (!string.IsNullOrWhiteSpace(id))
                    return $"{uri.Host}/{id}";
            }

            var path = uri.AbsolutePath.Trim('/');
            return string.IsNullOrEmpty(path) ? uri.Host : $"{uri.Host}/{path}";
        }

        return string.IsNullOrWhiteSpace(item.Url) ? "Download" : item.Url;
    }

    /// <summary>
    /// Sanitizes a string to be used as a valid folder name.
    /// Removes or replaces characters that are invalid for file system paths.
    /// </summary>
    /// <param name="name">The string to sanitize</param>
    /// <returns>A sanitized string safe for use as a folder name</returns>
    /// <summary>
    /// Where a download is saved. A channel's own folder wins (for Tartube imports, the folder Tartube used),
    /// then a playlist's folder, then a subfolder named after the channel inside the app's download folder.
    /// A profile's template only names the file: the folder is always decided here.
    /// </summary>
    /// <summary>
    /// Makes yt-dlp append the final file path to <paramref name="file"/> in UTF-8 once the file is in place.
    /// The template sits in the flag text: YoutubeDLSharp passes one value per flag, and --print-to-file
    /// needs two arguments.
    /// </summary>
    internal static void AddFinalPathOutput(OptionSet options, string file) =>
        options.AddCustomOption(FinalPathOption, file);

    /// <summary>
    /// The format the library shows for a finished download: the extension of the file yt-dlp saved, which a remux,
    /// re-encode or audio extraction makes differ from the one it reported before the download; else the reported one.
    /// </summary>
    internal static string? FormatOfSavedFile(string? savedPath, string? reportedExtension)
    {
        var extension = string.IsNullOrWhiteSpace(savedPath) ? string.Empty : Path.GetExtension(savedPath).TrimStart('.');
        return extension.Length > 0 ? extension.ToLowerInvariant() : reportedExtension;
    }

    /// <summary>
    /// Has yt-dlp keep the unfinished files in the folder set for them (--paths temp:) and move the finished ones to the
    /// video's folder. --paths only works with a template without a full path, so what --paths can take of it goes in
    /// --paths home: (<see cref="FileTypeNames.SplitForPaths"/>). Returns what
    /// puts the options back, or null when no folder is set or <paramref name="youtubeDl"/>, as youtube-dl has no --paths.
    /// </summary>
    internal static Action? UseTemporaryFolder(OptionSet options, FileNameRules fileNames, bool youtubeDl = false)
    {
        var output = options.Output;
        if (youtubeDl || Path.GetDirectoryName(output) is not { Length: > 0 } folder ||
            FileTypeNames.TemporaryPath(fileNames, folder) is not { } temporary)
            return null;
        var (home, rest) = FileTypeNames.SplitForPaths(folder);
        // A "~" that starts an output is the user's home folder
        options.Output = Path.Combine(rest.StartsWith('~') ? "." : string.Empty, rest, Path.GetFileName(output)!);
        options.AddCustomOption("--paths", "home:" + FileTypeNames.EscapeForPaths(home));
        options.AddCustomOption("--paths", "temp:" + FileTypeNames.EscapeForPaths(temporary));
        return () =>
        {
            options.DeleteCustomOption("--paths");
            options.Output = output;
        };
    }

    /// <summary>The yt-dlp option that writes the final file's path into a file.</summary>
    internal const string FinalPathOption = "--print-to-file after_move:filepath";

    /// <summary>
    /// Reads and deletes the final-path file. Returns the last path written, or null.
    /// </summary>
    internal static string? ReadFinalPath(string file, ILoggerService? logger = null)
    {
        try
        {
            if (!File.Exists(file))
                return null;
            var lines = File.ReadAllLines(file, System.Text.Encoding.UTF8);
            return lines.Select(line => line.Trim()).LastOrDefault(line => line.Length > 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Each run has its own record file, so one that stays behind is never read again
                logger?.LogDebug("Could not delete the final-path record {File}: {Error}", file, ex.Message);
            }
        }
    }

    /// <summary>
    /// True when the checked file is still there with the size and time it had when it was checked. The look runs off
    /// the caller's thread and gives up after a few seconds (a drive that does not answer means no).
    /// </summary>
    private static async Task<bool> StillSameFileAsync(CompletionCheck check, BoundedFileSystem files, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(check.FilePath) || check.SizeBytes == null || check.LastWriteUtc == null)
            return false;
        var info = await files.GetFileAsync(check.FilePath, cancellationToken);
        return info != null && info.Length == check.SizeBytes && info.LastWriteTimeUtc == check.LastWriteUtc;
    }

    internal static string OrganizeOutputPath(
        string currentOutput,
        string appDownloadFolder,
        string? channelName,
        string? channelFolder,
        string? playlistFolder)
    {
        var fileName = Path.GetFileName(currentOutput);
        var ownFolder = !string.IsNullOrWhiteSpace(channelFolder) ? channelFolder
            : !string.IsNullOrWhiteSpace(playlistFolder) ? playlistFolder
            : null;
        if (ownFolder != null)
            return Path.Combine(ownFolder, fileName);
        if (string.IsNullOrWhiteSpace(channelName))
            return currentOutput;

        var baseFolder = Path.GetDirectoryName(currentOutput);
        return Path.Combine(string.IsNullOrEmpty(baseFolder) ? appDownloadFolder : baseFolder,
            SanitizeFolderName(channelName), fileName);
    }

    internal static string SanitizeFolderName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Unknown";

        // Get invalid characters for file/folder names across Windows, Linux, and macOS
        var invalidChars = Path.GetInvalidFileNameChars();
        ReadOnlySpan<char> crossPlatformInvalid = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

        // Replace invalid characters with underscore
        var sanitized = new System.Text.StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (Array.IndexOf(invalidChars, c) >= 0 || crossPlatformInvalid.IndexOf(c) >= 0)
                sanitized.Append('_');
            else
                sanitized.Append(c);
        }

        // Trim leading/trailing whitespace and dots (Windows doesn't like trailing dots)
        var result = sanitized.ToString().Trim().TrimEnd('.');

        // Ensure we don't return empty string
        if (string.IsNullOrWhiteSpace(result))
            return "Unknown";

        // Limit length to reasonable folder name size (255 is typical max)
        if (result.Length > 200)
            result = result.Substring(0, 200);

        return result;
    }

    internal static readonly HashSet<string> MediaFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".webm", ".m4v", ".mov", ".avi", ".flv",
        ".mp3", ".m4a", ".opus", ".ogg", ".wav", ".flac", ".aac"
    };

    private static readonly string[] ThumbnailSidecarExtensions = [".webp", ".jpg", ".jpeg", ".png"];

    /// <summary>
    /// Verifies that the completed output file reported by yt-dlp exists on disk.
    /// If missing (e.g., Windows codepage mangling of Unicode filenames), attempts recovery
    /// from captured yt-dlp output lines and the target output directory.
    /// </summary>
    private string ResolveCompletedFilePath(
        string reportedPath,
        string? targetOutputTemplate,
        OutputCaptureProgress outputCapture,
        DateTime downloadStartUtc)
    {
        if (!string.IsNullOrWhiteSpace(reportedPath) && File.Exists(reportedPath))
        {
            return reportedPath;
        }

        // 1. Check captured destination/merger paths from yt-dlp stdout (most recent first)
        var capturedPaths = outputCapture.GetCapturedPaths();
        for (var i = capturedPaths.Count - 1; i >= 0; i--)
        {
            var candidate = capturedPaths[i];
            if (!string.IsNullOrWhiteSpace(candidate) &&
                !candidate.EndsWith(".part", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(candidate))
            {
                _logger.LogInformation(
                    "Recovered completed download path from yt-dlp output: ReportedPath={ReportedPath}, RecoveredPath={RecoveredPath}",
                    reportedPath, candidate);
                return candidate;
            }
        }

        // 2. Fallback: scan the target output directory for the freshly written media file
        var searchDirectory = ResolveTargetDirectory(reportedPath, targetOutputTemplate);
        if (!string.IsNullOrEmpty(searchDirectory) && Directory.Exists(searchDirectory))
        {
            try
            {
                var cutoffUtc = downloadStartUtc.AddSeconds(-5);
                var reportedExt = TryGetSafeExtension(reportedPath);
                var recentMediaFiles = Directory.EnumerateFiles(searchDirectory, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(path =>
                    {
                        var ext = Path.GetExtension(path);
                        return !string.IsNullOrEmpty(ext) &&
                               !path.EndsWith(".part", StringComparison.OrdinalIgnoreCase) &&
                               MediaFileExtensions.Contains(ext);
                    })
                    .Select(path => new FileInfo(path))
                    // yt-dlp sets the modified time to the upload date, so a fresh file is found by creation time
                    .Where(fi => fi.Exists && (fi.CreationTimeUtc >= cutoffUtc || fi.LastWriteTimeUtc >= cutoffUtc))
                    .OrderByDescending(fi => !string.IsNullOrEmpty(reportedExt) &&
                        string.Equals(fi.Extension, reportedExt, StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(fi => fi.CreationTimeUtc > fi.LastWriteTimeUtc ? fi.CreationTimeUtc : fi.LastWriteTimeUtc)
                    .ToList();

                if (recentMediaFiles.Count > 0)
                {
                    var recovered = recentMediaFiles[0].FullName;
                    _logger.LogInformation(
                        "Recovered completed download path on disk: ReportedPath={ReportedPath}, RecoveredPath={RecoveredPath}",
                        reportedPath, recovered);
                    return recovered;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Failed while scanning for completed download file in {SearchDirectory}: {Error}",
                    searchDirectory, ex.Message);
            }
        }

        _logger.LogWarning(
            "Completed download output file not found on disk: ReportedPath={ReportedPath}, SearchDirectory={SearchDirectory}",
            reportedPath, searchDirectory ?? "(unknown)");
        return reportedPath;
    }

    private string? ResolveTargetDirectory(string? reportedPath, string? targetOutputTemplate)
    {
        if (!string.IsNullOrWhiteSpace(reportedPath))
        {
            var reportedDir = Path.GetDirectoryName(reportedPath);
            if (!string.IsNullOrEmpty(reportedDir) && Directory.Exists(reportedDir))
            {
                return reportedDir;
            }
        }

        if (!string.IsNullOrWhiteSpace(targetOutputTemplate))
        {
            var templateDir = Path.GetDirectoryName(targetOutputTemplate);
            if (!string.IsNullOrEmpty(templateDir) &&
                !templateDir.Contains("%(", StringComparison.Ordinal) &&
                Directory.Exists(templateDir))
            {
                return templateDir;
            }
        }

        return Directory.Exists(DownloadFolder) ? DownloadFolder : null;
    }

    private static string? TryGetSafeExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetExtension(path);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Discovers thumbnail (.webp/.jpg/.jpeg/.png) and metadata (.info.json) sidecar files next to the downloaded video,
    /// and records those yt-dlp reported (<paramref name="reported"/>) under a name or in a folder of their own.
    /// </summary>
    private void DiscoverSidecarFiles(Video videoEntity, string outputPath, IReadOnlyList<string> reported)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(outputPath))
            {
                var directory = Path.GetDirectoryName(outputPath);
                var baseName = Path.GetFileNameWithoutExtension(outputPath);

                if (!string.IsNullOrEmpty(directory) && !string.IsNullOrEmpty(baseName) && Directory.Exists(directory))
                {
                    foreach (var ext in ThumbnailSidecarExtensions)
                    {
                        var thumbnailCandidate = Path.Combine(directory, baseName + ext);
                        if (File.Exists(thumbnailCandidate))
                        {
                            videoEntity.ThumbnailFilePath = thumbnailCandidate;
                            break;
                        }
                    }

                    var infoJsonCandidate = Path.Combine(directory, baseName + ".info.json");
                    if (File.Exists(infoJsonCandidate))
                    {
                        videoEntity.InfoJsonPath = infoJsonCandidate;
                    }

                    // Subtitles (and a thumbnail in .thumbs) written beside it, so the library keeps track of them
                    Data.MisplacedVideoMover.RecordCompanions(videoEntity, Data.MisplacedVideoMover.CompanionFiles(outputPath));
                    Data.SeparateFiles.Record(videoEntity, outputPath, reported);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to discover sidecar files for {OutputPath}: {Error}", outputPath, ex.Message);
        }

        _logger.LogInformation(
            "Resolved download artifacts: VideoId={VideoId}, FilePath={FilePath}, ThumbnailFilePath={ThumbnailFilePath}, InfoJsonPath={InfoJsonPath}",
            videoEntity.Id,
            videoEntity.FilePath ?? "(none)",
            videoEntity.ThumbnailFilePath ?? "(none)",
            videoEntity.InfoJsonPath ?? "(none)");
    }

    /// <summary>
    /// Moves the thumbnail, description, video details and subtitles into their sub-folders, or deletes them, as
    /// the profile or Settings → Downloads say (Tartube's "move to sub-folder" and "keep" options). Done after everything that
    /// reads them during the download (embedding, dubbed tracks).
    /// </summary>
    private void ArrangeCompanionFiles(Video videoEntity, string outputPath, DownloadProfile? profile, TerminalInstance terminal)
    {
        if (string.IsNullOrWhiteSpace(outputPath) || CompanionFilePlacer.AllNextToVideo(_settings.Download, profile))
            return;
        try
        {
            var placed = CompanionFilePlacer.Arrange(videoEntity, outputPath, Data.MisplacedVideoMover.CompanionFiles(videoEntity),
                _settings.Download, _logger, profile);
            foreach (var file in placed)
            {
                terminal.AppendLine(file.To == null
                    ? $"Deleted {Path.GetFileName(file.From)} (delete after the download)"
                    : $"Moved {Path.GetFileName(file.From)} to {Path.GetFileName(Path.GetDirectoryName(file.To))}");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not arrange the files saved with {OutputPath}: {Error}", outputPath, ex.Message);
        }
    }

    /// <summary>The comments the download saved in its .info.json, when Settings keep them in the database (DL27).</summary>
    private async Task<IReadOnlyList<VideoComment>> ReadCommentsToStoreAsync(DownloadItem item, Video video, CancellationToken cancellationToken)
    {
        if (item.SkipLibrary || _settings.Download?.StoreComments != true || VideoComments.FindInfoFile(video) is not { } path)
            return [];
        var bytes = await VideoComments.ReadInfoFileAsync(path, cancellationToken);
        return bytes == null ? [] : VideoComments.Read(bytes) ?? [];
    }

    /// <summary>Keeps the comments in the database. A failure is logged: the download itself succeeded.</summary>
    private async Task StoreCommentsAsync(int videoId, IReadOnlyList<VideoComment> comments)
    {
        try
        {
            await _videoRepository.SaveCommentsAsync(videoId, comments);
            _logger.LogInformation("Comments kept in the database: VideoId={VideoId}, Count={Count}", videoId, comments.Count);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not keep the comments of video {VideoId} in the database: {Error}", videoId, ex.Message);
        }
    }

    private sealed class OutputCaptureProgress : IProgress<string>
    {
        private static readonly Regex MergerPattern =
            new(@"^\[(?:Merger|ffmpeg)\] Merging formats into ""(?<path>.+)""$", RegexOptions.Compiled);
        private static readonly Regex DestinationPattern =
            new(@"^\[(?:download|ExtractAudio|VideoRemuxer|VideoConvertor|MoveFiles|ffmpeg)\] (?:Converting video from \S+ to \S+, )?Destination: (?<path>.+)$", RegexOptions.Compiled);
        private static readonly Regex AlreadyDownloadedPattern =
            new(@"^\[download\] (?<path>.+?) has already been downloaded(?: and merged)?$", RegexOptions.Compiled);

        private readonly IProgress<string> _inner;
        private readonly object _lock = new();
        private readonly List<string> _capturedPaths = new();
        private readonly List<string> _reusedParts = new();

        public OutputCaptureProgress(IProgress<string> inner) => _inner = inner;

        public void Report(string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                string? captured = null;
                var mergerMatch = MergerPattern.Match(value);
                if (mergerMatch.Success)
                {
                    captured = mergerMatch.Groups["path"].Value.Trim();
                    MergedInto = captured;
                }
                else
                {
                    var destMatch = DestinationPattern.Match(value);
                    if (destMatch.Success)
                    {
                        captured = destMatch.Groups["path"].Value.Trim();
                    }
                    else
                    {
                        var alreadyMatch = AlreadyDownloadedPattern.Match(value);
                        if (alreadyMatch.Success)
                        {
                            captured = alreadyMatch.Groups["path"].Value.Trim();
                            if (IsFormatPart(captured))
                            {
                                lock (_lock)
                                {
                                    _reusedParts.Add(captured);
                                }
                            }
                            else if (!GetCapturedPaths().Contains(captured))
                            {
                                ReusedFinishedFile = true;
                            }
                        }
                    }
                }

                if (!string.IsNullOrEmpty(captured))
                {
                    lock (_lock)
                    {
                        _capturedPaths.Add(captured);
                    }
                }
            }

            _inner.Report(value);
        }

        /// <summary>The file the last "[Merger] Merging formats into" line named, or null.</summary>
        public string? MergedInto { get; private set; }

        /// <summary>yt-dlp found a finished file that none of this attempt's runs made, and did not download it.</summary>
        public bool ReusedFinishedFile { get; private set; }

        /// <summary>Part files yt-dlp reused from an earlier download instead of downloading them.</summary>
        public IReadOnlyList<string> GetReusedParts()
        {
            lock (_lock)
            {
                return _reusedParts.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        public IReadOnlyList<string> GetCapturedPaths()
        {
            lock (_lock)
            {
                return _capturedPaths.ToList();
            }
        }
    }
}
