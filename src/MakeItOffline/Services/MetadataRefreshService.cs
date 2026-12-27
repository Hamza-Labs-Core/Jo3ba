using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What a metadata refresh did.</summary>
public sealed record MetadataRefreshResult(int Refreshed, int Unavailable, int Failed, IReadOnlyList<string> Lines)
{
    /// <summary>"Refreshed 48, 2 no longer available".</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string> { Loc.F("Library.RefreshedN", Refreshed) };
            if (Unavailable > 0) parts.Add(Loc.F("Library.NNoLongerAvailable", Unavailable));
            if (Failed > 0) parts.Add(Loc.F("Library.NFailed", Failed));
            return string.Join(", ", parts);
        }
    }

    /// <summary>The summary and what happened to each video, for the result panel.</summary>
    public string Details => string.Join(Environment.NewLine, Lines.Prepend(Summary));
}

/// <summary>What reading the metadata from the files on disk did.</summary>
public sealed record MetadataReloadResult(int Reloaded, int NotReloaded, IReadOnlyList<string> Lines)
{
    /// <summary>"Reloaded 48, 2 not reloaded".</summary>
    public string Summary => NotReloaded > 0 ? $"Reloaded {Reloaded}, {NotReloaded} not reloaded" : $"Reloaded {Reloaded}";

    /// <summary>The summary and what happened to each video, for the result panel.</summary>
    public string Details => string.Join(Environment.NewLine, Lines.Prepend(Summary));
}

/// <summary>
/// Refreshes the title, description, counts and thumbnail of videos without downloading them again, from the site or
/// from the files saved with them.
/// </summary>
public interface IMetadataRefreshService
{
    /// <summary>
    /// Refreshes the videos one after another, as one operation in the Queue's operations list named after
    /// <paramref name="title"/>. Downloaded videos get new side files next to their file; the file itself is never
    /// renamed, moved or downloaded again.
    /// </summary>
    Task<MetadataRefreshResult> RefreshAsync(IReadOnlyList<int> videoIds, string title, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the videos' details from their .info.json files again, and the size and length from the video files
    /// (Tartube's "Reload metadata"). Nothing is fetched and no file is changed, so it works offline and for a video that
    /// is gone from the site. A video without an info file is left as it is.
    /// </summary>
    Task<MetadataReloadResult> ReloadFromFilesAsync(IReadOnlyList<int> videoIds, string title, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fills in what the library does not know about one video, for its details window: from its .info.json and the file
    /// itself, and from the site when that is not enough. Nothing known is replaced and no file is written.
    /// </summary>
    Task<MissingDetailsResult> FillMissingAsync(int videoId, CancellationToken cancellationToken = default);
}

/// <summary>The video after its missing details were filled in (null when nothing changed), and why the site could not be asked.</summary>
public sealed record MissingDetailsResult(Video? Video, string? Problem = null);

public sealed partial class MetadataRefreshService : IMetadataRefreshService
{
    private readonly IVideoRepository _videos;
    private readonly ISubscriptionService _subscriptions;
    private readonly AppSettings _settings;
    private readonly IYtDlpRunner _runner;
    private readonly Action<OptionSet> _siteAccess;
    private readonly Func<string?, CancellationToken, Task<string?>> _useRoute;
    private readonly ProxyRotator _proxies;
    private readonly HttpClient _http;
    private readonly Func<string, IOperationLog> _operationLog;
    private readonly Func<string, string, Task<bool>> _saveThumbnail;
    private readonly Func<DateTime> _now;
    private readonly Func<string, CancellationToken, Task<TimeSpan?>> _probeDuration;
    private readonly ILoggerService _logger;

    public MetadataRefreshService(IVideoRepository videos, ISubscriptionService subscriptions, DownloadService downloads, AppSettings settings)
        : this(videos, subscriptions, settings, null, downloads.ApplySiteAccessOptions, null, null, null, useRoute: downloads.UseRouteAsync, proxies: downloads.ProxyRotator)
    {
    }

    internal MetadataRefreshService(
        IVideoRepository videos,
        ISubscriptionService subscriptions,
        AppSettings settings,
        IYtDlpRunner? runner,
        Action<OptionSet>? siteAccess,
        Func<string, IOperationLog>? operationLog,
        Func<string, string, Task<bool>>? saveThumbnail,
        Func<DateTime>? now,
        Func<string, CancellationToken, Task<TimeSpan?>>? probeDuration = null,
        Func<string?, CancellationToken, Task<string?>>? useRoute = null,
        ProxyRotator? proxies = null,
        Func<string, CancellationToken, Task<(int Width, int Height)?>>? probePicture = null)
    {
        _probePicture = probePicture ?? (async (path, token) =>
            await new FfmpegSplitMediaTool().ProbeAsync(path, settings.FFmpegPath, token) is { Width: > 0, Height: > 0 } streams
                ? (streams.Width.Value, streams.Height.Value)
                : null);
        _proxies = proxies ?? new ProxyRotator();
        _videos = videos;
        _subscriptions = subscriptions;
        _settings = settings;
        _http = new HttpClient(new SettingsProxyHandler(() => _settings, () => _proxies)) { Timeout = TimeSpan.FromSeconds(30) };
        _runner = runner ?? new YoutubeDlRunner(settings);
        _siteAccess = siteAccess ?? (_ => { });
        _useRoute = useRoute ?? ((choice, _) => Task.FromResult(SubscriptionService.CheckRoutes(choice, _settings.VpnGateways)[0]));
        _operationLog = operationLog ?? QueueOperationLog.Start;
        _saveThumbnail = saveThumbnail ?? DownloadThumbnailAsync;
        _now = now ?? (() => DateTime.Now);
        _probeDuration = probeDuration ??
            ((path, token) => new FfmpegHoverPreviewFrameExtractor().ProbeDurationAsync(path, settings.FFmpegPath, token));
        _logger = LoggerService.ForContext<MetadataRefreshService>();
    }

    public async Task<MetadataRefreshResult> RefreshAsync(IReadOnlyList<int> videoIds, string title, CancellationToken cancellationToken = default)
    {
        using var activity = new LibraryActivity();
        _logger.LogInformation("Metadata refresh started: {Title}, Videos={Count}", title, videoIds.Count);
        var log = _operationLog(Loc.F("Operation.RefreshMetadata", title));
        var lines = new List<string>();
        int refreshed = 0, unavailable = 0, failed = 0;

        void Line(string text)
        {
            lines.Add(text);
            log.Line(text);
        }

        try
        {
            for (var index = 0; index < videoIds.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (index > 0 && _settings.DelayBetweenDownloadsMs > 0)
                    await Task.Delay(_settings.DelayBetweenDownloadsMs, cancellationToken);

                var video = await _videos.GetByIdAsync(videoIds[index]);
                if (video == null)
                {
                    failed++;
                    Line(Loc.F("Library.NotInTheLibraryAnyMore", index + 1, videoIds.Count, videoIds[index]));
                    continue;
                }

                var outcome = await RefreshOneAsync(video, cancellationToken);
                switch (outcome.Kind)
                {
                    case Outcome.Refreshed: refreshed++; break;
                    case Outcome.Unavailable: unavailable++; break;
                    default: failed++; break;
                }

                Line($"[{index + 1}/{videoIds.Count}] {outcome.Text}");
                log.Progress(index + 1, videoIds.Count);
            }
        }
        catch (OperationCanceledException)
        {
            var cancelled = new MetadataRefreshResult(refreshed, unavailable, failed, lines);
            log.Finish(false, Loc.F("Library.RefreshCancelledWith", cancelled.Summary));
            _logger.LogInformation("Metadata refresh cancelled: {Title}, {Summary}", title, cancelled.Summary);
            throw;
        }

        var result = new MetadataRefreshResult(refreshed, unavailable, failed, lines);
        log.Finish(failed == 0, result.Summary);
        _logger.LogInformation("Metadata refresh finished: {Title}, {Summary}", title, result.Summary);
        return result;
    }

    public async Task<MetadataReloadResult> ReloadFromFilesAsync(IReadOnlyList<int> videoIds, string title, CancellationToken cancellationToken = default)
    {
        using var activity = new LibraryActivity();
        _logger.LogInformation("Metadata reload from files started: {Title}, Videos={Count}", title, videoIds.Count);
        var log = _operationLog(Loc.F("Operation.ReloadMetadata", title));
        var lines = new List<string>();
        var reloaded = 0;
        try
        {
            for (var index = 0; index < videoIds.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool done;
                string text;
                try
                {
                    (done, text) = await ReloadOneAsync(videoIds[index], cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One video must not keep the others from being reloaded
                    _logger.LogError(ex, "Metadata not reloaded: VideoId={VideoId}", videoIds[index]);
                    (done, text) = (false, $"Not reloaded, {ex.Message}: video {videoIds[index]}");
                }

                if (done)
                    reloaded++;
                lines.Add($"[{index + 1}/{videoIds.Count}] {text}");
                log.Line(lines[^1]);
                log.Progress(index + 1, videoIds.Count);
            }
        }
        catch (OperationCanceledException)
        {
            var cancelled = new MetadataReloadResult(reloaded, lines.Count - reloaded, lines);
            log.Finish(false, $"Cancelled. {cancelled.Summary}");
            _logger.LogInformation("Metadata reload from files cancelled: {Title}, {Summary}", title, cancelled.Summary);
            throw;
        }

        var result = new MetadataReloadResult(reloaded, lines.Count - reloaded, lines);
        log.Finish(true, result.Summary);
        _logger.LogInformation("Metadata reload from files finished: {Title}, {Summary}", title, result.Summary);
        return result;
    }

    private async Task<(bool Reloaded, string Text)> ReloadOneAsync(int videoId, CancellationToken cancellationToken)
    {
        var video = await _videos.GetByIdAsync(videoId);
        if (video == null)
            return (false, $"Not in the library any more: {videoId}");

        var path = VideoComments.FindInfoFile(video) ??
            (string.IsNullOrEmpty(video.FilePath) ? null : CompanionFilePlacer.FindInfoJson(video.FilePath));
        var bytes = path == null ? null : await VideoComments.ReadInfoFileAsync(path, cancellationToken);
        var update = bytes == null ? null : ReadInfoFile(bytes);
        if (update == null)
        {
            _logger.LogInformation("Metadata not reloaded: VideoId={VideoId}, InfoFile={InfoFile}", video.Id, path ?? "(none)");
            return (false, path == null ? $"Not reloaded, no .info.json file: {video.Title}" : $"Not reloaded, could not read {path}: {video.Title}");
        }

        if (!IsAbout(video, bytes!))
        {
            _logger.LogWarning("Metadata not reloaded, the info file is of another video: VideoId={VideoId}, Url={Url}, InfoFile={InfoFile}", video.Id, video.Url, path!);
            return (false, $"Not reloaded, {path} is of another video: {video.Title}");
        }

        long? size = null;
        TimeSpan? duration = null;
        if (!string.IsNullOrEmpty(video.FilePath) && new FileInfo(video.FilePath) is { Exists: true } file)
        {
            size = file.Length;
            duration = await _probeDuration(video.FilePath, cancellationToken);
        }

        await _videos.UpdateMetadataAsync(video.Id, update with
        {
            FileSizeBytes = size,
            Duration = duration ?? update.Duration,
            CompanionFiles = [path!]
        });
        if (_settings.Download?.StoreComments == true && VideoComments.Read(bytes) is { Count: > 0 } comments)
            await _videos.SaveCommentsAsync(video.Id, comments, cancellationToken);
        _logger.LogInformation("Metadata reloaded: VideoId={VideoId}, InfoFile={InfoFile}, Size={Size}, Duration={Duration}",
            video.Id, path!, (object?)size ?? "(no file)", (object?)duration ?? "(not measured)");
        return (true, update.Title is { Length: > 0 } title && title != video.Title ? $"Reloaded: {video.Title} → {title}" : $"Reloaded: {video.Title}");
    }

    /// <summary>
    /// Whether the info file can be this video's: files that were moved or renamed can lie next to another one. Only an
    /// address, or the site's ID where the video's address holds it, tells; a video without an address may take any.
    /// </summary>
    internal static bool IsAbout(Video video, byte[] json)
    {
        if (!SubscriptionUrls.IsWebAddress(video.Url))
            return true;

        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        string? Text(string name) => document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? VideoComments.Text(value) : null;
        var keys = new[] { Text("webpage_url"), Text("original_url") }.Where(SubscriptionUrls.IsWebAddress).Select(url => SubscriptionEntries.KeyOf(url!)).ToList();
        if (Text("id") is { Length: > 0 } id && (keys.Count > 0 || DuplicateDetectionService.ExtractId(video.Url) != null))
            keys.Add(id);
        return keys.Count == 0 || keys.Contains(SubscriptionEntries.KeyOf(video.Url), StringComparer.Ordinal);
    }

    /// <summary>What an .info.json says about its video; null when it is not one.</summary>
    internal static VideoMetadataUpdate? ReadInfoFile(byte[] json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var info = document.RootElement;
            if (info.ValueKind != JsonValueKind.Object)
                return null;

            string? Text(string name) => info.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? VideoComments.Text(value) : null;
            double? Number(string name) => info.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

            return new VideoMetadataUpdate
            {
                Title = Text("title"),
                Description = Text("description"),
                Uploader = Text("uploader") ?? Text("channel"),
                UploadDate = VideoComments.ReadUploadDate(json),
                Duration = Number("duration") is { } seconds and > 0 && seconds < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(seconds) : null,
                ViewCount = (long?)Number("view_count"),
                LikeCount = (long?)Number("like_count"),
                AgeLimit = (int?)Number("age_limit")
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>What a fetch of the video's details changes in the library.</summary>
    /// <param name="direct">Whether the picture's address may be opened without a VPN route.</param>
    internal static VideoMetadataUpdate UpdateFrom(VideoData data, bool direct) => new()
    {
        Title = data.Title,
        Description = data.Description,
        Uploader = data.Uploader,
        UploadDate = data.UploadDate,
        Duration = data.Duration is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
        ViewCount = data.ViewCount,
        LikeCount = data.LikeCount,
        AgeLimit = data.AgeLimit,
        ExpectedFileSizeBytes = ExpectedFileSize.Of(data),
        ThumbnailUrl = direct ? data.Thumbnail : null
    };

    private enum Outcome { Refreshed, Unavailable, Failed }

    private async Task<(Outcome Kind, string Text)> RefreshOneAsync(Video video, CancellationToken cancellationToken)
    {
        var route = video.Channel?.VpnRoute;
        _logger.LogInformation("Refreshing metadata: VideoId={VideoId}, Url={Url}, Route={Route}, File={File}",
            video.Id, video.Url, route ?? "(app default)", video.FilePath ?? "(none)");

        if (string.IsNullOrWhiteSpace(video.Url))
        {
            // A file a scan added: the site cannot be asked about it
            _logger.LogInformation("Metadata not refreshed, the video has no address: VideoId={VideoId}", video.Id);
            return (Outcome.Failed, $"Failed: {video.Title}: it has no address");
        }

        // Through the channel's route, like its checks: also tells whether the video is still on the site
        // As in Tartube, a check reads comments only for a video that has none yet
        var withComments = CommentThreads.WantedByChecks(_settings) && !await _videos.AreCommentsReadAsync(video.Id);
        var fetched = withComments
            ? await _subscriptions.FetchVideoWithCommentsAsync(video.Url, route)
            : await _subscriptions.FetchVideoAsync(video.Url, route);
        if (!fetched.Success || fetched.Data == null)
        {
            var errorType = DownloadService.ParseYtDlpError(fetched.ErrorOutput, video.Url);
            if (errorType is YtDlpErrorType.VideoUnavailable or YtDlpErrorType.AuthRequired)
            {
                // The file and its status stay: it is all that is left of the video
                var note = FormattableString.Invariant($"No longer available on the site (checked {_now():yyyy-MM-dd})");
                await _videos.UpdateMetadataAsync(video.Id, new VideoMetadataUpdate { Note = note });
                _logger.LogWarning("Video no longer available: VideoId={VideoId}, Url={Url}, ErrorType={ErrorType}", video.Id, video.Url, errorType);
                return (Outcome.Unavailable, Loc.F("Library.NoLongerAvailableTitle", video.Title));
            }

            var error = string.Join(" ", YtDlpOutput.GetErrors(fetched.ErrorOutput)).Trim();
            _logger.LogWarning("Metadata refresh failed: VideoId={VideoId}, Url={Url}, Error={Error}", video.Id, video.Url, error);
            return (Outcome.Failed, Loc.F("Library.RefreshFailedTitle", video.Title, error));
        }

        var data = fetched.Data;
        // App default uses the VPN pool: a picture is then not fetched, or shown from the web. Else _http uses the Settings proxy
        var direct = route == null && !VpnRoutes.UsesVpn(route, _settings.VpnGateways);
        var companions = new List<string>();
        string? thumbnailFile = null;
        var hasFile = !string.IsNullOrEmpty(video.FilePath) && File.Exists(video.FilePath);
        if (hasFile)
        {
            var written = await WriteSideFilesAsync(video, route, cancellationToken);
            if (written == null)
                return (Outcome.Failed, Loc.F("Library.FailedToWriteTheSideFiles", video.Title));
            companions.AddRange(written);
        }
        else if (!string.IsNullOrEmpty(video.ThumbnailFilePath) && !string.IsNullOrEmpty(data.Thumbnail) && direct)
        {
            // The thumbnail the library keeps for a video that was never downloaded
            if (await _saveThumbnail(data.Thumbnail, video.ThumbnailFilePath))
                thumbnailFile = video.ThumbnailFilePath;
        }

        var wasUnavailable = video.ErrorMessage?.StartsWith("No longer available", StringComparison.Ordinal) == true;
        await _videos.UpdateMetadataAsync(video.Id, UpdateFrom(data, direct) with
        {
            ThumbnailFilePath = thumbnailFile,
            CompanionFiles = companions,
            Note = wasUnavailable ? string.Empty : null
        });
        if (withComments)
            await _videos.SaveCommentsAsync(video.Id, VideoComments.FromFetched(data.Comments), cancellationToken);

        var renamed = !string.Equals(data.Title, video.Title, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(data.Title);
        _logger.LogInformation("Metadata refreshed: VideoId={VideoId}, Title={Title}, TitleChanged={Changed}, SideFiles={SideFiles}",
            video.Id, data.Title ?? video.Title, renamed, companions.Count);
        return (Outcome.Refreshed, renamed
            ? Loc.F("Library.RefreshedRenamed", video.Title, data.Title)
            : Loc.F("Library.RefreshedTitle", data.Title ?? video.Title));
    }

    /// <summary>
    /// Writes the info file, thumbnail and description under the video's own name, replacing the old ones, as the video's profile or Settings →
    /// Downloads → Saved with each video say: a file that is off there, or deleted after a download, is not written, and
    /// one with a sub-folder goes there. Returns the side files now there, or null when yt-dlp failed.
    /// </summary>
    private async Task<IReadOnlyList<string>?> WriteSideFilesAsync(Video video, string? route, CancellationToken cancellationToken)
    {
        var saved = await _videos.GetByUrlAsync(video.Url);
        var profile = saved?.DownloadProfile ?? saved?.Channel?.DownloadProfile
            ?? (await _videos.GetPlaylistProfileAsync(video.Id))?.Profile
            ?? (await _videos.GetDownloadDefaultsAsync(video.Url))?.FolderProfile;
        var options = BuildSideFileOptions(video.FilePath!, _settings.Download, profile);
        if (!options.WriteInfoJson && !options.WriteThumbnail && !options.WriteDescription)
        {
            _logger.LogInformation("No side files to write, as Settings say: VideoId={VideoId}", video.Id);
            return [];
        }

        try
        {
            route = await _useRoute(route, cancellationToken);
            SettingsProxy.ApplyToFetch(options, _settings, _proxies, route, _logger);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Side files not written: {Problem} VideoId={VideoId}, Url={Url}", ex.Message, video.Id, video.Url);
            return null;
        }

        var separate = ReplaceSeparateFiles(options, video);
        VpnRoutes.Apply(options, _settings.VpnGateways, route);
        _siteAccess(options);
        _runner.YoutubeDLPath = _settings.YtDlpPath;
        _runner.FFmpegPath = _settings.FFmpegPath;

        _logger.LogInformation("Writing side files: VideoId={VideoId}, Route={Route}, Output={Output}", video.Id, route ?? VpnRoutes.Direct, options.Output);
        var result = await _runner.RunVideoDownloadAsync(video.Url, ct: cancellationToken, overrideOptions: options);
        if (!result.Success)
        {
            _logger.LogWarning("yt-dlp could not write the side files of {Url}: {Error}", video.Url,
                string.Join(" ", YtDlpOutput.GetErrors(result.ErrorOutput)));
            return null;
        }

        // Only what was written now is moved: other files next to the video stay as they are
        var stem = Path.Combine(Path.GetDirectoryName(video.FilePath) ?? string.Empty, Path.GetFileNameWithoutExtension(video.FilePath)!);
        var written = new List<string>();
        if (options.WriteInfoJson)
            written.Add(stem + ".info.json");
        if (options.WriteThumbnail)
            written.Add(stem + ".jpg");
        if (options.WriteDescription)
            written.Add(stem + ".description");
        written = written.Where(File.Exists).ToList();
        var placed = CompanionFilePlacer.Arrange(video, video.FilePath!, written, _settings.Download, _logger, profile);
        written = written.Select(file => placed.FirstOrDefault(p => p.From == file)?.To ?? file).ToList();

        // The files written now are recorded last, and a separately named thumbnail after them: its picture is the one the library shows
        separate = separate.Where(File.Exists).ToList();
        return MisplacedVideoMover.CompanionFiles(video).Except(written.Concat(separate), StringComparer.OrdinalIgnoreCase)
            .Concat(written).Concat(separate).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Has yt-dlp replace the side files with a name or folder of their own (<see cref="SeparateFiles"/>) where they are,
    /// instead of writing others next to the video. Returns where it writes them: a thumbnail is saved as JPG.
    /// </summary>
    internal static IReadOnlyList<string> ReplaceSeparateFiles(OptionSet options, Video video)
    {
        var written = new List<string>();
        foreach (var file in SeparateFiles.OnDisk(video).Reverse())
        {
            var (type, ending, saved) = CompanionFilePlacer.KindOf(file) switch
            {
                CompanionFilePlacer.Kind.Thumbnail => ("thumbnail", Path.GetExtension(file), ".jpg"),
                CompanionFilePlacer.Kind.Description => ("description", ".description", ".description"),
                CompanionFilePlacer.Kind.InfoJson => ("infojson", ".info.json", ".info.json"),
                _ => (string.Empty, string.Empty, string.Empty)
            };
            if (type.Length == 0 || written.Any(w => CompanionFilePlacer.KindOf(w) == CompanionFilePlacer.KindOf(file)))
                continue;
            var stem = file[..^ending.Length];
            options.AddCustomOption("--output", $"{type}:{EscapeTemplate(stem)}.%(ext)s");
            written.Add(stem + saved);
        }

        return written;
    }

    /// <summary>
    /// yt-dlp options that write only the side files, next to <paramref name="videoFile"/> and under its name, so they
    /// replace the old ones in the layout the library relies on (Title.info.json, Title.jpg, Title.description).
    /// Only the files <paramref name="profile"/> or <paramref name="settings"/> keep are written.
    /// </summary>
    internal static OptionSet BuildSideFileOptions(string videoFile, DownloadSettings? settings, DownloadProfile? profile = null)
    {
        bool Keeps(CompanionFilePlacer.Kind kind, bool written) =>
            written && CompanionFilePlacer.PlacementFor(kind, settings, profile) != CompanionPlacement.DeleteAfterDownload;

        var thumbnail = Keeps(CompanionFilePlacer.Kind.Thumbnail, settings?.WriteThumbnail ?? true);
        var folder = Path.GetDirectoryName(videoFile) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(videoFile);
        var options = new OptionSet
        {
            SkipDownload = true,
            WriteInfoJson = Keeps(CompanionFilePlacer.Kind.InfoJson, settings?.WriteInfoJson ?? true),
            WriteThumbnail = thumbnail,
            WriteDescription = Keeps(CompanionFilePlacer.Kind.Description, settings?.WriteDescription ?? true),
            // A "%" in the name would be read as a field of the template
            Output = Path.Combine(folder, EscapeTemplate(name) + ".%(ext)s")
        };
        if (thumbnail)
            options.ConvertThumbnails = "jpg";
        options.AddCustomOption("--force-overwrites", true);
        options.AddCustomOption("--encoding", "utf-8");
        options.AddCustomOption("--no-quiet", true);
        return options;
    }

    /// <summary>Text taken as it is in a yt-dlp output template: "100%" becomes "100%%".</summary>
    internal static string EscapeTemplate(string text) => text.Replace("%", "%%", StringComparison.Ordinal);

    private async Task<bool> DownloadThumbnailAsync(string url, string path)
    {
        try
        {
            var bytes = await _http.GetByteArrayAsync(url);
            await File.WriteAllBytesAsync(path, bytes);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not refresh the thumbnail {Path} from {Url}: {Error}", path, url, ex.Message);
            return false;
        }
    }
}
