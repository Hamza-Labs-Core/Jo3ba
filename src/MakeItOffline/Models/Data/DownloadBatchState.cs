using System;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// The limits of a batch of downloads that is still in the queue, kept so that they apply after a restart too.
/// The row goes when the batch stops or has nothing left to download. Table added by SchemaRepair.
/// </summary>
public class DownloadBatchState
{
    /// <summary>The batch's id, in <see cref="DownloadQueueItem.BatchId"/> of its downloads.</summary>
    public Guid Id { get; set; }
    public int MaxVideos { get; set; }
    public long MaxBytes { get; set; }
    public int MaxMinutes { get; set; }
    public int MaxAtOnce { get; set; }

    /// <summary>When it was queued, in UTC; the time limit counts from here.</summary>
    public DateTime StartedUtc { get; set; }

    /// <summary>How many of its finished downloads were cleared from the queue's list.</summary>
    public int ClearedVideos { get; set; }

    /// <summary>The size of those files.</summary>
    public long ClearedBytes { get; set; }
}
