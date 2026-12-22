using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The limits of batches kept in the database, so that "stop after 20 videos" still applies when Jo3ba is closed and
/// opened again before the batch is done.
/// </summary>
public partial class DownloadQueueManager
{
    // A speed limit and a priority are saved with each download; only these need the batch
    private static bool NeedsSaving(BatchLimits limits) => limits.HasStopLimits || limits.MaxAtOnce > 0;

    private async Task SaveBatchAsync(DownloadBatch batch)
    {
        if (!NeedsSaving(batch.Limits))
            return;
        try
        {
            await _queueRepository.SaveBatchAsync(new DownloadBatchState
            {
                Id = batch.Id,
                MaxVideos = batch.Limits.MaxVideos,
                MaxBytes = batch.Limits.MaxBytes,
                MaxMinutes = batch.Limits.MaxMinutes,
                MaxAtOnce = batch.Limits.MaxAtOnce,
                StartedUtc = batch.StartedUtc,
                ClearedVideos = batch.Cleared.Videos,
                ClearedBytes = batch.Cleared.Bytes
            });
        }
        catch (Exception ex)
        {
            // The limits still apply until the app closes
            _logger.LogError(ex, "Could not save the limits of batch {BatchId}", batch.Id);
        }
    }

    private async Task ForgetBatchAsync(DownloadBatch batch)
    {
        _batches.TryRemove(batch.Id, out _);
        if (!NeedsSaving(batch.Limits))
            return;
        try
        {
            await _queueRepository.DeleteBatchAsync(batch.Id);
        }
        catch (Exception ex)
        {
            // Harmless: the next start finds that it has nothing left to download and tries again
            _logger.LogWarning("Could not remove the saved limits of batch {BatchId}: {Error}", batch.Id, ex.Message);
        }
    }

    /// <summary>A finished download leaves the list: it still counts towards its batch's limits.</summary>
    private async Task KeepCountedAsync(DownloadItem item)
    {
        if (item.Status != Models.DownloadStatus.Complete || item.BatchId is not Guid id || !_batches.TryGetValue(id, out var batch))
            return;
        batch.Cleared += new FinishedDownloads(1, BatchLimiter.Bytes(item));
        await SaveBatchAsync(batch);
    }

    /// <summary>
    /// Brings back the limits of the batches that were in the queue when the app closed. They are held (not checked)
    /// until every download is in the list, see <see cref="ReleaseRestoredBatches"/>.
    /// </summary>
    private async Task<List<DownloadBatch>> RestoreBatchesAsync(IReadOnlyCollection<DownloadQueueItem> savedItems)
    {
        var restored = new List<DownloadBatch>();
        foreach (var saved in await _queueRepository.GetBatchesAsync())
        {
            var items = savedItems.Where(i => i.BatchId == saved.Id).ToList();
            var notListed = items.Where(IsHiddenAfterRestart).ToList();
            var batch = new DownloadBatch(
                new BatchLimits(saved.MaxVideos, saved.MaxBytes, saved.MaxMinutes, saved.MaxAtOnce),
                DateTime.SpecifyKind(saved.StartedUtc, DateTimeKind.Utc))
            {
                Id = saved.Id,
                Queued = items.Count,
                Cleared = new FinishedDownloads(saved.ClearedVideos, saved.ClearedBytes),
                FromEarlierRuns = new FinishedDownloads(notListed.Count, notListed.Sum(i => i.FileSizeBytes ?? 0)),
                IsQueueing = true
            };
            _batches[batch.Id] = batch;
            restored.Add(batch);
            _logger.LogInformation("Restored batch {BatchId}: Limits={Limits}, Started={Started}, Downloads={Count}, Finished={Finished}",
                batch.Id, batch.Limits.Describe(), batch.StartedUtc, items.Count, batch.NotListed.Videos);
        }

        return restored;
    }

    private static void ReleaseRestoredBatches(IEnumerable<DownloadBatch> batches)
    {
        foreach (var batch in batches)
            batch.IsQueueing = false;
    }

    // Library downloads that finished are in the library, so the list does not show them after a restart.
    // Classic downloads remain accessible there because they have no library row.
    private static bool IsHiddenAfterRestart(DownloadQueueItem item) =>
        !item.SkipLibrary && item.Status == Models.Data.DownloadStatus.Complete;

    /// <summary>The batches of which no other download may start now, worked out once for a look through the queue.</summary>
    private HashSet<Guid> HeldBatches()
    {
        var held = new HashSet<Guid>();
        if (_batches.IsEmpty)
            return held;

        var itemsOf = QueueItems.Where(q => q.BatchId != null).ToLookup(q => q.BatchId!.Value);
        foreach (var batch in _batches.Values)
        {
            var items = itemsOf[batch.Id].ToList();
            // Time and byte limits still apply while final cleanup is deferred.
            if (((batch.Limits.MaxMinutes > 0 || batch.Limits.MaxBytes > 0) &&
                 BatchLimiter.Reached(batch.Limits, items, batch.StartedUtc, UtcNow(), batch.NotListed) != null) ||
                !BatchLimiter.MayStart(batch.Limits, items, IsReserved, batch.NotListed))
                held.Add(batch.Id);
        }

        return held;
    }
}
