using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository implementation for download queue persistence.
/// Uses DbContextFactory to create short-lived DbContext instances per operation
/// for thread-safe concurrent access during parallel downloads.
/// </summary>
public class DownloadQueueRepository : IDownloadQueueRepository
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;

    public DownloadQueueRepository(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    public async Task<DownloadQueueItem> AddAsync(DownloadQueueItem item)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        context.DownloadQueue.Add(item);
        await context.SaveChangesAsync();
        return item;
    }

    public async Task<DownloadQueueItem> UpdateAsync(DownloadQueueItem item)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        context.DownloadQueue.Update(item);
        await context.SaveChangesAsync();
        return item;
    }

    public async Task DeleteAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var item = await context.DownloadQueue.FindAsync(id);
        if (item != null)
        {
            context.DownloadQueue.Remove(item);
            await context.SaveChangesAsync();
        }
    }

    public async Task<DownloadQueueItem?> GetByIdAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.DownloadQueue
            .AsNoTracking()
            .Include(q => q.Video)
            .FirstOrDefaultAsync(q => q.Id == id);
    }

    public async Task<DownloadQueueItem?> GetByQueueIdAsync(Guid queueId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.DownloadQueue
            .AsNoTracking()
            .Include(q => q.Video)
            .FirstOrDefaultAsync(q => q.QueueId == queueId);
    }

    public async Task<List<DownloadQueueItem>> GetAllAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.DownloadQueue
            .AsNoTracking()
            .Include(q => q.Video)
            .OrderBy(q => q.QueuePosition)
            .ToListAsync();
    }

    public async Task<List<DownloadQueueItem>> GetByStatusAsync(DownloadStatus status)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.DownloadQueue
            .AsNoTracking()
            .Include(q => q.Video)
            .Where(q => q.Status == status)
            .OrderBy(q => q.QueuePosition)
            .ToListAsync();
    }

    public async Task<List<DownloadQueueItem>> GetQueuedItemsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.DownloadQueue
            .AsNoTracking()
            .Include(q => q.Video)
            .Where(q => q.Status == DownloadStatus.Queued || q.Status == DownloadStatus.Paused)
            .OrderByDescending(q => q.Priority)
            .ThenBy(q => q.QueuePosition)
            .ToListAsync();
    }

    public async Task<List<DownloadQueueItem>> GetActiveItemsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.DownloadQueue
            .AsNoTracking()
            .Include(q => q.Video)
            .Where(q => q.Status == DownloadStatus.Downloading)
            .OrderBy(q => q.StartedDate)
            .ToListAsync();
    }

    public async Task<List<DownloadQueueItem>> GetFailedItemsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.DownloadQueue
            .AsNoTracking()
            .Include(q => q.Video)
            .Where(q => q.Status == DownloadStatus.Failed)
            .OrderByDescending(q => q.CompletedDate)
            .ToListAsync();
    }

    public async Task<int> GetCountByStatusAsync(DownloadStatus status)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.DownloadQueue
            .Where(q => q.Status == status)
            .CountAsync();
    }

    public async Task UpdateQueuePositionsAsync(IReadOnlyList<Guid> order)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var saved = await context.DownloadQueue
            .AsNoTracking()
            .Select(q => new { q.Id, q.QueueId, q.QueuePosition })
            .ToDictionaryAsync(q => q.QueueId);

        for (var position = 0; position < order.Count; position++)
        {
            if (!saved.TryGetValue(order[position], out var row) || row.QueuePosition == position)
                continue;

            // Only this column: the whole row could undo a status that a download saved meanwhile
            var item = new DownloadQueueItem { Id = row.Id, QueueId = row.QueueId, QueuePosition = position };
            context.DownloadQueue.Attach(item);
            context.Entry(item).Property(q => q.QueuePosition).IsModified = true;
        }

        await context.SaveChangesAsync();
    }

    public async Task<List<DownloadBatchState>> GetBatchesAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.DownloadBatches.AsNoTracking().ToListAsync();
    }

    public async Task SaveBatchAsync(DownloadBatchState batch)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var saved = await context.DownloadBatches.FindAsync(batch.Id);
        if (saved == null)
            context.DownloadBatches.Add(batch);
        else
            context.Entry(saved).CurrentValues.SetValues(batch);
        await context.SaveChangesAsync();
    }

    public async Task DeleteBatchAsync(Guid id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        if (await context.DownloadBatches.FindAsync(id) is { } saved)
        {
            context.DownloadBatches.Remove(saved);
            await context.SaveChangesAsync();
        }
    }

    public async Task<int> GetNextQueuePositionAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var maxPosition = await context.DownloadQueue
            .MaxAsync(q => (int?)q.QueuePosition) ?? 0;
        return maxPosition + 1;
    }
}
