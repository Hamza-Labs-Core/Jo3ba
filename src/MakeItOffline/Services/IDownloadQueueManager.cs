using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Interface for managing the download queue with persistence
/// </summary>
public interface IDownloadQueueManager
{
    ObservableCollection<DownloadItem> QueueItems { get; }

    /// <summary>A download finished or failed for good (not paused, cancelled or about to be retried).</summary>
    event EventHandler<DownloadItem>? DownloadEnded;

    /// <summary>
    /// A download was cancelled or skipped, so nothing came of it. Apart from <see cref="DownloadEnded"/>, which tells
    /// the user about results.
    /// </summary>
    event EventHandler<DownloadItem>? DownloadCancelled
    {
        add { }
        remove { }
    }
    int MaxConcurrentDownloads { get; set; }
    int ActiveDownloadCount { get; }

    Task AddToQueueAsync(string url, Models.DownloadPriority priority = Models.DownloadPriority.Normal);
    Task AddToQueueAsync(string url, Models.DownloadPriority priority, string? vpnRoute);

    /// <summary>
    /// Adds a download that uses the given profile (null follows Settings). The profile beats the channel's
    /// and the playlist's profile, and is kept across restarts.
    /// </summary>
    Task AddToQueueAsync(string url, Models.DownloadPriority priority, string? vpnRoute, int? profileId);

    /// <summary>
    /// Adds a download with an optional clip section (<c>--download-sections</c>, e.g. <c>*01:30-03:00</c>).
    /// </summary>
    Task AddToQueueAsync(string url, Models.DownloadPriority priority, string? vpnRoute, int? profileId, string? downloadSections)
        => AddToQueueAsync(url, priority, vpnRoute, profileId);

    Task AddToQueueAsync(string url, Models.DownloadPriority priority, string? vpnRoute, int? profileId, string? downloadSections, bool skipLibrary, string? saveFolder);

    /// <summary>
    /// Adds a download with what Add Download picked for it: the Temporary folder, a format (picked or typed), subtitle
    /// languages and a file name of its own. All are kept across restarts.
    /// </summary>
    Task AddToQueueAsync(string url, Models.DownloadPriority priority, string? vpnRoute, int? profileId, string? downloadSections,
        bool skipLibrary, string? saveFolder, Models.DownloadChoices choices)
        => AddToQueueAsync(url, priority, vpnRoute, profileId, downloadSections, skipLibrary, saveFolder);
    Task AddBatchToQueueAsync(IEnumerable<string> urls, Models.DownloadPriority priority = Models.DownloadPriority.Normal);

    /// <summary>
    /// Queues the videos as one batch on the route: when one of the limits is reached, running downloads finish and
    /// the batch's waiting videos are taken off the queue (<see cref="DownloadBatch.Stopped"/>).
    /// </summary>
    Task<DownloadBatch> AddBatchToQueueAsync(IReadOnlyList<string> urls, string? vpnRoute, BatchLimits limits);
    Task<DownloadBatch> AddBatchToQueueAsync(IReadOnlyList<PendingDownload> items, BatchLimits limits);

    /// <summary>The same, with <paramref name="addFirst"/> adding recordings to the batch before the videos.</summary>
    Task<DownloadBatch> AddBatchToQueueAsync(IReadOnlyList<PendingDownload> items, BatchLimits limits, Func<DownloadBatch, Task> addFirst);

    /// <summary>
    /// Starts a batch that videos are added to bit by bit, while a run of checks finds them. Its limits hold back
    /// downloads from the first one on; the waiting ones are taken off the queue once <see cref="CloseBatchAsync"/> was called.
    /// </summary>
    /// <param name="startedUtc">When the run began; the time limit counts from here.</param>
    Task<DownloadBatch> OpenBatchAsync(BatchLimits limits, DateTime startedUtc);
    Task AddToBatchAsync(DownloadBatch batch, IReadOnlyList<PendingDownload> items);
    Task CloseBatchAsync(DownloadBatch batch);

    /// <summary>The limit the batch reached, e.g. "20 videos", or null while it may go on.</summary>
    string? LimitReached(DownloadBatch batch);
    Task RemoveFromQueueAsync(Guid queueId);
    Task RemoveBatchFromQueueAsync(IEnumerable<Guid> queueIds);

    /// <summary>
    /// Takes a failed or cancelled download of this address off the queue, because the user adds it again; while it
    /// is there, adding does nothing. Checks and rules do not call this: what the user cancelled stays cancelled.
    /// Returns whether there was one.
    /// </summary>
    Task<bool> RemoveEndedAsync(string url) => Task.FromResult(false);

    /// <summary>
    /// Takes the downloads of these library videos off the queue, because the videos leave the library: a download
    /// that starts later would add its video again. Running ones are stopped first, and this waits until they ended.
    /// Finished downloads, downloads that skip the library and recordings in progress stay. Returns how many went.
    /// </summary>
    Task<int> RemoveVideosFromQueueAsync(IReadOnlyCollection<string> urls);
    Task ClearCompletedAsync();
    Task ClearAllAsync();

    Task StartQueueAsync();

    /// <summary>
    /// Stop everything because the application closes. What was downloading continues at the next start.
    /// </summary>
    Task ShutdownAsync();
    Task StopQueueAsync();
    Task PauseDownloadAsync(Guid queueId);
    Task ResumeDownloadAsync(Guid queueId);
    Task PauseAllAsync();
    Task ResumeAllAsync();
    Task CancelDownloadAsync(Guid queueId);
    Task RetryDownloadAsync(Guid queueId);
    Task RetryAllFailedAsync();

    Task SetPriorityAsync(Guid queueId, Models.DownloadPriority priority);
    Task MoveToTopAsync(Guid queueId);
    Task MoveToBottomAsync(Guid queueId);
    Task MoveUpAsync(Guid queueId);
    Task MoveDownAsync(Guid queueId);
    Task ReorderQueueAsync(Guid queueId, int newPosition);

    Task<DownloadQueueStatistics> GetStatisticsAsync();

    /// <summary>
    /// Queues a recording of a livestream. An upcoming stream is waited for (<c>--wait-for-video</c>). Recordings
    /// do not count against the download limit; they have their own. False when nothing will be recorded, because
    /// the stream is being downloaded already.
    /// </summary>
    Task<bool> AddRecordingAsync(string url, string? vpnRoute, bool waitForStream, DateTime? startsAt);

    /// <summary>The same with a profile, or in a batch: it counts towards the batch's limits and has its speed limit and priority.</summary>
    Task<bool> AddRecordingAsync(string url, string? vpnRoute, bool waitForStream, DateTime? startsAt, RecordingChoices choices);

    /// <summary>Ends a recording and keeps what was recorded as a playable file. Cancel discards it instead.</summary>
    Task StopRecordingAsync(Guid queueId);

    /// <summary>
    /// Whether the queue is held: Stop queue, Pause all or a full drive. Added downloads wait until Start queue, Resume
    /// all, or resuming or retrying a download.
    /// </summary>
    bool IsPausedByUser => false;

    /// <summary>Raised when <see cref="IsPausedByUser"/> changes, on any thread.</summary>
    event EventHandler? PausedByUserChanged
    {
        add { }
        remove { }
    }

    /// <summary>Whether the queue is held because a drive is below the free-space limit (cleared by Resume all).</summary>
    bool IsPausedForDiskSpace => false;

    /// <summary>
    /// Raised once when a download finds its drive below the free-space limit and the queue pauses. The text names the
    /// drive and its free space.
    /// </summary>
    event EventHandler<string>? PausedForDiskSpace
    {
        add { }
        remove { }
    }
}

/// <summary>Questions the dialogs ask about the queue before they add to it.</summary>
public static class DownloadQueueQuestions
{
    /// <summary>
    /// Whether this address waits, runs or is paused in the queue, so adding it again changes nothing. One that waits only
    /// to be added to the library does not count: a download takes its place.
    /// </summary>
    public static bool IsInQueue(this IDownloadQueueManager queue, string url) =>
        queue.QueueItems?.ToList().Any(q => q.Url == url &&
            q.Status is Models.DownloadStatus.Queued or Models.DownloadStatus.Downloading or Models.DownloadStatus.Paused &&
            (!q.CheckOnly || q.Status == Models.DownloadStatus.Downloading)) == true;
}

/// <summary>
/// Statistics for the download queue
/// </summary>
public class DownloadQueueStatistics
{
    public int TotalItems { get; set; }
    public int QueuedItems { get; set; }
    public int ActiveItems { get; set; }
    public int CompletedItems { get; set; }
    public int FailedItems { get; set; }
    public int PausedItems { get; set; }
    public long TotalDownloadedBytes { get; set; }
    public long TotalFileSizeBytes { get; set; }
    /// <summary>Bytes per second of all running downloads together: the sum of the speeds each one shows.</summary>
    public double TotalSpeed { get; set; }

    /// <summary>
    /// Per-domain download statistics (domain -> count of active downloads)
    /// </summary>
    public IReadOnlyDictionary<string, int> DomainStatistics { get; set; } = new Dictionary<string, int>();

    /// <summary>
    /// List of domains currently downloading
    /// </summary>
    public IReadOnlyList<string> ActiveDomains { get; set; } = new List<string>();

    /// <summary>
    /// Per-domain queue counts (domain -> count of queued items)
    /// </summary>
    public IReadOnlyDictionary<string, int> DomainQueueCounts { get; set; } = new Dictionary<string, int>();
}
