using System;
using System.IO;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Livestream recordings, and options other services share with downloads.
/// </summary>
public partial class DownloadService
{
    /// <summary>
    /// Adds the cookie and JavaScript runtime options downloads use, so that other runs of yt-dlp (a metadata
    /// refresh) reach the site the same way.
    /// </summary>
    internal void ApplySiteAccessOptions(OptionSet options)
    {
        SyncRunnerSettings();
        ApplyCookieAuthenticationFromSettings(options);
        ApplyJavaScriptRuntime(options);
    }

    /// <summary>Keeps the livestream status the site gave a video that is left out, unless "Not a livestream" was chosen for it.</summary>
    private static void KeepLiveStatus(Video video, YoutubeDLSharp.Metadata.VideoData data, VideoLiveStatus status)
    {
        // A stream that ended can be listed as an ordinary video
        if (status == VideoLiveStatus.NotLive && video.LiveStatus is VideoLiveStatus.Live or VideoLiveStatus.PostLive or VideoLiveStatus.WasLive)
            status = VideoLiveStatus.WasLive;
        if (video.IsLiveStatusCorrected || status == video.LiveStatus)
            return;

        video.LiveStatus = status;
        video.LiveStartsAt = LiveStatusText.StartsAt(data, status) ?? video.LiveStartsAt;
        video.LiveStatusChangedAt = DateTime.UtcNow;
    }

    /// <summary>A recording that ran until yt-dlp stopped on its own: the stream has ended.</summary>
    private void MarkRecordingFinished(Video video, DownloadItem item)
    {
        if (!item.IsLiveRecording)
            return;

        video.LiveRecording = LiveRecordingState.Complete;
        if (video.LiveStatus is VideoLiveStatus.Upcoming or VideoLiveStatus.Live)
        {
            video.LiveStatus = VideoLiveStatus.WasLive;
            video.LiveStatusChangedAt = DateTime.UtcNow;
        }

        _logger.LogInformation("Recording finished with the stream: VideoId={VideoId}, Url={Url}, Recorded={Recorded}",
            video.Id, item.Url, item.RecordedDuration);
    }

    /// <summary>A recording that failed or was cancelled before the stream ended.</summary>
    private void MarkRecordingInterrupted(Video video, DownloadItem item)
    {
        if (!item.IsLiveRecording)
            return;

        video.LiveRecording = LiveRecordingState.Interrupted;
        _logger.LogWarning("Recording interrupted: VideoId={VideoId}, Url={Url}, Recorded={Recorded}, Status={Status}",
            video.Id, item.Url, item.RecordedDuration, item.Status);
    }

    /// <summary>
    /// Stop recording: keeps what was recorded as a playable file (MPEG-TS) in the channel's folder and records it in
    /// the library like a finished download.
    /// </summary>
    private async Task<bool> KeepStoppedRecordingAsync(Video video, DownloadOutput output, DownloadItem item, TerminalInstance terminal)
    {
        string? path;
        try
        {
            path = LiveRecording.KeepStoppedRecording(output.FindUnfinishedFiles(), mpegts: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not keep the stopped recording of {Url}", item.Url);
            path = null;
        }

        video.LiveRecording = LiveRecordingState.Interrupted;
        if (path == null)
        {
            _logger.LogWarning("Recording stopped before anything was recorded: {Url}", item.Url);
            video.Status = Models.Data.DownloadStatus.Cancelled;
            await SaveVideoAsync(item, video);
            item.Status = Models.DownloadStatus.Cancelled;
            item.ProgressInfo = "Recording stopped; nothing was recorded";
            terminal.AppendLine("Recording stopped before anything was recorded.");
            return false;
        }

        var size = new FileInfo(path).Length;
        video.FilePath = path;
        video.FileSizeBytes = size;
        video.PartialFilePath = null;
        video.Status = Models.Data.DownloadStatus.Complete;
        video.DownloadedAt = DateTime.UtcNow;
        DiscoverSidecarFiles(video, path, output.SideFiles());
        await SaveVideoAsync(item, video);

        item.FilePath = path;
        item.FileSizeBytes = size;
        item.TotalBytes = size;
        item.Progress = 100;
        item.CompletedDate = DateTime.Now;
        item.Status = Models.DownloadStatus.Complete;
        item.ProgressInfo = "Complete: recording stopped and saved";
        terminal.AppendLine(new string('-', 50));
        terminal.AppendLine($"Recording stopped and saved: {path}");

        _logger.LogInformation("Recording stopped and saved: VideoId={VideoId}, Url={Url}, File={File}, Size={Size}, Recorded={Recorded}",
            video.Id, item.Url, path, size, item.RecordedDuration);
        return true;
    }
}
