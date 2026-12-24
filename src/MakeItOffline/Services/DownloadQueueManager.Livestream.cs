using System;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Livestream recordings in the queue: added, shown and stopped like downloads, with their own limit.
/// </summary>
public partial class DownloadQueueManager
{
    /// <inheritdoc />
    public Task<bool> AddRecordingAsync(string url, string? vpnRoute, bool waitForStream, DateTime? startsAt) =>
        AddRecordingAsync(url, vpnRoute, waitForStream, startsAt, new RecordingChoices());

    /// <inheritdoc />
    public async Task<bool> AddRecordingAsync(string url, string? vpnRoute, bool waitForStream, DateTime? startsAt, RecordingChoices choices)
    {
        _logger.LogInformation("AddRecordingAsync: URL={Url}, Route={Route}, WaitForStream={Wait}, StartsAt={StartsAt}",
            url, vpnRoute ?? "(app default)", waitForStream, startsAt?.ToString("o") ?? "(unknown)");

        await _queueLock.WaitAsync();
        try
        {
            var existing = QueueItems.FirstOrDefault(q => q.Url == url && q.Status != DownloadStatus.Complete);
            if (existing is { IsLiveRecording: true, Status: not (DownloadStatus.Failed or DownloadStatus.Cancelled) })
            {
                _logger.LogInformation("Already recording {Url}", url);
                return true;
            }

            if (existing is { Status: DownloadStatus.Downloading })
            {
                _logger.LogWarning("Not recording {Url}: it is being downloaded", url);
                return false;
            }

            if (existing != null)
            {
                // A download of the stream waiting in the queue would fail: it becomes the recording. A recording
                // that failed or was cancelled starts again.
                existing.IsLiveRecording = true;
                // A recording never replaces a file the video has
                existing.IsRedownload = false;
                existing.CheckOnly = false;
                existing.IsWaitingForStream = waitForStream;
                existing.LiveStartsAt = startsAt;
                existing.Status = DownloadStatus.Queued;
                existing.NextRetryAt = null;
                existing.ErrorMessage = string.Empty;
                existing.Progress = 0;
                existing.StopRecordingRequested = false;
                existing.ProgressInfo = existing.RecordingText ?? "Recording queued";
                await UpdateQueueItemAsync(existing);
                _logger.LogInformation("Queue item of {Url} is now a waiting recording", url);
            }
            else
            {
                var item = new DownloadItem
                {
                    Url = url,
                    VpnRoute = vpnRoute,
                    Domain = ExtractDomain(url),
                    Status = DownloadStatus.Queued,
                    ProfileId = choices.ProfileId,
                    BatchId = choices.Batch?.Id,
                    SpeedLimitKbps = choices.Batch?.Limits.SpeedLimitKbps is > 0 and var speed ? speed : null,
                    Priority = choices.Batch?.Limits.Priority ?? DownloadPriority.High,
                    QueuedDate = DateTime.UtcNow,
                    IsLiveRecording = true,
                    IsWaitingForStream = waitForStream,
                    LiveStartsAt = startsAt
                };
                item.ProgressInfo = item.RecordingText ?? "Recording queued";

                // Through the same path as downloads, so the row shows the channel and playlists
                await _downloadService.FillSourceAsync(item);
                var dbItem = await PersistQueueItemAsync(item);
                item.DatabaseId = dbItem.Id;
                await RunOnUIThreadAsync(() => QueueItems.Add(item));
                if (choices.Batch is { } batch)
                    batch.Queued++;
                _logger.LogInformation("Recording added to queue: {Url}, Position={Position}", url, dbItem.QueuePosition);
            }

            if (!_isProcessing && !_pausedByUser)
                await StartQueueAsync();
            return true;
        }
        finally
        {
            _queueLock.Release();
        }
    }

    /// <inheritdoc />
    public Task StopRecordingAsync(Guid queueId)
    {
        var item = QueueItems.FirstOrDefault(q => q.QueueId == queueId);
        if (item is not { IsLiveRecording: true, Status: DownloadStatus.Downloading })
        {
            _logger.LogWarning("Stop recording: no running recording {QueueId}", queueId);
            return Task.CompletedTask;
        }

        _logger.LogInformation("Stop recording: {Url}, Recorded={Recorded}, Bytes={Bytes}", item.Url, item.RecordedDuration, item.DownloadedBytes);
        item.StopRecordingRequested = true;
        item.ProgressInfo = "Stopping recording...";
        return StopProcess(item);
    }

    /// <summary>
    /// A recording can last hours: when every terminal of the pool is in use it gets one of its own instead of waiting.
    /// </summary>
    private static TerminalInstance? StandaloneRecordingTerminal(DownloadItem item)
    {
        if (!item.IsLiveRecording || global::Avalonia.Application.Current == null)
            return null;

#pragma warning disable CS0618 // A recording must not wait hours for a pool slot
        return TerminalService.Instance.CreateTerminal(DownloadService.GetInitialTerminalTitle(item));
#pragma warning restore CS0618
    }
}
