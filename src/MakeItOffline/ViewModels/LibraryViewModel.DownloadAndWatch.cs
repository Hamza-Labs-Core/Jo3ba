using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>What "Download and watch" plays: the stream while it downloads, or the downloaded video.</summary>
public sealed record WatchStart(Uri? Stream, Video? Downloaded);

/// <summary>"Download and watch" of a video's menu (PL7), as Tartube's.</summary>
public partial class LibraryViewModel
{
    /// <summary>The download queue; tests give their own.</summary>
    internal Func<IDownloadQueueManager?> WatchQueue { get; set; } = () => App.ServiceProvider?.GetService<IDownloadQueueManager>();

    /// <summary>Asks yt-dlp for the stream address; tests give their own.</summary>
    internal Func<DownloadAndWatch>? WatchPlanner { get; set; }

    /// <summary>
    /// Queues the video to download first, then says what to play: its stream at once when yt-dlp gives one, else its
    /// file once the download ends. A video already downloaded is played as it is. Null: nothing to play (the reason
    /// is shown). With <paramref name="temporary"/> it is downloaded into the Temporary folder.
    /// </summary>
    public async Task<WatchStart?> DownloadAndWatchAsync(Video? video, CancellationToken cancellationToken = default, bool temporary = false)
    {
        if (video == null)
            return null;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "DownloadAndWatch", VideoId = video.Id, Temporary = temporary });

        if (!string.IsNullOrWhiteSpace(video.FilePath) && File.Exists(video.FilePath))
            return new WatchStart(null, video);

        if (!DownloadAndWatch.CanWatch(video))
        {
            ShowResult(Loc.T("DownloadAndWatch.NoAddress"), isError: true);
            return null;
        }

        // An upcoming or live stream would fail or download unfinished: ask whether to record it instead
        if (AskBeforeQueueingLivestream(video))
            return null;

        if (WatchQueue() is not { } queue)
        {
            _logger.LogError("Download and watch: the download queue is not available");
            ShowResult(Loc.T("DownloadAndWatch.NoQueue"), isError: true);
            return null;
        }

        try
        {
            await queue.RemoveEndedAsync(video.Url);
            if (temporary)
                await AddTemporaryAsync(queue, video, Models.DownloadPriority.High);
            else
                await queue.AddToQueueAsync(video.Url, Models.DownloadPriority.High);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Download and watch: could not queue video {VideoId}", video.Id);
            ShowResult(Loc.F("DownloadAndWatch.CouldNotQueue", ex.Message), isError: true);
            return null;
        }

        var planner = WatchPlanner?.Invoke() ?? DownloadAndWatch.For(_settings ?? App.ServiceProvider?.GetService<AppSettings>());
        var plan = await planner.PlanAsync(video.Url, cancellationToken);
        if (plan is { Way: WatchWay.Stream, Stream: { } stream })
            return new WatchStart(stream, null);

        ShowResult(Loc.F("DownloadAndWatch.PlaysWhenDownloaded", video.Title));
        var file = await DownloadAndWatch.WaitForFileAsync(queue, video.Url, cancellationToken);
        if (file == null)
        {
            ShowResult(Loc.F("DownloadAndWatch.DownloadFailed", video.Title), isError: true);
            return null;
        }

        Video? downloaded = null;
        try
        {
            if (video.Id != 0)
                downloaded = await _videoRepository.GetByIdAsync(video.Id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Download and watch: could not read video {VideoId} again ({Error})", video.Id, ex.Message);
        }

        if (downloaded == null || string.IsNullOrWhiteSpace(downloaded.FilePath))
        {
            video.FilePath = file;
            downloaded = video;
        }

        _logger.LogInformation("Download and watch: video {VideoId} downloaded, playing its file", video.Id);
        return new WatchStart(null, downloaded);
    }
}
