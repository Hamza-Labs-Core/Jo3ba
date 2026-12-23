using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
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
            var parts = new List<string> { $"Refreshed {Refreshed}" };
            if (Unavailable > 0) parts.Add($"{Unavailable} no longer available");
            if (Failed > 0) parts.Add($"{Failed} failed");
            return string.Join(", ", parts);
        }
    }

    /// <summary>The summary and what happened to each video, for the result panel.</summary>
    public string Details => string.Join(Environment.NewLine, Lines.Prepend(Summary));
}

/// <summary>
/// Refreshes the title, description, counts and thumbnail of videos without downloading them again.
/// </summary>
public interface IMetadataRefreshService
{
    /// <summary>
    /// Refreshes the videos one after another, as one operation in the Queue's operations list named after
    /// <paramref name="title"/>. Downloaded videos get new side files next to their file; the file itself is never
    /// renamed, moved or downloaded again.
    /// </summary>
    Task<MetadataRefreshResult> RefreshAsync(IReadOnlyList<int> videoIds, string title, CancellationToken cancellationToken = default);
}

public sealed class MetadataRefreshService : IMetadataRefreshService
{
    private readonly IVideoRepository _videos;
    private readonly ISubscriptionService _subscriptions;
    private readonly AppSettings _settings;
    private readonly IYtDlpRunner _runner;
    private readonly Action<OptionSet> _siteAccess;
    private readonly Func<string?, CancellationToken, Task<string?>> _useRoute;
    private readonly Func<string, IOperationLog> _operationLog;
    private readonly Func<string, string, Task<bool>> _saveThumbnail;
    private readonly Func<DateTime> _now;
    private readonly ILoggerService _logger;

    public MetadataRefreshService(IVideoRepository videos, ISubscriptionService subscriptions, DownloadService downloads, AppSettings settings)
        : this(videos, subscriptions, settings, null, downloads.ApplySiteAccessOptions, null, null, null, downloads.UseRouteAsync)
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
        Func<string?, CancellationToken, Task<string?>>? useRoute = null)
    {
        _videos = videos;
        _subscriptions = subscriptions;
        _settings = settings;
        _runner = runner ?? new YoutubeDlRunner(settings);
        _siteAccess = siteAccess ?? (_ => { });
        _useRoute = useRoute ?? ((choice, _) => Task.FromResult(SubscriptionService.CheckRoutes(choice, _settings.VpnGateways)[0]));
        _operationLog = operationLog ?? QueueOperationLog.Start;
        _saveThumbnail = saveThumbnail ?? DownloadThumbnailAsync;
        _now = now ?? (() => DateTime.Now);
        _logger = LoggerService.ForContext<MetadataRefreshService>();
    }

    public async Task<MetadataRefreshResult> RefreshAsync(IReadOnlyList<int> videoIds, string title, CancellationToken cancellationToken = default)
    {
        using var activity = new LibraryActivity();
        _logger.LogInformation("Metadata refresh started: {Title}, Videos={Count}", title, videoIds.Count);
        var log = _operationLog($"Refresh metadata: {title}");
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
                    Line($"[{index + 1}/{videoIds.Count}] Not in the library any more: {videoIds[index]}");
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
            log.Finish(false, $"Cancelled. {cancelled.Summary}");
            _logger.LogInformation("Metadata refresh cancelled: {Title}, {Summary}", title, cancelled.Summary);
            throw;
        }

        var result = new MetadataRefreshResult(refreshed, unavailable, failed, lines);
        log.Finish(failed == 0, result.Summary);
        _logger.LogInformation("Metadata refresh finished: {Title}, {Summary}", title, result.Summary);
        return result;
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

        // Through the channel's route, like its checks: also tells whether the video is still on the site
        // As in Tartube, a check keeps comments only for a video that has none yet
        var withComments = CommentThreads.WantedByChecks(_settings) && !await _videos.HasCommentsAsync(video.Id);
        var fetched = withComments
            ? await _subscriptions.FetchVideoWithCommentsAsync(video.Url, route)
            : await _subscriptions.FetchVideoAsync(video.Url, route);
        if (!fetched.Success || fetched.Data == null)
        {
            var errorType = DownloadService.ParseYtDlpError(fetched.ErrorOutput, video.Url);
            if (errorType is YtDlpErrorType.VideoUnavailable or YtDlpErrorType.AuthRequired)
            {
                // The file and its status stay: it is all that is left of the video
                var note = $"No longer available on the site (checked {_now():yyyy-MM-dd})";
                await _videos.UpdateMetadataAsync(video.Id, new VideoMetadataUpdate { Note = note });
                _logger.LogWarning("Video no longer available: VideoId={VideoId}, Url={Url}, ErrorType={ErrorType}", video.Id, video.Url, errorType);
                return (Outcome.Unavailable, $"No longer available: {video.Title}");
            }

            var error = string.Join(" ", YtDlpOutput.GetErrors(fetched.ErrorOutput)).Trim();
            _logger.LogWarning("Metadata refresh failed: VideoId={VideoId}, Url={Url}, Error={Error}", video.Id, video.Url, error);
            return (Outcome.Failed, $"Failed: {video.Title}: {error}");
        }

        var data = fetched.Data;
        // App default uses the VPN pool: a picture is then not fetched, or shown from the web, directly
        var direct = route == null && !VpnRoutes.UsesVpn(route, _settings.VpnGateways);
        var companions = new List<string>();
        string? thumbnailFile = null;
        var hasFile = !string.IsNullOrEmpty(video.FilePath) && File.Exists(video.FilePath);
        if (hasFile)
        {
            var written = await WriteSideFilesAsync(video, route, cancellationToken);
            if (written == null)
                return (Outcome.Failed, $"Failed to write the side files: {video.Title}");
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
        return (Outcome.Refreshed, renamed ? $"Refreshed: {video.Title} → {data.Title}" : $"Refreshed: {data.Title ?? video.Title}");
    }

    /// <summary>
    /// Writes the info file, thumbnail (and description) next to the video under its own name, replacing the old
    /// ones. Returns the side files now there, or null when yt-dlp failed.
    /// </summary>
    private async Task<IReadOnlyList<string>?> WriteSideFilesAsync(Video video, string? route, CancellationToken cancellationToken)
    {
        try
        {
            route = await _useRoute(route, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Side files not written: {Problem} VideoId={VideoId}, Url={Url}", ex.Message, video.Id, video.Url);
            return null;
        }

        var options = BuildSideFileOptions(video.FilePath!, _settings.Download?.WriteDescription ?? true);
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

        // A separately named thumbnail is recorded last: its picture is the one the library shows
        return MisplacedVideoMover.CompanionFiles(video).Concat(separate.Where(File.Exists))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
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
    /// </summary>
    internal static OptionSet BuildSideFileOptions(string videoFile, bool writeDescription)
    {
        var folder = Path.GetDirectoryName(videoFile) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(videoFile);
        var options = new OptionSet
        {
            SkipDownload = true,
            WriteInfoJson = true,
            WriteThumbnail = true,
            ConvertThumbnails = "jpg",
            WriteDescription = writeDescription,
            // A "%" in the name would be read as a field of the template
            Output = Path.Combine(folder, EscapeTemplate(name) + ".%(ext)s")
        };
        options.AddCustomOption("--force-overwrites", true);
        options.AddCustomOption("--encoding", "utf-8");
        options.AddCustomOption("--no-quiet", true);
        return options;
    }

    /// <summary>Text taken as it is in a yt-dlp output template: "100%" becomes "100%%".</summary>
    internal static string EscapeTemplate(string text) => text.Replace("%", "%%", StringComparison.Ordinal);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private async Task<bool> DownloadThumbnailAsync(string url, string path)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(url);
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
