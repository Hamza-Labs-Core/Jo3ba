using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The rules of batch limits, without the queue: whether another video of a batch may start, and whether the batch
/// reached a limit. Sizes count the real size of finished files and the bytes running downloads have reported;
/// a site that reports no progress adds only when its download finishes.
/// </summary>
public static class BatchLimiter
{
    /// <summary>
    /// Whether one more video of the batch may start: with a video limit, finished and running videos together stay
    /// within it, so running downloads never have to be stopped; with a number at once, fewer of its videos run.
    /// </summary>
    public static bool MayStart(BatchLimits limits, IReadOnlyCollection<DownloadItem> batchItems,
        Func<DownloadItem, bool>? isReserved = null, FinishedDownloads notListed = default)
    {
        if (limits.MaxVideos <= 0 && limits.MaxAtOnce <= 0)
            return true;

        int complete = notListed.Videos, running = 0;
        foreach (var item in batchItems)
        {
            switch (item.Status)
            {
                case DownloadStatus.Complete:
                    complete++;
                    break;
                case DownloadStatus.Downloading:
                case DownloadStatus.Queued when isReserved?.Invoke(item) == true:
                    running++;
                    break;
            }
        }
        return (limits.MaxVideos <= 0 || complete + running < limits.MaxVideos) &&
               (limits.MaxAtOnce <= 0 || running < limits.MaxAtOnce);
    }

    /// <summary>
    /// The limit the batch reached, e.g. "20 videos", or null while it may go on. <paramref name="notListed"/> are
    /// its finished downloads that are not in <paramref name="batchItems"/> (cleared, or from before a restart).
    /// </summary>
    public static string? Reached(BatchLimits limits, IReadOnlyCollection<DownloadItem> batchItems, DateTime startedUtc, DateTime nowUtc,
        FinishedDownloads notListed = default)
    {
        if (limits.MaxVideos > 0 && notListed.Videos + batchItems.Count(i => i.Status == DownloadStatus.Complete) >= limits.MaxVideos)
            return $"{limits.MaxVideos} videos";
        if (limits.MaxBytes > 0 && notListed.Bytes + Bytes(batchItems) >= limits.MaxBytes)
            return BatchLimits.FormatSize(limits.MaxBytes, CultureInfo.InvariantCulture);
        if (limits.MaxMinutes > 0 && nowUtc - startedUtc >= TimeSpan.FromMinutes(limits.MaxMinutes))
            return $"{limits.MaxMinutes} minutes";
        return null;
    }

    /// <summary>The bytes of a batch so far: finished files' sizes plus what running downloads reported.</summary>
    public static long Bytes(IEnumerable<DownloadItem> batchItems) => batchItems.Sum(Bytes);

    /// <summary>The bytes one download adds to its batch.</summary>
    public static long Bytes(DownloadItem item) => item.Status switch
    {
        DownloadStatus.Complete => Math.Max(item.FileSizeBytes, item.DownloadedBytes),
        DownloadStatus.Downloading => item.DownloadedBytes,
        _ => 0
    };

    /// <summary>The batch's videos still waiting to start: these are taken off the queue when it stops.</summary>
    public static IReadOnlyList<DownloadItem> Waiting(IEnumerable<DownloadItem> batchItems) =>
        batchItems.Where(i => i.Status == DownloadStatus.Queued).ToList();
}
