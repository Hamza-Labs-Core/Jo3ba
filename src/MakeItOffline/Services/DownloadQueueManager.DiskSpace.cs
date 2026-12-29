using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

public partial class DownloadQueueManager
{
    /// <summary>
    /// A running download goes on below the limit of Settings, so one that is nearly done can finish, until only this
    /// part of the limit is left.
    /// </summary>
    private const double RunningShareOfLimit = 0.5;

    /// <summary>How often the drive of a running download is looked at.</summary>
    internal TimeSpan DiskSpaceInterval { get; set; } = TimeSpan.FromMinutes(1);

    private async Task WatchDiskSpaceAsync(DownloadItem item, CancellationToken ended)
    {
        try
        {
            while (true)
            {
                await Task.Delay(DiskSpaceInterval, ended).ConfigureAwait(false);
                if (await StopWhenDriveIsFullAsync(item).ConfigureAwait(false))
                    return;
            }
        }
        catch (OperationCanceledException)
        {
            // The download ended
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not watch the free space for {Url}", item.Url);
        }
    }

    /// <summary>
    /// Holds the queue and stops this download when its drive is nearly full. A download is paused and goes on where it
    /// was after Resume all; a recording cannot, so it ends and keeps what was recorded.
    /// </summary>
    internal async Task<bool> StopWhenDriveIsFullAsync(DownloadItem item)
    {
        var limit = _settings.PauseDownloadsBelowFreeGb;
        IReadOnlyList<string> folders = item.WritesTo;
        var low = folders.Select(f => DiskSpace.BelowLimit(f, limit * RunningShareOfLimit, _downloadService.DriveSpace)).FirstOrDefault(s => s != null);
        if (low == null || item.Status != DownloadStatus.Downloading)
            return false;

        _logger.LogWarning("Stopping {Url}: drive {Drive} has only {Free} free", item.Url, low.Root, DiskSpace.Format(low.FreeBytes));
        // First, so the place that gets free is not taken by the next download
        PauseForDiskSpace(item, DiskSpace.LowSpaceMessage(low, limit));
        if (item.IsLiveRecording)
            await StopRecordingAsync(item.QueueId).ConfigureAwait(false);
        else
            await PauseDownloadAsync(item.QueueId).ConfigureAwait(false);
        return true;
    }
}
