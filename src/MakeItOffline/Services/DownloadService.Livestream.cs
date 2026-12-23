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
            var written = output.FindUnfinishedFiles();
            path = item.RecordingTimedOut ? await JoinRecordingAsync(written) : null;
            path ??= LiveRecording.KeepStoppedRecording(written, mpegts: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not keep the stopped recording of {Url}", item.Url);
            path = null;
        }

        if (item.RecordingTimedOut && path != null)
            MarkRecordingFinished(video, item);
        else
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
        DiscoverSidecarFiles(video, path);
        await SaveVideoAsync(item, video);

        item.FilePath = path;
        item.FileSizeBytes = size;
        item.TotalBytes = size;
        item.Progress = 100;
        item.CompletedDate = DateTime.Now;
        item.Status = Models.DownloadStatus.Complete;
        item.ProgressInfo = item.RecordingTimedOut ? "Complete" : "Complete: recording stopped and saved";
        terminal.AppendLine(new string('-', 50));
        terminal.AppendLine($"Recording stopped and saved: {path}");

        _logger.LogInformation("Recording stopped and saved: VideoId={VideoId}, Url={Url}, File={File}, Size={Size}, Recorded={Recorded}",
            video.Id, item.Url, path, size, item.RecordedDuration);
        return true;
    }
}
