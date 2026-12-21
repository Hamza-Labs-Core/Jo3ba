using System;
using System.Collections.Generic;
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
        Func<DownloadItem, bool>? isReserved = null)
    {
        if (limits.MaxVideos <= 0 && limits.MaxAtOnce <= 0)
            return true;

        int complete = 0, running = 0;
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

    /// <summary>The limit the batch reached, e.g. "20 videos", or null while it may go on.</summary>
    public static string? Reached(BatchLimits limits, IReadOnlyCollection<DownloadItem> batchItems, DateTime startedUtc, DateTime nowUtc)
    {
        if (limits.MaxVideos > 0 && batchItems.Count(i => i.Status == DownloadStatus.Complete) >= limits.MaxVideos)
            return $"{limits.MaxVideos} videos";
        if (limits.MaxBytes > 0 && Bytes(batchItems) >= limits.MaxBytes)
            return BatchLimits.FormatSize(limits.MaxBytes);
        if (limits.MaxMinutes > 0 && nowUtc - startedUtc >= TimeSpan.FromMinutes(limits.MaxMinutes))
            return $"{limits.MaxMinutes} minutes";
        return null;
    }

    /// <summary>The bytes of a batch so far: finished files' sizes plus what running downloads reported.</summary>
    public static long Bytes(IEnumerable<DownloadItem> batchItems) => batchItems.Sum(i => i.Status switch
    {
        DownloadStatus.Complete => Math.Max(i.FileSizeBytes, i.DownloadedBytes),
        DownloadStatus.Downloading => i.DownloadedBytes,
        _ => 0
    });

    /// <summary>The batch's videos still waiting to start: these are taken off the queue when it stops.</summary>
    public static IReadOnlyList<DownloadItem> Waiting(IEnumerable<DownloadItem> batchItems) =>
        batchItems.Where(i => i.Status == DownloadStatus.Queued).ToList();
}
