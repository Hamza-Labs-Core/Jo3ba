using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// A download profile's --skip-playlist-after-errors. Every video is a yt-dlp run of its own, so yt-dlp never sees the
/// failures of the others: the queue counts them for each channel or playlist and takes its waiting videos off.
/// </summary>
public partial class DownloadQueueManager
{
    private readonly ConcurrentDictionary<string, int> _listErrors = new();

    /// <summary>What the videos of one channel, playlist or batch share; null for a download on its own.</summary>
    private static string? ListKey(DownloadItem item) => item.LibraryDefaults?.SourceKey ?? item.BatchId?.ToString();

    private async Task SkipListAfterErrorsAsync(DownloadItem ended)
    {
        if (_isShuttingDown || ListKey(ended) is not { } list)
            return;

        try
        {
            if (ended.Status == DownloadStatus.Failed && ended.SkipListAfterErrors is int most &&
                _listErrors.AddOrUpdate(list, 1, (_, count) => count + 1) is var errors && errors >= most)
            {
                _listErrors.TryRemove(list, out _);
                var waiting = QueueItems.ToList()
                    .Where(q => q.Status == DownloadStatus.Queued && ListKey(q) == list && !IsReserved(q)).ToList();
                foreach (var item in waiting)
                    await RemoveFromQueueAsync(item.QueueId);
                if (waiting.Count > 0)
                    ended.ProgressInfo = Loc.Saved("Queue.ListSkippedAfterErrors", errors, waiting.Count);
                _logger.LogWarning("{Errors} downloads of {List} failed, the profile's limit: {Removed} waiting videos taken off the queue",
                    errors, ended.Source ?? list, waiting.Count);
            }

            // A later round of the same channel or playlist starts its own count
            if (!QueueItems.ToList().Any(q => q.Status is DownloadStatus.Queued or DownloadStatus.Downloading or DownloadStatus.Paused && ListKey(q) == list))
                _listErrors.TryRemove(list, out _);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not skip the rest of {List} after its errors", list);
        }
    }
}
