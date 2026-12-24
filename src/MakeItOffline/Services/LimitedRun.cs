using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// One run of checks and of the downloads they lead to: Check All, Download Selected, a background check or one run of a
/// schedule. Its limits count over the whole run, as in one of Tartube's download operations: the downloads of
/// all its channels and playlists are one batch, the time counts from its start, and where nothing is downloaded the
/// new videos the checks find count as videos.
/// </summary>
public sealed class LimitedRun
{
    private readonly Func<DateTime> _utcNow;
    private readonly DateTime _startedUtc;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IDownloadQueueManager? _queue;
    private volatile DownloadBatch? _batch;
    private int _found;
    private volatile bool _timeIsUp;

    /// <param name="downloads">Whether the run downloads what its checks find; then the downloads count, not the finds.</param>
    public LimitedRun(BatchLimits limits, bool downloads, Func<DateTime>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _startedUtc = _utcNow();
        Limits = limits;
        Downloads = downloads;
    }

    public BatchLimits Limits { get; }

    public bool Downloads { get; }

    /// <summary>Called when the run queues its first video, with the batch that all its videos join.</summary>
    public Action<DownloadBatch>? OnBatch { get; init; }

    /// <summary>
    /// The limit reached, e.g. "20 videos", or null while the run may go on. Nothing more is checked once there is one.
    /// </summary>
    public string? Reached => ReachedByChecks ?? (_batch is { } batch ? batch.Stop?.Reason ?? _queue?.LimitReached(batch) : null);

    /// <summary>The limit reached by the time or by the videos that checks found, without a look at the downloads.</summary>
    private string? ReachedByChecks =>
        Limits.MaxVideos > 0 && Volatile.Read(ref _found) >= Limits.MaxVideos ? $"{Limits.MaxVideos} videos"
        : _timeIsUp || TimeLeft <= TimeSpan.Zero ? $"{Limits.MaxMinutes} minutes"
        : null;

    /// <summary>What is left of the time limit; null without one.</summary>
    public TimeSpan? TimeLeft => Limits.MaxMinutes > 0 ? _startedUtc.AddMinutes(Limits.MaxMinutes) - _utcNow() : null;

    /// <summary>
    /// The timer of the time limit ended a check. A timer can be a moment ahead of the clock, which would then say that
    /// there is still time left.
    /// </summary>
    public void EndTime() => _timeIsUp = true;

    /// <summary>
    /// A check found a video that was not in the library, and nothing downloads it. Returns the limit reached, if any.
    /// </summary>
    public string? CountFound()
    {
        Interlocked.Increment(ref _found);
        return ReachedByChecks;
    }

    /// <summary>Adds the videos to the run's batch, which the first ones start.</summary>
    /// <param name="addFirst">Adds recordings to the batch before the videos.</param>
    /// <returns>The batch, and how many of these videos were put in the queue.</returns>
    public async Task<(DownloadBatch Batch, int Added)> QueueAsync(IDownloadQueueManager queue, IReadOnlyList<PendingDownload> items,
        Func<DownloadBatch, Task>? addFirst = null)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_batch is not { } batch)
            {
                _queue = queue;
                batch = _batch = await queue.OpenBatchAsync(Limits, _startedUtc).ConfigureAwait(false);
                OnBatch?.Invoke(batch);
            }

            var before = batch.Queued;
            if (addFirst != null)
                await addFirst(batch).ConfigureAwait(false);
            await queue.AddToBatchAsync(batch, items).ConfigureAwait(false);
            return (batch, batch.Queued - before);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The run queues nothing more, so its batch can stop at a limit or end. Must be called for every run, also after an error.
    /// </summary>
    public async Task CompleteAsync()
    {
        if (_batch is { } batch && _queue is { } queue)
            await queue.CloseBatchAsync(batch).ConfigureAwait(false);
    }
}
