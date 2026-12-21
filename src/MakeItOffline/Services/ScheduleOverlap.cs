using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Which of the schedules due together run, in what order, and which wait for their next time.</summary>
/// <param name="Run">The schedules to run, the highest priority first.</param>
/// <param name="Skipped">Exclusive schedules that wait, because another exclusive one runs.</param>
public sealed record ScheduleRunPlan(IReadOnlyList<ScheduledDownload> Run, IReadOnlyList<ScheduledDownload> Skipped);

/// <summary>
/// What happens when several schedules are due at once (Tartube's scheduled download priorities): they run from the
/// highest priority down, the earliest first; of the exclusive ones only the first runs. The downloads they queue keep
/// their schedule's priority, so a high priority schedule's downloads start before a normal one's.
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

    /// <summary>Orders the due schedules and leaves out all exclusive ones but the first.</summary>
    public static ScheduleRunPlan Plan(IEnumerable<ScheduledDownload> due)
    {
        var ordered = due
            .OrderByDescending(s => Rank(s.Priority))
            .ThenBy(s => s.NextRunTime)
            .ThenBy(s => s.Id)
            .ToList();
        var run = new List<ScheduledDownload>();
        var skipped = new List<ScheduledDownload>();
        var exclusiveRuns = false;
        foreach (var schedule in ordered)
        {
            if (schedule.Exclusive && exclusiveRuns)
            {
                skipped.Add(schedule);
                continue;
            }

            exclusiveRuns |= schedule.Exclusive;
            run.Add(schedule);
        }

        return new ScheduleRunPlan(run, skipped);
    }

    /// <summary>Whether the queue is busy: downloads run or wait in it (a schedule that skips when busy waits).</summary>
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
