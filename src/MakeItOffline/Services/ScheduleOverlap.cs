using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// What happens when several schedules are due at once (Tartube's scheduled download priorities): they run one after
/// another, those that run alone first, then from the highest priority down, the earliest first. None loses its run. The
/// downloads they queue keep their schedule's priority, so a high priority schedule's downloads start before a normal one's.
/// </summary>
public static class ScheduleOverlap
{
    /// <summary>The rank of a priority: the higher, the sooner.</summary>
    public static int Rank(SchedulePriority priority) => priority switch
    {
        SchedulePriority.High => 2,
        SchedulePriority.Low => 0,
        _ => 1
    };

    /// <summary>The priority of the downloads a schedule queues.</summary>
    public static Models.DownloadPriority DownloadPriorityOf(SchedulePriority priority) => priority switch
    {
        SchedulePriority.High => Models.DownloadPriority.High,
        SchedulePriority.Low => Models.DownloadPriority.Low,
        _ => Models.DownloadPriority.Normal
    };

    /// <summary>The due schedules in the order they run.</summary>
    public static IReadOnlyList<ScheduledDownload> Plan(IEnumerable<ScheduledDownload> due) => due
        .OrderByDescending(s => s.Exclusive)
        .ThenByDescending(s => Rank(s.Priority))
        .ThenBy(s => s.NextRunTime)
        .ThenBy(s => s.Id)
        .ToList();

    /// <summary>Whether the queue is busy: downloads run or wait in it (a schedule can wait for them).</summary>
    public static bool IsQueueBusy(IEnumerable<Models.DownloadItem> queue) =>
        queue.Any(i => i.Status is Models.DownloadStatus.Queued or Models.DownloadStatus.Downloading);
}

/// <summary>The library folders in a folder's subtree, from the folders' parents.</summary>
public static class LibraryFolderTree
{
    /// <summary>
    /// <paramref name="rootId"/> and every folder under it, at any depth; empty when the folder does not exist. A
    /// loop in the parents is cut where it closes.
    /// </summary>
    public static IReadOnlySet<int> SubtreeIds(IEnumerable<(int Id, int? ParentId)> folders, int rootId)
    {
        return SubtreeIds(folders.ToList(), [rootId]);
    }

    internal static HashSet<int> SubtreeIds(IReadOnlyList<(int Id, int? ParentId)> list, IEnumerable<int> roots)
    {
        var ids = list.Select(f => f.Id).Intersect(roots).ToHashSet();
        if (ids.Count == 0)
            return ids;

        var children = list.Where(f => f.ParentId != null).ToLookup(f => f.ParentId!.Value, f => f.Id);
        var waiting = new Queue<int>(ids);
        while (waiting.Count > 0)
        {
            foreach (var child in children[waiting.Dequeue()])
            {
                if (ids.Add(child))
                    waiting.Enqueue(child);
            }
        }

        return ids;
    }
}
