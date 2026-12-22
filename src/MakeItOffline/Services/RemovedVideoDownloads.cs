using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Takes the downloads of videos that are about to leave the library off the queue. A download that starts after its
/// video was removed adds the video again. Call it before the rows are removed, outside a transaction: the queue
/// writes to the same database.
/// </summary>
public static class RemovedVideoDownloads
{
    /// <summary>The app's queue; does nothing without one (tests, tools).</summary>
    public static Task LeaveAppQueueAsync(IReadOnlyCollection<string> urls) =>
        App.ServiceProvider?.GetService<IDownloadQueueManager>()?.RemoveVideosFromQueueAsync(urls) ?? Task.CompletedTask;

    /// <summary>An address that another library video keeps stays in the queue: its download belongs to that one.</summary>
    public static async Task LeaveQueueAsync(
        IDbContextFactory<MakeItOfflineDbContext> contextFactory,
        IReadOnlyCollection<int> videoIds,
        Func<IReadOnlyCollection<string>, Task>? leaveQueue,
        CancellationToken cancellationToken = default)
    {
        if (leaveQueue == null || videoIds.Count == 0)
            return;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var ids = videoIds.Distinct().ToList();
        var urls = await context.Videos.AsNoTracking()
            .Where(v => ids.Contains(v.Id) && !context.Videos.Any(o => o.Url == v.Url && !ids.Contains(o.Id)))
            .Select(v => v.Url)
            .Distinct()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        await leaveQueue(urls).ConfigureAwait(false);
    }
}
