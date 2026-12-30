using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp;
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

    /// <summary>
    /// A recording that ran until yt-dlp stopped on its own: the stream has ended. When this stream is to be downloaded as
    /// well, the watcher goes on until the site has the finished video.
    /// </summary>
    private async Task MarkRecordingFinishedAsync(Video video, DownloadItem item)
    {
        if (!item.IsLiveRecording)
            return;

        video.LiveRecording = LiveRecordingState.Complete;
        // The choice may have changed during the recording
        var current = await _videoRepository.GetByIdAsync(video.Id) ?? video;
        var download = current.LiveDownloadOverride == true && _settings.Livestreams.Watch;
        if (download || video.LiveStatus is VideoLiveStatus.Upcoming or VideoLiveStatus.Live)
        {
            video.LiveStatus = download ? VideoLiveStatus.PostLive : VideoLiveStatus.WasLive;
            video.LiveStatusChangedAt = DateTime.UtcNow;
        }

        _logger.LogInformation("Recording finished with the stream: VideoId={VideoId}, Url={Url}, Recorded={Recorded}, DownloadToo={Download}",
            video.Id, item.Url, item.RecordedDuration, download);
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
    /// Records with Streamlink. The unfinished file is told to <paramref name="output"/> as yt-dlp tells its own, and
    /// saved with the video, so stopping, pausing and a crash treat it the same way.
    /// </summary>
    private Task<RunResult<string>> RecordWithStreamlinkAsync(ExternalDownloader streamlink, DownloadItem item, Video video, string folder,
        string? proxy, DownloadOutput output, TerminalInstance terminal, CancellationToken cancellationToken) =>
        RunRecordingAsync(item, terminal, end => streamlink.RecordAsync(item, folder, cancellationToken, proxy, terminal, _logger, end, async target =>
        {
            output.Report($"[download] Destination: {target}");
            video.PartialFilePath = target + ".part";
            await SaveVideoAsync(item, video);
        }), cancellationToken);

    /// <summary>
    /// A recording that starts again (after quitting, a pause, a failure or a crash) starts its files anew: what the
    /// earlier run recorded is kept beside them as "Talk (live recording).ts". Picture and sound are joined meanwhile,
    /// because the stream goes on.
    /// </summary>
    private void KeepEarlierRecording(DownloadItem item, Video video, TerminalInstance terminal)
    {
        if (!item.IsLiveRecording || string.IsNullOrEmpty(video.PartialFilePath))
            return;

        try
        {
            var kept = LiveRecording.SetEarlierAside(video.PartialFilePath);
            video.PartialFilePath = null;
            if (kept.Count == 0)
                return;

            _logger.LogInformation("Kept what an earlier run recorded: VideoId={VideoId}, Files={Files}", video.Id, string.Join(" | ", kept));
            foreach (var file in kept)
                terminal.AppendLine($"Kept what was recorded before: {file}");
            _ = Task.Run(async () =>
            {
                try
                {
                    await LiveRecording.JoinAsync(kept, RecordingJoiner, _settings.FFmpegPath, _logger);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Could not join what an earlier run recorded; its files are kept: {File}", kept[0]);
                }
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not set aside what an earlier run recorded: {File}", video.PartialFilePath ?? string.Empty);
        }
    }

    /// <summary>
    /// Stop recording, and a recording that received nothing any more: keeps what was recorded as a playable file in the
    /// channel's folder and records it in the library like a finished download.
    /// </summary>
    private async Task<bool> KeepStoppedRecordingAsync(Video video, DownloadOutput output, DownloadItem item, TerminalInstance terminal)
    {
        string? path;
        try
        {
            path = await LiveRecording.SaveAsync(output.FindUnfinishedFiles(), mpegts: true, RecordingJoiner, _settings.FFmpegPath, _logger);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not keep the stopped recording of {Url}", item.Url);
            path = null;
        }

        if (item.RecordingTimedOut && path != null)
            await MarkRecordingFinishedAsync(video, item);
        else
            video.LiveRecording = LiveRecordingState.Interrupted;
        if (path == null && output.FindPartialFile() is { } unsaved && new FileInfo(unsaved).Length > 0)
        {
            // Still there for Finish recording
            video.PartialFilePath = unsaved;
            video.Status = Models.Data.DownloadStatus.Cancelled;
            await SaveVideoAsync(item, video);
            item.Status = Models.DownloadStatus.Cancelled;
            item.ProgressInfo = "Recording stopped; its file is in use";
            terminal.AppendLine($"Recording stopped, but its file is in use and stays unfinished: {unsaved}");
            return false;
        }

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
        item.ProgressInfo = item.RecordingTimedOut ? "Complete" : "Complete: recording stopped and saved";
        terminal.AppendLine(new string('-', 50));
        terminal.AppendLine($"Recording stopped and saved: {path}");

        _logger.LogInformation("Recording stopped and saved: VideoId={VideoId}, Url={Url}, File={File}, Size={Size}, Recorded={Recorded}",
            video.Id, item.Url, path, size, item.RecordedDuration);
        return true;
    }
}
