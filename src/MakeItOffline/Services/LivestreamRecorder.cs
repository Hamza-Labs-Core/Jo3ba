using System;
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
}

public sealed class LivestreamRecorder : ILivestreamRecorder
{
    private readonly IDownloadQueueManager _queue;
    private readonly IVideoRepository _videos;
    private readonly ILoggerService _logger;

    public LivestreamRecorder(IDownloadQueueManager queue, IVideoRepository videos)
    {
        _queue = queue;
        _videos = videos;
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
}
