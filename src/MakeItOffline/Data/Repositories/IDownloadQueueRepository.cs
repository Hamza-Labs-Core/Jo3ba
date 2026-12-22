using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository interface for managing download queue persistence
/// </summary>
public interface IDownloadQueueRepository
{
    Task<DownloadQueueItem> AddAsync(DownloadQueueItem item);
    Task<DownloadQueueItem> UpdateAsync(DownloadQueueItem item);
    Task DeleteAsync(int id);
    Task<DownloadQueueItem?> GetByIdAsync(int id);
    Task<DownloadQueueItem?> GetByQueueIdAsync(Guid queueId);
    Task<List<DownloadQueueItem>> GetAllAsync();
    Task<List<DownloadQueueItem>> GetByStatusAsync(DownloadStatus status);
    Task<List<DownloadQueueItem>> GetQueuedItemsAsync();
    Task<List<DownloadQueueItem>> GetActiveItemsAsync();
    Task<List<DownloadQueueItem>> GetFailedItemsAsync();
    Task<int> GetCountByStatusAsync(DownloadStatus status);

    /// <summary>
    /// Saves the order of the queue: each download's position is its place in <paramref name="order"/>. Only
    /// positions that changed are written, and nothing else, so a status saved meanwhile stays.
    /// </summary>
    Task UpdateQueuePositionsAsync(IReadOnlyList<Guid> order);
    Task<int> GetNextQueuePositionAsync();

    /// <summary>The limits of the batches still in the queue.</summary>
    Task<List<DownloadBatchState>> GetBatchesAsync();

    /// <summary>Adds or updates a batch's limits.</summary>
    Task SaveBatchAsync(DownloadBatchState batch);
    Task DeleteBatchAsync(Guid id);
}
