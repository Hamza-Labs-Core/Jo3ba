using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using Video = MakeItOffline.Avalonia.Models.Data.Video;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What queueing found videos did.</summary>
/// <param name="Added">How many were put in the queue.</param>
/// <param name="Total">How many were to be queued.</param>
/// <param name="Batch">The batch they form when limits apply; null without limits.</param>
public sealed record QueuedVideos(int Added, int Total, DownloadBatch? Batch);

/// <summary>
/// Queues the videos a check found, one by one on the check's VPN route: the Download All button of a check, and
/// schedules that download what they find. With batch limits they are queued as one batch; when it stops at a
/// limit, the videos left out are found videos of the operation again, so Download All can queue them later.
/// </summary>
public sealed class FoundVideoQueuer
{
    private readonly IDownloadQueueManager _queue;
    private readonly Func<Action, Task> _onUi;
    private readonly ILoggerService _logger;

    public FoundVideoQueuer(IDownloadQueueManager queue, Func<Action, Task>? onUi = null)
    {
        _queue = queue;
        _onUi = onUi ?? UiThread.RunAsync;
        _logger = LoggerService.ForContext<FoundVideoQueuer>();
    }

    /// <summary>
    /// Queues the operation's found videos and says on it how many were queued. The found videos are cleared first,
    /// so pressing the button twice queues them once.
    /// </summary>
    /// <param name="limits">The batch's limits; null or none queues them without a batch.</param>
    /// <returns>How many were queued.</returns>
    public async Task<int> QueueAsync(OperationHistoryEntry entry, BatchLimits? limits = null) =>
        (await QueueFoundAsync(entry, limits, manual: true).ConfigureAwait(false)).Added;

    /// <summary>Schedules and subscription checks leave protected videos available for the manual Download All button.</summary>
    /// <param name="run">The run the check belongs to: the videos join its batch, and <paramref name="limits"/> is not used.</param>
    public async Task<QueuedVideos> QueueFoundAsync(OperationHistoryEntry entry, BatchLimits? limits, bool manual = false, LimitedRun? run = null)
    {
        Video[] videos = [];
        var streams = 0;
        await _onUi(() =>
        {
            // Upcoming and live streams cannot be downloaded yet; the livestream watcher takes care of them
            var found = entry.FoundVideos.Where(v => !string.IsNullOrEmpty(v.Url) && (manual || !v.SkipAutomaticDownload)).ToList();
            streams = found.Count(v => v.IsWaitingLivestream);
            videos = found.Where(v => !v.IsWaitingLivestream).ToArray();
            if (videos.Length == 0 && streams == 0)
                return;
            var protectedVideos = entry.FoundVideos.Where(v => !manual && v.SkipAutomaticDownload).ToList();
            entry.ClearFoundVideos();
            if (protectedVideos.Count > 0)
                entry.AddFoundVideos(protectedVideos);
            entry.Description = Loc.F("Queue.QueueingVideos", videos.Length);
        }).ConfigureAwait(false);

        if (streams > 0)
            _logger.LogInformation("Download All leaves out {Streams} livestreams that have not ended: {Title}", streams, entry.Title);

        if (videos.Length == 0)
        {
            if (streams > 0)
                await _onUi(() => entry.Description = Loc.Together(Loc.F("Queue.QueuedOfVideos", 0, 0), WaitingText(streams))).ConfigureAwait(false);
            return new QueuedVideos(0, 0, null);
        }

        return await QueueVideosAsync(entry, videos, limits, waitingStreams: streams, run: run).ConfigureAwait(false);
    }

    /// <summary>
    /// Queues these videos for the operation, on its route, and says on it how many were queued. With limits they
    /// form one batch; the operation gets back the videos the batch leaves out.
    /// </summary>
    /// <param name="describe">Whether the operation's description says how many were queued.</param>
    /// <param name="waitingStreams">Livestreams left out because they have not ended, which the description mentions.</param>
    /// <param name="run">The run the operation belongs to: the videos join its batch, and <paramref name="limits"/> is not used.</param>
    public async Task<QueuedVideos> QueueVideosAsync(OperationHistoryEntry entry, IReadOnlyList<Video> videos, BatchLimits? limits, bool describe = true,
        int waitingStreams = 0, LimitedRun? run = null)
    {
        limits = run?.Limits ?? limits;
        var urls = UnlistedDownloads.Pending(videos, entry.VpnRoute);
        if (urls.Count == 0)
            return new QueuedVideos(0, 0, null);

        if (limits == null || limits.IsOff)
        {
            var added = await QueueOneByOneAsync(entry, urls, describe, waitingStreams).ConfigureAwait(false);
            return new QueuedVideos(added, urls.Count, null);
        }

        DownloadBatch? batch;
        int queued;
        if (run != null)
        {
            (batch, queued) = await run.QueueAsync(_queue, urls).ConfigureAwait(false);
        }
        else
        {
            batch = await (urls.Any(u => u.Unlisted != null)
                ? _queue.AddBatchToQueueAsync(urls, limits)
                : _queue.AddBatchToQueueAsync(urls.Select(u => u.Url).ToArray(), entry.VpnRoute, limits)).ConfigureAwait(false);
            if (batch == null)
                return new QueuedVideos(0, urls.Count, null);
            queued = batch.Queued;
        }

        await FollowAsync(entry, videos, batch, queued, urls.Count, describe, waitingStreams).ConfigureAwait(false);

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.BatchDownload, new
        {
            AddedCount = queued,
            TotalCount = urls.Count,
            Operation = entry.OperationType,
            entry.Title,
            entry.VpnRoute,
            BatchId = batch.Id,
            Limits = limits.Describe(),
            Running = limits.DescribeRunning()
        });
        return new QueuedVideos(queued, urls.Count, batch);
    }

    /// <summary>
    /// Says on a check's operation what a custom download queued after it. The found videos that are in the queue now
    /// are no longer offered by Download All; those it left out still are.
    /// </summary>
    /// <param name="inQueue">The addresses of the channel's or playlist's videos that are in the queue now.</param>
    /// <param name="batch">The batch they form when limits apply; null without limits.</param>
    public async Task ShowQueuedAsync(OperationHistoryEntry entry, IReadOnlySet<string> inQueue, int added, int total, DownloadBatch? batch)
    {
        if (inQueue.Count == 0)
            return;

        Video[] taken = [];
        await _onUi(() =>
        {
            taken = entry.FoundVideos.Where(v => inQueue.Contains(v.Url)).ToArray();
            var others = entry.FoundVideos.Except(taken).ToArray();
            entry.ClearFoundVideos();
            entry.AddFoundVideos(others);
            if (batch == null && (total > 0 || taken.Length > 0))
                entry.Description = total > 0 ? Loc.F("Queue.QueuedOfVideos", added, total) : Loc.T("Queue.NewVideosAlreadyQueued");
        }).ConfigureAwait(false);
        if (batch != null)
            await FollowAsync(entry, taken, batch, added, total, describe: true, waitingStreams: 0).ConfigureAwait(false);
    }

    /// <summary>Shows a batch on the operation, and gives it back the videos the batch leaves out when it stops.</summary>
    private async Task FollowAsync(OperationHistoryEntry entry, IReadOnlyList<Video> videos, DownloadBatch batch, int queued, int total, bool describe, int waitingStreams)
    {
        var limits = batch.Limits;
        var once = new StrongBox<int>(0);
        batch.Stopped += stop => _ = OnStoppedAsync(entry, videos, stop, once);
        await _onUi(() =>
        {
            entry.BatchId = batch.Id;
            if (describe)
                entry.Description = batch.Stop?.Message
                    ?? (limits.HasStopLimits
                        ? Loc.Together(Loc.F("Queue.QueuedStopsAfter", queued, total, limits.Describe()), WaitingText(waitingStreams))
                        : Loc.Together(Loc.F("Queue.QueuedOfVideos", queued, total), WaitingText(waitingStreams)));
        }).ConfigureAwait(false);
        if (batch.Stop is { } already)
            await OnStoppedAsync(entry, videos, already, once).ConfigureAwait(false);
    }

    private async Task OnStoppedAsync(OperationHistoryEntry entry, IReadOnlyList<Video> videos, BatchStop stop, StrongBox<int> once)
    {
        // The event and an already stopped batch can both report the same stop
        if (System.Threading.Interlocked.Exchange(ref once.Value, 1) == 1)
            return;

        var left = videos.Where(v => stop.RemovedUrls.Contains(v.Url)).ToList();
        await _onUi(() =>
        {
            if (left.Count > 0)
                entry.AddFoundVideos(left);
            // Another check of the same run may be the one whose videos were left out
            if (left.Count > 0 || stop.RemovedUrls.Count == 0)
                entry.Description = (stop with { RemovedUrls = left.Select(v => v.Url).ToList() }).Message;
        }).ConfigureAwait(false);
        _logger.LogInformation("Operation {Title}: {Message}; {Count} videos can be queued again with Download All",
            entry.Title, stop.Message, left.Count);
    }

    private async Task<int> QueueOneByOneAsync(OperationHistoryEntry entry, List<PendingDownload> urls, bool describe, int waitingStreams)
    {
        // One at a time, because the queue's database work must not overlap
        var added = 0;
        foreach (var found in urls)
        {
            var url = found.Url;
            try
            {
                if (found.Unlisted != null)
                    await _queue.AddToQueueAsync(url, DownloadPriority.Normal, entry.VpnRoute, null, null, true, null,
                        new DownloadChoices { Unlisted = found.Unlisted }).ConfigureAwait(false);
                else if (entry.VpnRoute == null)
                    await _queue.AddToQueueAsync(url).ConfigureAwait(false);
                else
                    await _queue.AddToQueueAsync(url, DownloadPriority.Normal, entry.VpnRoute).ConfigureAwait(false);
                added++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Event: {Event}, Data: {@Data}", LogEvents.DownloadFailed, new { Url = url, Error = ex.Message });
            }
        }

        if (describe)
            await _onUi(() => entry.Description = Loc.Together(Loc.F("Queue.QueuedOfVideos", added, urls.Count), WaitingText(waitingStreams))).ConfigureAwait(false);
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.BatchDownload,
            new { AddedCount = added, TotalCount = urls.Count, Operation = entry.OperationType, entry.Title, entry.VpnRoute });
        return added;
    }

    private static string WaitingText(int streams) => streams switch
    {
        0 => string.Empty,
        1 => Loc.T("Queue.OneLivestreamWaiting"),
        _ => Loc.F("Queue.LivestreamsWaiting", streams)
    };
}
