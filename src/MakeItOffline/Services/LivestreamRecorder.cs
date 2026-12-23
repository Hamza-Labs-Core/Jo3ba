using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Starts recording a livestream, from the Library, a notification, the confirmation before queueing a stream, or
/// the livestream watcher.
/// </summary>
public interface ILivestreamRecorder
{
    /// <summary>
    /// Queues a recording of a live or upcoming video through its channel's VPN route. An upcoming stream is waited
    /// for. Returns false when the video is not a stream that can be recorded.
    /// </summary>
    Task<bool> RecordAsync(Video video);

    /// <summary>
    /// Finish recording: keeps the unfinished file a recording left as the video's file, and marks the video downloaded
    /// and the stream ended. Returns the file, or null when nothing was recorded.
    /// </summary>
    /// <exception cref="InvalidOperationException">The stream is being recorded now.</exception>
    Task<string?> FinishAsync(Video video);
}

public sealed class LivestreamRecorder : ILivestreamRecorder
{
    private readonly IDownloadQueueManager _queue;
    private readonly IVideoRepository _videos;
    private readonly Models.AppSettings? _settings;
    private readonly ISplitMediaTool _joiner;
    private readonly ILoggerService _logger;

    public LivestreamRecorder(IDownloadQueueManager queue, IVideoRepository videos, Models.AppSettings? settings = null, ISplitMediaTool? joiner = null)
    {
        _queue = queue;
        _videos = videos;
        _settings = settings;
        _joiner = joiner ?? new FfmpegSplitMediaTool();
        _logger = LoggerService.ForContext<LivestreamRecorder>();
    }

    public async Task<bool> RecordAsync(Video video)
    {
        if (!video.IsWaitingLivestream)
        {
            _logger.LogWarning("Not recording {Url}: it is not an upcoming or live stream ({LiveStatus})", video.Url, video.LiveStatus);
            return false;
        }

        // The channel decides the route, like for its downloads
        var route = video.Channel?.VpnRoute;
        if (video.Channel == null && video.ChannelId != null)
            route = (await _videos.GetByIdAsync(video.Id))?.Channel?.VpnRoute;

        var waitForStream = video.LiveStatus == VideoLiveStatus.Upcoming;
        _logger.LogInformation("Recording livestream: VideoId={VideoId}, Url={Url}, Status={Status}, Route={Route}, StartsAt={StartsAt}",
            video.Id, video.Url, video.LiveStatus, route ?? "(app default)", video.LiveStartsAt?.ToString("o") ?? "(unknown)");

        if (!await _queue.AddRecordingAsync(video.Url, route, waitForStream, video.LiveStartsAt))
            return false;
        if (video.Id > 0)
            await _videos.SetLiveRecordingAsync(video.Id, LiveRecordingState.Recording);
        video.LiveRecording = LiveRecordingState.Recording;
        return true;
    }

    public async Task<string?> FinishAsync(Video video)
    {
        if (_queue.QueueItems.Any(q => q.Url == video.Url && q.Status == Models.DownloadStatus.Downloading))
            throw new InvalidOperationException(Loc.T("Library.StillRecording"));

        var tracked = await _videos.GetByIdForEditAsync(video.Id);
        if (tracked == null || string.IsNullOrEmpty(tracked.PartialFilePath))
            return null;

        var path = await LiveRecording.SaveAsync(LiveRecordingFiles.PartsOf(tracked.PartialFilePath), mpegts: null, _joiner, _settings?.FFmpegPath, _logger);
        if (path == null)
        {
            _logger.LogWarning("Nothing to finish: no unfinished file with content at {File}", tracked.PartialFilePath);
            return null;
        }

        tracked.FilePath = path;
        tracked.FileSizeBytes = new FileInfo(path).Length;
        tracked.PartialFilePath = null;
        tracked.Status = Models.Data.DownloadStatus.Complete;
        tracked.DownloadedAt = DateTime.UtcNow;
        tracked.ErrorMessage = null;
        tracked.LiveRecording = LiveRecordingState.Complete;
        if (tracked.IsWatchedLivestream)
        {
            tracked.LiveStatus = VideoLiveStatus.WasLive;
            tracked.LiveStatusChangedAt = DateTime.UtcNow;
        }

        await _videos.UpdateAsync(tracked);
        _logger.LogInformation("Recording finished by hand: VideoId={VideoId}, Url={Url}, File={File}, Size={Size}",
            video.Id, video.Url, path, tracked.FileSizeBytes);
        return path;
    }
}
