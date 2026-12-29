using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using MakeItOffline.Avalonia.Common;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Exceptions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Manages the download queue with priority handling, persistence, and concurrent downloads
/// </summary>
public partial class DownloadQueueManager : IDownloadQueueManager
{
    private readonly IDownloadQueueRepository _queueRepository;
    private readonly DownloadService _downloadService;
    private readonly ILoggerService _logger;
    private readonly IDownloadThrottleService _throttleService;
    private readonly SemaphoreSlim _queueLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, DownloadItem> _activeDownloads = new();
    private readonly AppSettings _settings;

    /// <summary>When the download sessions start and end, for the Library's Recent view.</summary>
    internal DownloadSessionTracker Sessions { get; }
    private readonly RetryPolicy _retryPolicy;

    /// <summary>Updates yt-dlp before downloads when Settings say so.</summary>
    internal YtDlpBeforeDownloads BeforeDownloads { get; set; }

    private bool _updateFailureShown;

    /// <summary>Updates yt-dlp; a failure is shown once per start of the app, as the next downloads try again.</summary>
    private async Task<bool> UpdateYtDlpAsync()
    {
        if (App.ServiceProvider?.GetService(typeof(IUpdateService)) is not IUpdateService updater)
            return false;
        var updated = await updater.UpdateYtDlpAsync();
        if (!updated && !_updateFailureShown)
        {
            _updateFailureShown = true;
            await RunOnUIThreadAsync(() => UpdateService.ShowUpdateFailure(
                App.ServiceProvider?.GetService(typeof(INotificationService)) as INotificationService, updater, automatic: true));
        }

        return updated;
    }

    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(4);

    private CancellationTokenSource? _queueCts;
    private bool _isShuttingDown;
    private bool _isProcessing;

    public ObservableCollection<DownloadItem> QueueItems { get; } = new();

    /// <inheritdoc />
    public event EventHandler<DownloadItem>? DownloadEnded;

    /// <inheritdoc />
    public event EventHandler<DownloadItem>? DownloadCancelled;
    public int MaxConcurrentDownloads { get; set; }
    public int ActiveDownloadCount => _activeDownloads.Count;

    /// <summary>
    /// Runs an action on the Avalonia UI thread when an Application is active,
    /// or inline when running in headless/unit-test environments without a dispatcher loop.
    /// </summary>
    private static Task RunOnUIThreadAsync(Action action)
    {
        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }

    /// <summary>Whether the running queue still has something to download; the list may change meanwhile.</summary>
    private bool HasDownloadsWaiting()
    {
        try
        {
            return _isProcessing && QueueItems.Any(q => q.Status == Models.DownloadStatus.Queued);
        }
        catch (InvalidOperationException)
        {
            // The list changed while it was read: something was just queued or taken
            return true;
        }
    }

    public DownloadQueueManager(
        IDownloadQueueRepository queueRepository,
        DownloadService downloadService,
        ILoggerService logger,
        IDownloadThrottleService throttleService,
        AppSettings settings)
    {
        _queueRepository = queueRepository;
        _downloadService = downloadService;
        _logger = logger;
        _throttleService = throttleService;
        _settings = settings;
        Sessions = new DownloadSessionTracker(settings)
        {
            DownloadsWaiting = HasDownloadsWaiting
        };
        BeforeDownloads = new YtDlpBeforeDownloads(UpdateYtDlpAsync, logger);
        MaxConcurrentDownloads = settings.MaxConcurrentDownloads;
        _retryPolicy = new RetryPolicy(
            maxRetries: 3,
            initialDelay: TimeSpan.FromSeconds(5),
            logger: logger);

        _logger.LogInformation("DownloadQueueManager initialized: MaxConcurrentDownloads={MaxConcurrent}, PerDomainLimit={PerDomainLimit}, RetryPolicy={MaxRetries}x{InitialDelay}s",
            MaxConcurrentDownloads, _throttleService.PerDomainLimit, 3, 5);

        // Settings → Downloads changes the number while the app runs
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.MaxConcurrentDownloads))
                MaxConcurrentDownloads = settings.MaxConcurrentDownloads;
        };

        // Load persisted queue on startup
        QueueLoaded = LoadPersistedQueueAsync();
    }

    internal Task QueueLoaded { get; private set; }

    // Keep the processor from claiming an old queue item as the active path changes.
    // Must stay fast and free of UI callbacks so it can safely execute inside LibraryActivity.WhileIdle.
    internal void SwitchDatabase(Action activate, bool deferReload = false)
    {
        if (!_queueLock.Wait(0))
            throw new InvalidOperationException("Wait for queue changes to finish before switching libraries.");
        try
        {
            if (!QueueLoaded.IsCompleted || ActiveDownloadCount != 0)
                throw new InvalidOperationException("Pause downloads and wait for the queue to finish before switching libraries.");
            activate();
            _queueCts?.Cancel();
            _isProcessing = false;
            _batches.Clear();
            _logger.LogInformation("DownloadQueueManager switched database (DeferReload={DeferReload})", deferReload);
        }
        finally { _queueLock.Release(); }

        if (!deferReload)
        {
            QueueLoaded = ClearAndReloadPersistedQueueAsync();
        }
    }

    internal Task ClearQueueItemsOnUiAsync() =>
        RunOnUIThreadAsync(() => QueueItems.Clear());

    internal Task ReloadPersistedQueueAsync()
    {
        QueueLoaded = LoadPersistedQueueAsync();
        return QueueLoaded;
    }

    private async Task ClearAndReloadPersistedQueueAsync()
    {
        await ClearQueueItemsOnUiAsync();
        await LoadPersistedQueueAsync();
    }

    /// <summary>
    /// Load persisted queue items from database on startup
    /// </summary>
    private async Task LoadPersistedQueueAsync()
    {
        var stopwatch = Stopwatch.StartNew();
        List<DownloadBatch> batches = [];
        try
        {
            _logger.LogInformation("Loading persisted queue from database...");
            await _downloadService.RecoverRedownloadsAsync();

            var persistedItems = await _queueRepository.GetAllAsync();
            _logger.LogDebug("Retrieved {Count} items from database in {Duration}ms",
                persistedItems.Count(), stopwatch.ElapsedMilliseconds);

            batches = await RestoreBatchesAsync(persistedItems);

            // Reset any "Downloading" items to "Queued" (crash recovery)
            foreach (var dbItem in persistedItems)
            {
                if (dbItem.Status == Models.Data.DownloadStatus.Downloading)
                {
                    _logger.LogWarning(
                        "Found interrupted download on startup: {Title}. Resetting to Queued.",
                        dbItem.Title ?? dbItem.Url);

                    dbItem.Status = Models.Data.DownloadStatus.Queued;
                    await _queueRepository.UpdateAsync(dbItem);
                }

                // Settings → Downloads → "Resume unfinished downloads when the app starts" is off: they wait for the
                // user. New downloads run, and so do recordings, which would miss their stream.
                if (!_settings.AutoResumeEnabled && dbItem.Status == Models.Data.DownloadStatus.Queued && !dbItem.IsLiveRecording)
                {
                    dbItem.Status = Models.Data.DownloadStatus.Paused;
                    await _queueRepository.UpdateAsync(dbItem);
                }

                if (IsHiddenAfterRestart(dbItem))
                    continue;

                var queueItem = MapToDownloadItem(dbItem);
                await _downloadService.FillSourceAsync(queueItem);

                await RunOnUIThreadAsync(() =>
                {
                    QueueItems.Add(queueItem);
                });

                _logger.LogDebug(
                    "Loaded queue item: {Title} ({Status})",
                    queueItem.Title,
                    queueItem.Status);
            }

            stopwatch.Stop();

            _logger.LogPerformance("LoadPersistedQueue", stopwatch.Elapsed, new
            {
                TotalItems = QueueItems.Count,
                QueuedItems = QueueItems.Count(q => q.Status == Models.DownloadStatus.Queued),
                DownloadingItems = QueueItems.Count(q => q.Status == Models.DownloadStatus.Downloading),
                FailedItems = QueueItems.Count(q => q.Status == Models.DownloadStatus.Failed)
            });

            _logger.LogInformation(
                "Loaded {Count} items from persisted queue in {Duration}ms",
                QueueItems.Count, stopwatch.ElapsedMilliseconds);

            ReleaseRestoredBatches(batches);

            // Auto-start queue if there are queued items
            if (!_pausedByUser && QueueItems.Any(q => q.Status == Models.DownloadStatus.Queued))
            {
                _logger.LogInformation("Auto-starting queue processor for {Count} queued items",
                    QueueItems.Count(q => q.Status == Models.DownloadStatus.Queued));
                await StartQueueAsync();
            }
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            ReleaseRestoredBatches(batches);
            _logger.LogError(ex, "Failed to load persisted queue after {Duration}ms", stopwatch.ElapsedMilliseconds);
        }
    }

    public Task AddToQueueAsync(string url, Models.DownloadPriority priority = Models.DownloadPriority.Normal)
        => AddToQueueAsync(url, priority, null);

    public Task AddToQueueAsync(string url, Models.DownloadPriority priority, string? vpnRoute)
        => AddToQueueAsync(url, priority, vpnRoute, null);

    public Task AddToQueueAsync(string url, Models.DownloadPriority priority, string? vpnRoute, int? profileId)
        => AddOneAsync(url, priority, vpnRoute, profileId, batchId: null, downloadSections: null);

    public Task AddToQueueAsync(string url, Models.DownloadPriority priority, string? vpnRoute, int? profileId, string? downloadSections)
        => AddOneAsync(url, priority, vpnRoute, profileId, batchId: null, downloadSections: downloadSections);

    public Task AddToQueueAsync(string url, Models.DownloadPriority priority, string? vpnRoute, int? profileId, string? downloadSections, bool skipLibrary, string? saveFolder)
        => AddOneAsync(url, priority, vpnRoute, profileId, null, downloadSections, skipLibrary, saveFolder);

    public Task AddToQueueAsync(string url, Models.DownloadPriority priority, string? vpnRoute, int? profileId, string? downloadSections,
        bool skipLibrary, string? saveFolder, Models.DownloadChoices choices)
        => AddOneAsync(url, priority, vpnRoute, profileId, null, downloadSections, skipLibrary, saveFolder, choices);

    /// <returns>Whether it was added; false when it is already queued or has no address.</returns>
    private async Task<bool> AddOneAsync(string url, Models.DownloadPriority priority, string? vpnRoute, int? profileId, Guid? batchId, string? downloadSections = null, bool skipLibrary = false, string? saveFolder = null,
        Models.DownloadChoices? choices = null, int? speedLimitKbps = null)
    {
        choices ??= Models.DownloadChoices.None;
        skipLibrary |= choices.Unlisted != null;
        var stopwatch = Stopwatch.StartNew();
        _logger.LogDebug("AddToQueueAsync started: URL={Url}, Priority={Priority}, ProfileId={ProfileId}", url, priority, profileId?.ToString() ?? "none");

        // A video a file scan added can have no address: nothing can download it
        if (string.IsNullOrWhiteSpace(url))
        {
            _logger.LogWarning("Not queued: the video has no address");
            return false;
        }

        await _queueLock.WaitAsync();
        try
        {
            // A video that waits only to be added to the library does not keep it from being downloaded: the download takes
            // its place, or comes beside it when it stays out of the library itself
            var same = QueueItems.Where(q => q.Url == url && q.Status != Models.DownloadStatus.Complete && !q.EndedAsCheckedOnly).ToList();
            var addingOnly = choices.CheckOnly ? null
                : same.FirstOrDefault(q => q.CheckOnly && !IsReserved(q) && q.Status != Models.DownloadStatus.Downloading);
            if (same.FirstOrDefault(q => q != addingOnly) is { } waiting)
            {
                _logger.LogWarning("URL already in queue: {Url}", url);
                // Re-download of a video whose ordinary download does not run, or a name typed for its file or a library
                // folder chosen for it: that one downloads it again, or under that name, or goes into that folder
                var fileName = ChosenFileName.Normalize(choices.FileName);
                if ((choices.IsRedownload || fileName != null || choices.LibraryFolderId != null) && !waiting.SkipLibrary && !waiting.IsLiveRecording && !IsReserved(waiting) &&
                    waiting.Status != Models.DownloadStatus.Downloading)
                {
                    waiting.IsRedownload |= choices.IsRedownload;
                    waiting.FileName = fileName ?? waiting.FileName;
                    if (choices.LibraryFolderId is { } folderId && waiting.LibraryFolderId != folderId)
                    {
                        waiting.LibraryFolderId = folderId;
                        // The folder may have a profile and a route
                        waiting.LibraryDefaults = null;
                        await _downloadService.FillSourceAsync(waiting);
                        _logger.LogInformation("{Url} waits in the queue; it goes into library folder {FolderId}", url, folderId);
                    }

                    await UpdateQueueItemAsync(waiting);
                }

                return false;
            }

            var queueItem = new DownloadItem
            {
                Url = url,
                VpnRoute = vpnRoute,
                ProfileId = profileId,
                SkipLibrary = skipLibrary,
                SaveFolder = saveFolder,
                Unlisted = choices.Unlisted,
                DownloadSections = string.IsNullOrWhiteSpace(downloadSections) ? null : downloadSections.Trim(),
                IsTemporary = choices.IsTemporary && !skipLibrary,
                FormatSelector = string.IsNullOrWhiteSpace(choices.FormatSelector) ? null : choices.FormatSelector.Trim(),
                SubtitleLanguages = string.IsNullOrWhiteSpace(choices.SubtitleLanguages) ? null : choices.SubtitleLanguages.Trim(),
                AutoSubtitles = choices.AutoSubtitles,
                FileName = ChosenFileName.Normalize(choices.FileName),
                CustomDownloadId = string.IsNullOrWhiteSpace(choices.CustomDownloadId) ? null : choices.CustomDownloadId,
                IsRedownload = choices.IsRedownload && !skipLibrary,
                CheckOnly = choices.CheckOnly && !skipLibrary,
                LibraryFolderId = skipLibrary ? null : choices.LibraryFolderId ?? addingOnly?.LibraryFolderId,
                BatchId = batchId,
                SpeedLimitKbps = speedLimitKbps is > 0 ? speedLimitKbps : null,
                Domain = ExtractDomain(url),
                Status = Models.DownloadStatus.Queued,
                Priority = priority,
                QueuedDate = DateTime.UtcNow,
                ProgressInfo = "Queued"
            };

            await _downloadService.FillSourceAsync(queueItem);

            // Persist to database
            var dbItem = await PersistQueueItemAsync(queueItem);
            queueItem.DatabaseId = dbItem.Id;
            _logger.LogDebug("Queue item persisted to database: QueueId={QueueId}, DatabaseId={DatabaseId}",
                queueItem.QueueId, dbItem.Id);

            var place = -1;
            await RunOnUIThreadAsync(() =>
            {
                if (addingOnly != null && !skipLibrary)
                    place = QueueItems.IndexOf(addingOnly);
                if (place < 0)
                    QueueItems.Add(queueItem);
                else
                    QueueItems[place] = queueItem;
            });
            if (place >= 0)
            {
                if (await _queueRepository.GetByQueueIdAsync(addingOnly!.QueueId) is { } replaced)
                    await _queueRepository.DeleteAsync(replaced.Id);
                await ReorderQueuePositionsAsync();
                _logger.LogInformation("{Url} was waiting only to be added to the library; it is downloaded instead", url);
            }

            stopwatch.Stop();

            _logger.LogPerformance("AddToQueue", stopwatch.Elapsed, new
            {
                Url = url,
                Priority = priority,
                Position = dbItem.QueuePosition,
                TotalQueueSize = QueueItems.Count
            });

            _logger.LogInformation(
                "Added to queue: {Url} (Priority: {Priority}, Position: {Position}, Profile: {Profile}, Duration={Duration}ms)",
                url,
                priority,
                dbItem.QueuePosition,
                profileId == null ? "settings" : $"{queueItem.ProfileName ?? "(not found)"} ({profileId})",
                stopwatch.ElapsedMilliseconds);
            if (!choices.IsEmpty)
                _logger.LogInformation("Picked for {Url}: Temporary={Temporary}, Format={Format}, Subtitles={Subtitles}, Auto={Auto}, FileName={FileName}, CustomDownload={CustomDownload}",
                    url, queueItem.IsTemporary, queueItem.FormatSelector ?? "(profile)", queueItem.SubtitleLanguages ?? "(profile)",
                    queueItem.AutoSubtitles, queueItem.FileName ?? "(usual)", queueItem.CustomDownloadId ?? "(none)");

            // Start processing if not already running, unless the user paused everything
            if (!_isProcessing && !_pausedByUser)
            {
                _logger.LogDebug("Starting queue processor");
                await StartQueueAsync();
            }

            return true;
        }
        finally
        {
            _queueLock.Release();
        }
    }

    // ===== Batches: videos queued together, stopped as a whole at a limit =====

    private readonly ConcurrentDictionary<Guid, DownloadBatch> _batches = new();
    private readonly SemaphoreSlim _batchCheck = new(1, 1);

    /// <summary>The clock for batch time limits; tests set their own.</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    public Task<DownloadBatch> AddBatchToQueueAsync(IReadOnlyList<string> urls, string? vpnRoute, BatchLimits limits) =>
        AddBatchToQueueAsync(urls.Select(url => new PendingDownload(url, vpnRoute, null)).ToList(), limits);

    public Task<DownloadBatch> AddBatchToQueueAsync(IReadOnlyList<PendingDownload> items, BatchLimits limits) =>
        AddBatchToQueueAsync(items, limits, _ => Task.CompletedTask);

    public async Task<DownloadBatch> AddBatchToQueueAsync(IReadOnlyList<PendingDownload> items, BatchLimits limits, Func<DownloadBatch, Task> addFirst)
    {
        var batch = await OpenBatchAsync(limits, UtcNow());
        try
        {
            await addFirst(batch);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not queue the recordings of batch {BatchId}", batch.Id);
        }

        await AddToBatchAsync(batch, items);
        await CloseBatchAsync(batch);
        return batch;
    }

    public async Task<DownloadBatch> OpenBatchAsync(BatchLimits limits, DateTime startedUtc)
    {
        var batch = new DownloadBatch(limits, startedUtc) { IsQueueing = true };
        _batches[batch.Id] = batch;
        _logger.LogInformation("Batch started: BatchId={BatchId}, Limits={Limits}, Running={Running}",
            batch.Id, limits.Describe(), limits.DescribeRunning());
        await SaveBatchAsync(batch);
        return batch;
    }

    public async Task AddToBatchAsync(DownloadBatch batch, IReadOnlyList<PendingDownload> items)
    {
        var limits = batch.Limits;
        // One at a time, because the queue's database work must not overlap
        foreach (var item in items)
        {
            try
            {
                if (await AddOneAsync(item.Url, item.Priority ?? limits.Priority, item.VpnRoute, item.ProfileId, batch.Id,
                        choices: item.Unlisted == null ? item.Choices : (item.Choices ?? Models.DownloadChoices.None) with { Unlisted = item.Unlisted },
                        speedLimitKbps: limits.SpeedLimitKbps))
                    batch.Queued++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Could not queue {Url} of batch {BatchId}: {Error}", item.Url, batch.Id, ex.Message);
            }
        }

        _logger.LogInformation("Batch {BatchId}: {Count} more videos, {Queued} queued in all", batch.Id, items.Count, batch.Queued);
    }

    public async Task CloseBatchAsync(DownloadBatch batch)
    {
        batch.IsQueueing = false;
        await EnforceBatchLimitsAsync();
    }

    public string? LimitReached(DownloadBatch batch) =>
        BatchLimiter.Reached(batch.Limits, ItemsOf(batch.Id), batch.StartedUtc, UtcNow(), batch.NotListed);

    private List<DownloadItem> ItemsOf(Guid batchId) => QueueItems.ToList().Where(q => q.BatchId == batchId).ToList();

    // A worker owns a slot while it waits for a terminal, before its status changes to Downloading.
    private bool IsReserved(DownloadItem item) => _activeDownloads.ContainsKey(item.QueueId);

    /// <summary>
    /// Stops every batch that reached a limit: its waiting videos are taken off the queue and its Stopped event fires
    /// once. Batches with nothing left to do are forgotten. Called when a download ends and by the queue's loop.
    /// </summary>
    internal async Task EnforceBatchLimitsAsync()
    {
        if (_batches.IsEmpty || !await _batchCheck.WaitAsync(0))
            return;

        try
        {
            foreach (var batch in _batches.Values)
            {
                // An empty or completed prefix is not the whole batch. Keep tracking it until all
                // inserts finish so the stop includes every waiting video, including later arrivals.
                if (batch.IsQueueing)
                    continue;

                var items = ItemsOf(batch.Id);
                var reason = BatchLimiter.Reached(batch.Limits, items, batch.StartedUtc, UtcNow(), batch.NotListed);
                if (reason == null)
                {
                    if (!items.Any(i => i.Status is Models.DownloadStatus.Queued or Models.DownloadStatus.Downloading or Models.DownloadStatus.Paused))
                    {
                        await ForgetBatchAsync(batch);
                        _logger.LogDebug("Batch {BatchId} finished within its limits", batch.Id);
                    }

                    continue;
                }

                // A worker may still return its item to the queue if no terminal is available.
                // Wait for that decision before taking the remaining items off the queue.
                var waiting = BatchLimiter.Waiting(items);
                if (waiting.Any(IsReserved) || !batch.TryBeginStop())
                    continue;

                foreach (var item in waiting)
                {
                    await RemoveFromQueueAsync(item.QueueId);
                }

                await ForgetBatchAsync(batch);
                var stop = new BatchStop(reason, batch.NotListed.Videos + items.Count(i => i.Status == Models.DownloadStatus.Complete), waiting.Select(i => i.Url).ToList());
                _logger.LogInformation("Batch {BatchId} stopped at its limit ({Reason}): {Downloaded} downloaded, {Removed} waiting videos taken off the queue",
                    batch.Id, reason, stop.Downloaded, stop.RemovedUrls.Count);
                try
                {
                    batch.MarkStopped(stop);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error telling batch {BatchId}'s operation that it stopped", batch.Id);
                }
            }
        }
        finally
        {
            _batchCheck.Release();
        }
    }

    public async Task AddBatchToQueueAsync(
        IEnumerable<string> urls,
        Models.DownloadPriority priority = Models.DownloadPriority.Normal)
    {
        foreach (var url in urls)
        {
            await AddToQueueAsync(url, priority);
        }
    }

    public async Task RemoveFromQueueAsync(Guid queueId)
    {
        await _queueLock.WaitAsync();
        try
        {
            var item = QueueItems.FirstOrDefault(q => q.QueueId == queueId);
            if (item == null) return;

            // Cancel if downloading, or about to
            if (item.Status == Models.DownloadStatus.Downloading || IsReserved(item))
            {
                await CancelDownloadAsync(queueId);
            }

            await RunOnUIThreadAsync(() =>
            {
                QueueItems.Remove(item);
            });

            // Remove from database
            var dbItem = await _queueRepository.GetByQueueIdAsync(queueId);
            if (dbItem != null)
            {
                await _queueRepository.DeleteAsync(dbItem.Id);
            }

            await KeepCountedAsync(item);
            _logger.LogInformation("Removed from queue: {Url}", item.Url);
        }
        finally
        {
            _queueLock.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<bool> RemoveEndedAsync(string url)
    {
        var ended = QueueItems.ToList()
            .Where(q => q.Url == url && q.Status is Models.DownloadStatus.Failed or Models.DownloadStatus.Cancelled && !IsReserved(q))
            .ToList();
        foreach (var item in ended)
            await RemoveFromQueueAsync(item.QueueId);
        return ended.Count > 0;
    }

    public async Task RemoveBatchFromQueueAsync(IEnumerable<Guid> queueIds)
    {
        foreach (var queueId in queueIds)
        {
            await RemoveFromQueueAsync(queueId);
        }
    }

    /// <summary>How long removing a video waits for its stopped download to end.</summary>
    private static readonly TimeSpan StoppedDownloadTimeout = TimeSpan.FromSeconds(10);

    public async Task<int> RemoveVideosFromQueueAsync(IReadOnlyCollection<string> urls)
    {
        if (urls.Count == 0)
            return 0;

        var wanted = urls.ToHashSet(StringComparer.Ordinal);
        List<DownloadItem> items;
        // No download starts while the lock is held, so an item is either still waiting or already in _activeDownloads
        await _queueLock.WaitAsync();
        try
        {
            items = QueueItems.ToList()
                .Where(q => !q.SkipLibrary && q.Status != Models.DownloadStatus.Complete && wanted.Contains(q.Url))
                .Where(q => !(q.CanStopRecording && !q.IsWaitingForStream))
                .ToList();
            foreach (var item in items)
            {
                if (IsReserved(item) || item.Status == Models.DownloadStatus.Downloading)
                    await CancelDownloadAsync(item.QueueId);
                await RunOnUIThreadAsync(() => QueueItems.Remove(item));
                var dbItem = await _queueRepository.GetByQueueIdAsync(item.QueueId);
                if (dbItem != null)
                    await _queueRepository.DeleteAsync(dbItem.Id);
                _logger.LogInformation("Removed from queue because its video leaves the library: {Url}", item.Url);
            }
        }
        finally
        {
            _queueLock.Release();
        }

        // A stopped download still writes to its video for a moment
        var deadline = DateTime.UtcNow + StoppedDownloadTimeout;
        while (items.Any(IsReserved) && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        foreach (var item in items.Where(IsReserved))
            _logger.LogWarning("The download of a removed video is still ending: {Url}", item.Url);

        return items.Count;
    }

    public async Task ClearCompletedAsync()
    {
        await _queueLock.WaitAsync();
        try
        {
            var completedItems = QueueItems
                .Where(q => q.Status == Models.DownloadStatus.Complete)
                .ToList();

            foreach (var item in completedItems)
            {
                await RunOnUIThreadAsync(() =>
                {
                    QueueItems.Remove(item);
                });

                var dbItem = await _queueRepository.GetByQueueIdAsync(item.QueueId);
                if (dbItem != null)
                {
                    await _queueRepository.DeleteAsync(dbItem.Id);
                }

                await KeepCountedAsync(item);
            }

            _logger.LogInformation("Cleared {Count} completed items", completedItems.Count);
        }
        finally
        {
            _queueLock.Release();
        }
    }

    /// <summary>
    /// Stop yt-dlp without waiting for it. Ending a process can take long, and the window must not freeze meanwhile.
    /// </summary>
    private static Task StopProcess(DownloadItem item) => item.CancellationTokenSource?.CancelAsync() ?? Task.CompletedTask;

    public async Task ClearAllAsync()
    {
        // Stop starting downloads first: otherwise each stopped download frees a slot that the next item takes,
        // and those keep running (and keep their slots) after they leave the list
        _queueCts?.Cancel();
        _isProcessing = false;

        var running = QueueItems.Where(q => q.Status == Models.DownloadStatus.Downloading)
            .Concat(_activeDownloads.Values)
            .DistinctBy(q => q.QueueId)
            .ToList();
        foreach (var item in running)
        {
            _logger.LogInformation("Stopping download because the queue is cleared: {Url}", item.Url);
            await CancelDownloadAsync(item.QueueId);
        }

        // Wait for the stopped downloads to end and give back their slots
        var timeout = Task.Delay(TimeSpan.FromSeconds(10));
        while (_activeDownloads.Count > 0 && !timeout.IsCompleted)
        {
            await Task.Delay(100);
        }

        if (_activeDownloads.Count > 0)
        {
            _logger.LogWarning("Clearing the queue while {Count} downloads are still ending", _activeDownloads.Count);
        }

        await _queueLock.WaitAsync();
        try
        {
            await RunOnUIThreadAsync(() =>
            {
                QueueItems.Clear();
            });

            // Clear database
            var allItems = await _queueRepository.GetAllAsync();
            foreach (var item in allItems)
            {
                await _queueRepository.DeleteAsync(item.Id);
            }

            _logger.LogInformation("Cleared entire queue");
        }
        finally
        {
            _queueLock.Release();
        }
    }

    /// <summary>
    /// Set by Pause all and Stop queue: new and queued downloads wait until the user resumes, instead of starting the
    /// queue again or taking the slots the paused downloads freed. Cleared by Resume all, Start queue, or resuming or retrying a download.
    /// </summary>
    private volatile bool _pausedByUser;

    /// <inheritdoc/>
    public bool IsPausedByUser => _pausedByUser;

    /// <inheritdoc/>
    public event EventHandler? PausedByUserChanged;

    private void SetPausedByUser(bool paused)
    {
        if (_pausedByUser == paused)
            return;

        _pausedByUser = paused;
        _logger.LogInformation("Queue held: {Held}", paused);
        PausedByUserChanged?.Invoke(this, EventArgs.Empty);
    }

    private int _pausedForDiskSpace;

    /// <inheritdoc/>
    public bool IsPausedForDiskSpace => Volatile.Read(ref _pausedForDiskSpace) == 1;

    /// <inheritdoc/>
    public event EventHandler<string>? PausedForDiskSpace;

    /// <summary>
    /// A download found its drive below the free-space limit: hold the queue (running downloads finish) and tell the
    /// user once, until Resume all or Start queue.
    /// </summary>
    internal void PauseForDiskSpace(DownloadItem item) => PauseForDiskSpace(item, item.ErrorMessage);

    private void PauseForDiskSpace(DownloadItem item, string reason)
    {
        if (Interlocked.Exchange(ref _pausedForDiskSpace, 1) == 1)
            return;

        SetPausedByUser(true);
        _queueCts?.Cancel();
        _isProcessing = false;
        _logger.LogWarning("Queue paused for disk space: QueueId={QueueId}, Url={Url}, Reason={Reason}",
            item.QueueId, item.Url, reason);
        PausedForDiskSpace?.Invoke(this, reason);
    }

    public async Task StartQueueAsync()
    {
        SetPausedByUser(false);
        Interlocked.Exchange(ref _pausedForDiskSpace, 0);
        if (_isProcessing)
        {
            _logger.LogDebug("Queue already processing");
            return;
        }

        _isProcessing = true;
        _queueCts = new CancellationTokenSource();

        _logger.LogInformation("Starting queue processor (MaxConcurrent: {Max})", MaxConcurrentDownloads);

        // Start background queue processor
        _ = Task.Run(async () => await ProcessQueueAsync(_queueCts.Token));
    }

    public async Task StopQueueAsync()
    {
        // Also when nothing runs: a video that a check finds later must not start the queue
        SetPausedByUser(true);
        if (!_isProcessing)
            return;

        _logger.LogInformation("Stopping queue processor");

        _queueCts?.Cancel();
        _isProcessing = false;

        // Wait for active downloads to finish or timeout
        var timeout = Task.Delay(TimeSpan.FromSeconds(10));
        while (_activeDownloads.Count > 0 && !timeout.IsCompleted)
        {
            await Task.Delay(100);
        }

        _logger.LogInformation("Queue processor stopped");
    }

    public async Task ShutdownAsync()
    {
        _isShuttingDown = true;
        _queueCts?.Cancel();
        _isProcessing = false;

        var active = QueueItems.Where(q => q.Status == Models.DownloadStatus.Downloading).ToList();
        _logger.LogInformation("Stopping {Count} downloads because the application closes", active.Count);

        var stopping = new List<Task>();
        foreach (var item in active)
        {
            item.Status = Models.DownloadStatus.Queued;
            stopping.Add(StopProcess(item));
        }

        await Task.WhenAny(Task.WhenAll(stopping), Task.Delay(ShutdownTimeout)).ConfigureAwait(false);

        var deadline = DateTime.UtcNow + ShutdownTimeout;
        while (_activeDownloads.Count > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50).ConfigureAwait(false);
        }
    }

    public async Task PauseDownloadAsync(Guid queueId)
    {
        var item = QueueItems.FirstOrDefault(q => q.QueueId == queueId);
        if (item == null) return;

        if (item.Status == Models.DownloadStatus.Downloading)
        {
            // The status comes first: the download looks at it to know why it is stopped
            item.Status = Models.DownloadStatus.Paused;
            item.ProgressInfo = "Paused";
            _ = StopProcess(item);

            await UpdateQueueItemAsync(item);

            _logger.LogInformation("Paused download: {Url}", item.Url);
        }
    }

    public async Task ResumeDownloadAsync(Guid queueId)
    {
        var item = QueueItems.FirstOrDefault(q => q.QueueId == queueId);
        if (item == null) return;

        if (item.Status == Models.DownloadStatus.Paused)
        {
            item.Status = Models.DownloadStatus.Queued;
            item.ProgressInfo = "Queued";

            await UpdateQueueItemAsync(item);

            _logger.LogInformation("Resumed download: {Url}", item.Url);

            // Start or trigger queue processing
            if (!_isProcessing)
            {
                _logger.LogDebug("Starting queue processor for resume");
                await StartQueueAsync();
            }
            else
            {
                _ = ProcessNextDownloadAsync();
            }
        }
    }

    public async Task PauseAllAsync()
    {
        _logger.LogInformation("Pausing all active downloads and holding the queue");

        // Stop starting new downloads first; otherwise each paused download frees a slot for the next one
        SetPausedByUser(true);
        _queueCts?.Cancel();
        _isProcessing = false;

        var activeItems = QueueItems
            .Where(q => q.Status == Models.DownloadStatus.Downloading)
            .ToList();

        foreach (var item in activeItems)
        {
            await PauseDownloadAsync(item.QueueId);
        }

        _logger.LogInformation("Paused {Count} downloads", activeItems.Count);
    }

    public async Task ResumeAllAsync()
    {
        _logger.LogInformation("Resuming all paused downloads");
        SetPausedByUser(false);

        var pausedItems = QueueItems
            .Where(q => q.Status == Models.DownloadStatus.Paused)
            .ToList();

        foreach (var item in pausedItems)
        {
            await ResumeDownloadAsync(item.QueueId);
        }

        _logger.LogInformation("Resumed {Count} downloads", pausedItems.Count);

        // Downloads stopped by a full drive try again: each one checks the free space before it starts
        Interlocked.Exchange(ref _pausedForDiskSpace, 0);
        var lowSpace = QueueItems
            .Where(q => q.Status == Models.DownloadStatus.Failed && q.ErrorType == YtDlpErrorType.InsufficientDiskSpace)
            .ToList();
        if (lowSpace.Count > 0)
        {
            _logger.LogInformation("Resume all: checking {Count} downloads stopped for disk space again", lowSpace.Count);
            foreach (var item in lowSpace)
            {
                await RetryDownloadAsync(item.QueueId);
            }
        }

        // Queued downloads held by Pause all start again too
        if (!_isProcessing && QueueItems.Any(q => q.Status == Models.DownloadStatus.Queued))
            await StartQueueAsync();
    }

    public async Task CancelDownloadAsync(Guid queueId)
    {
        var item = QueueItems.FirstOrDefault(q => q.QueueId == queueId);
        if (item == null) return;

        if (item.Status == Models.DownloadStatus.Downloading ||
            item.Status == Models.DownloadStatus.Queued ||
            item.Status == Models.DownloadStatus.Paused)
        {
            item.CheckedOnly = false;
            item.Status = Models.DownloadStatus.Cancelled;
            item.ProgressInfo = "Cancelled";
            _ = StopProcess(item);

            await UpdateQueueItemAsync(item);

            _logger.LogInformation("Cancelled download: {Url}", item.Url);
            // A running one says so itself once it has stopped
            if (!IsReserved(item))
                RaiseDownloadEnded(item);
        }
    }

    public async Task RetryDownloadAsync(Guid queueId)
    {
        var item = QueueItems.FirstOrDefault(q => q.QueueId == queueId);
        if (item == null) return;

        if (item.Status == Models.DownloadStatus.Failed || item.Status == Models.DownloadStatus.Cancelled)
        {
            item.Status = Models.DownloadStatus.Queued;
            item.Progress = 0;
            item.ProgressInfo = "Queued";
            item.ErrorMessage = string.Empty;
            item.RetryCount++;
            item.StopRecordingRequested = false;
            item.NextRetryAt = null; // Clear retry backoff for manual retry

            await UpdateQueueItemAsync(item);

            _logger.LogInformation("Retrying download: {Url} (Attempt {Count})", item.Url, item.RetryCount);

            // Start or trigger queue processing
            if (!_isProcessing)
            {
                _logger.LogDebug("Starting queue processor for retry");
                await StartQueueAsync();
            }
            else
            {
                _ = ProcessNextDownloadAsync();
            }
        }
    }

    public async Task RetryAllFailedAsync()
    {
        var failedItems = QueueItems
            .Where(q => q.Status == Models.DownloadStatus.Failed)
            .ToList();

        foreach (var item in failedItems)
        {
            await RetryDownloadAsync(item.QueueId);
        }

        _logger.LogInformation("Retrying {Count} failed downloads", failedItems.Count);
    }

    public async Task SetPriorityAsync(Guid queueId, Models.DownloadPriority priority)
    {
        var item = QueueItems.FirstOrDefault(q => q.QueueId == queueId);
        if (item == null) return;

        item.Priority = priority;
        await UpdateQueueItemAsync(item);

        _logger.LogInformation("Set priority: {Url} -> {Priority}", item.Url, priority);
    }

    public async Task MoveToTopAsync(Guid queueId)
    {
        await _queueLock.WaitAsync();
        try
        {
            var item = QueueItems.FirstOrDefault(q => q.QueueId == queueId);
            if (item == null) return;

            var index = QueueItems.IndexOf(item);
            if (index > 0)
            {
                await RunOnUIThreadAsync(() =>
                {
                    QueueItems.Move(index, 0);
                });
                await ReorderQueuePositionsAsync();
            }
        }
        finally
        {
            _queueLock.Release();
        }
    }

    public async Task MoveToBottomAsync(Guid queueId)
    {
        await _queueLock.WaitAsync();
        try
        {
            var item = QueueItems.FirstOrDefault(q => q.QueueId == queueId);
            if (item == null) return;

            var index = QueueItems.IndexOf(item);
            if (index < QueueItems.Count - 1)
            {
                await RunOnUIThreadAsync(() =>
                {
                    QueueItems.Move(index, QueueItems.Count - 1);
                });
                await ReorderQueuePositionsAsync();
            }
        }
        finally
        {
            _queueLock.Release();
        }
    }

    public async Task MoveUpAsync(Guid queueId)
    {
        await _queueLock.WaitAsync();
        try
        {
            var item = QueueItems.FirstOrDefault(q => q.QueueId == queueId);
            if (item == null) return;

            var index = QueueItems.IndexOf(item);
            if (index > 0)
            {
                await RunOnUIThreadAsync(() =>
                {
                    QueueItems.Move(index, index - 1);
                });
                await ReorderQueuePositionsAsync();
            }
        }
        finally
        {
            _queueLock.Release();
        }
    }

    public async Task MoveDownAsync(Guid queueId)
    {
        await _queueLock.WaitAsync();
        try
        {
            var item = QueueItems.FirstOrDefault(q => q.QueueId == queueId);
            if (item == null) return;

            var index = QueueItems.IndexOf(item);
            if (index < QueueItems.Count - 1)
            {
                await RunOnUIThreadAsync(() =>
                {
                    QueueItems.Move(index, index + 1);
                });
                await ReorderQueuePositionsAsync();
            }
        }
        finally
        {
            _queueLock.Release();
        }
    }

    public async Task ReorderQueueAsync(Guid queueId, int newPosition)
    {
        await _queueLock.WaitAsync();
        try
        {
            var item = QueueItems.FirstOrDefault(q => q.QueueId == queueId);
            if (item == null) return;

            var currentIndex = QueueItems.IndexOf(item);
            if (currentIndex != newPosition && newPosition >= 0 && newPosition < QueueItems.Count)
            {
                await RunOnUIThreadAsync(() =>
                {
                    QueueItems.Move(currentIndex, newPosition);
                });
                await ReorderQueuePositionsAsync();
            }
        }
        finally
        {
            _queueLock.Release();
        }
    }

    public async Task<DownloadQueueStatistics> GetStatisticsAsync()
    {
        // Statistics can be requested while another producer is adding a download.
        List<DownloadItem> items;
        await _queueLock.WaitAsync();
        try
        {
            items = QueueItems.ToList();
        }
        finally
        {
            _queueLock.Release();
        }

        // Get per-domain queue counts
        var domainQueueCounts = items
            .Where(q => q.Status == Models.DownloadStatus.Queued && !string.IsNullOrEmpty(q.Domain))
            .GroupBy(q => q.Domain)
            .ToDictionary(g => g.Key, g => g.Count());

        return new DownloadQueueStatistics
        {
            TotalItems = items.Count,
            QueuedItems = items.Count(q => q.Status == Models.DownloadStatus.Queued),
            ActiveItems = items.Count(q => q.Status == Models.DownloadStatus.Downloading),
            CompletedItems = items.Count(q => q.Status == Models.DownloadStatus.Complete),
            FailedItems = items.Count(q => q.Status == Models.DownloadStatus.Failed),
            PausedItems = items.Count(q => q.Status == Models.DownloadStatus.Paused),
            TotalDownloadedBytes = items.Sum(q => q.DownloadedBytes),
            TotalFileSizeBytes = items.Sum(q => q.FileSizeBytes),
            TotalSpeed = items.Where(q => q.Status == Models.DownloadStatus.Downloading).Sum(q => q.DownloadSpeedBytesPerSecond),
            DomainStatistics = _throttleService.GetDomainStatistics(),
            ActiveDomains = _throttleService.GetActiveDownloadDomains(),
            DomainQueueCounts = domainQueueCounts
        };
    }

    private async Task ProcessQueueAsync(CancellationToken cancellationToken)
    {
        _logger.LogDebug("Queue processor started");

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await ProcessNextDownloadAsync();
                await Task.Delay(1000, cancellationToken); // Check every second
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in queue processor");
                await Task.Delay(5000, cancellationToken); // Wait before retry
            }
        }

        _logger.LogDebug("Queue processor stopped");
    }

    // The number of downloads at once last used, to log when the timed limits change it
    private int _lastDownloadsAtOnce;

    /// <summary>
    /// How many downloads run at once now: <see cref="MaxConcurrentDownloads"/>, or the number of the timed limits
    /// of Settings → Network during their hours. Logged when it changes.
    /// </summary>
    internal int DownloadsAtOnceNow(DateTime? now = null)
    {
        var usual = Math.Max(1, MaxConcurrentDownloads);
        var current = Math.Max(1, _settings.Bandwidth?.MaxDownloadsAt(usual, now ?? DateTime.Now) ?? usual);
        var last = Interlocked.Exchange(ref _lastDownloadsAtOnce, current);
        if (last != current && (last != 0 || current != usual))
        {
            _logger.LogInformation("Downloads at once: {Count} ({Why})", current,
                current == usual ? "the usual number" : "timed limits of Settings → Network");
            TerminalService.Instance.EnsureSlots(current);
        }

        return current;
    }

    /// <summary>The longest pause between downloads that is waited for with the queue's lock held.</summary>
    private static readonly TimeSpan ShortPause = TimeSpan.FromMilliseconds(250);

    private async Task ProcessNextDownloadAsync()
    {
        if (_isShuttingDown)
        {
            return;
        }

        // A download that just ended, or the passing time, may have reached a batch's limit
        await EnforceBatchLimitsAsync();

        // Stopped, paused or cleared: a download that ends does not start the next one
        if (!_isProcessing)
            return;

        // Recordings run beside downloads, with their own limit
        var maxRecordings = Math.Max(1, _settings.Livestreams?.MaxConcurrentRecordings ?? LivestreamSettings.DefaultMaxConcurrentRecordings);
        var slots = DownloadSlots.Count(_activeDownloads.Values, DownloadsAtOnceNow(), maxRecordings);
        if (!slots.Download && !slots.Recording)
            return;

        await _queueLock.WaitAsync();
        try
        {
            if (!_isProcessing) return;
            // Get queued items sorted by priority, then in the order of the list, and intelligent domain spreading
            // Filter out items that are waiting for retry
            var now = DateTime.UtcNow;
            var heldBatches = HeldBatches();
            var queuedItems = QueueItems
                .Where(q => q.Status == Models.DownloadStatus.Queued)
                .Where(q => !_activeDownloads.ContainsKey(q.QueueId))
                .Where(q => !q.NextRetryAt.HasValue || q.NextRetryAt.Value <= now)
                .Where(q => q.IsLiveRecording || !IsRateLimited(q.Domain, now))
                .Where(q => q.BatchId is not Guid batchId || !heldBatches.Contains(batchId))
                .OrderByDescending(q => q.Priority)
                .ToList();

            if (!queuedItems.Any())
            {
                if (_activeDownloads.IsEmpty && !QueueItems.Any(q => q.Status == Models.DownloadStatus.Queued))
                    Sessions.QueueIdle();
                return;
            }

            // A recording does not wait for a site's download slots: it would block the queue for hours
            var recording = slots.Recording ? queuedItems.FirstOrDefault(q => q.IsLiveRecording) : null;
            if (recording != null)
            {
                _logger.LogInformation("Starting recording: QueueId={QueueId}, URL={Url}, Waiting={Waiting}",
                    recording.QueueId, recording.Url, recording.IsWaitingForStream);
                recording.CancellationTokenSource = new CancellationTokenSource();
                _activeDownloads[recording.QueueId] = recording;
                _ = Task.Run(async () => await DownloadItemAsync(recording));
                return;
            }

            queuedItems = queuedItems.Where(q => !q.IsLiveRecording).ToList();
            if (!slots.Download || queuedItems.Count == 0)
                return;

            // A download failed a moment ago and Settings → Downloads waits after a failure
            if (now < _noStartsBefore)
                return;

            // The pause between downloads: a short one is waited for when the slot is taken, a longer one by the
            // queue's loop, so that nobody waits for the queue's lock meanwhile
            if (_throttleService.RemainingPause > ShortPause)
                return;

            // The queue's loop comes back every second, so nobody waits for the queue's lock during an update
            if (BeforeDownloads.MustWait(_settings.Update?.UpdateYtDlpBeforeDownloads == true, _activeDownloads.IsEmpty))
                return;

            // Try to find an item that can be started (respects per-domain limits)
            DownloadItem? nextItem = null;
            foreach (var item in queuedItems)
            {
                // Check if domain has capacity
                if (!_throttleService.IsDomainAtLimit(item.Domain))
                {
                    nextItem = item;
                    break;
                }
            }

            // If no item can be started due to domain limits, try least-loaded domain
            if (nextItem == null)
            {
                var domainStats = _throttleService.GetDomainStatistics();
                nextItem = queuedItems
                    .OrderBy(q => domainStats.ContainsKey(q.Domain) ? domainStats[q.Domain] : 0)
                    .ThenByDescending(q => q.Priority)
                    .FirstOrDefault();

                if (nextItem != null && _throttleService.IsDomainAtLimit(nextItem.Domain))
                {
                    _logger.LogDebug("All domains at limit, waiting for slot to free up");
                    return;
                }
            }

            if (nextItem == null)
                return;

            // Try to acquire throttle slot
            var acquired = await _throttleService.TryAcquireSlotAsync(nextItem.Domain, nextItem.QueueId);
            if (!acquired)
            {
                _logger.LogDebug(
                    "Could not acquire throttle slot: Domain={Domain}, QueueId={QueueId}",
                    nextItem.Domain,
                    nextItem.QueueId);
                return;
            }

            // Reserve it first: whoever cancels it from now on stops it with its token
            nextItem.CancellationTokenSource = new CancellationTokenSource();
            _activeDownloads[nextItem.QueueId] = nextItem;

            // Cancelled, or the queue was paused, while the slot was being taken
            if (nextItem.Status != Models.DownloadStatus.Queued || !_isProcessing || _isShuttingDown)
            {
                _logger.LogInformation("Not starting {Url}: it was cancelled or the queue was stopped meanwhile", nextItem.Url);
                _activeDownloads.TryRemove(nextItem.QueueId, out _);
                await _throttleService.ReleaseSlotAsync(nextItem.Domain, nextItem.QueueId);
                return;
            }

            // Start download
            Sessions.DownloadStarting(DateTime.UtcNow);

            _ = Task.Run(async () => await DownloadItemAsync(nextItem));
        }
        finally
        {
            _queueLock.Release();
        }
    }

    internal Func<string, Task<TerminalInstance?>> AcquireTerminalAsync { get; init; } =
        TerminalService.Instance.AcquireTerminalAsync;

    /// <summary>
    /// Replaces Settings → Downloads' wait before the first automatic retry of a failed download (tests); it doubles
    /// for each next one. Null uses the setting (<see cref="FailedDownloadRetries"/>).
    /// </summary>
    internal TimeSpan? RetryDelay { get; init; }

    // No new download starts before this time: a download failed and Settings → Downloads waits after a failure
    private DateTime _noStartsBefore = DateTime.MinValue;

    // Sites that limited downloads (HTTP 429): no new download from them starts before the time
    private readonly ConcurrentDictionary<string, DateTime> _rateLimitedUntil = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When the next download may start after failures and rate limits; for tests and the log.</summary>
    internal DateTime NoStartsBefore => _noStartsBefore;

    /// <summary>Whether a site's downloads wait because it limited downloads (HTTP 429).</summary>
    internal bool IsRateLimited(string? domain, DateTime now) =>
        !string.IsNullOrEmpty(domain) && _rateLimitedUntil.TryGetValue(domain, out var until) && until > now;

    /// <summary>After a failed download, no new one starts for the wait Settings → Downloads sets (0: no wait).</summary>
    internal void HoldStartsAfterFailure(DownloadItem item)
    {
        var wait = FailedDownloadRetries.WaitAfterFailure(_settings.Pacing);
        if (wait <= TimeSpan.Zero)
            return;
        var until = DateTime.UtcNow + wait;
        if (until > _noStartsBefore)
            _noStartsBefore = until;
        _logger.LogInformation("Download failed; the next download starts in {Seconds}s at the earliest (Settings → Downloads → wait after a failed download): QueueId={QueueId}",
            (int)wait.TotalSeconds, item.QueueId);
    }

    private async Task DownloadItemAsync(DownloadItem item)
    {
        var stopwatch = Stopwatch.StartNew();
        _logger.LogDebug("DownloadItemAsync started: QueueId={QueueId}, URL={Url}, Priority={Priority}",
            item.QueueId, item.Url, item.Priority);

        // Acquire terminal slot for this download
        var terminal = await AcquireTerminalAsync(DownloadService.GetInitialTerminalTitle(item))
                       ?? StandaloneRecordingTerminal(item);
        if (item.CancellationTokenSource is { IsCancellationRequested: true } || _pausedByUser)
        {
            // Cancelled, or everything was paused, before it started: it keeps the status it has
            _logger.LogInformation("Download stopped before it started: {Url}, Status={Status}", item.Url, item.Status);
            if (terminal != null)
                TerminalService.Instance.ReleaseTerminal(terminal, false);
            if (!item.IsLiveRecording)
                await _throttleService.ReleaseSlotAsync(item.Domain, item.QueueId);
            _activeDownloads.TryRemove(item.QueueId, out _);
            _ = ProcessNextDownloadAsync();
            return;
        }

        if (terminal == null)
        {
            // No terminal available - apply exponential backoff to prevent spam
            var retryDelay = Math.Min(1000 * Math.Pow(2, item.RetryCount), 30000); // Max 30s
            item.NextRetryAt = DateTime.UtcNow.AddMilliseconds(retryDelay);
            item.Status = Models.DownloadStatus.Queued;
            item.ProgressInfo = $"Waiting for terminal slot (retry in {retryDelay / 1000}s)...";

            _logger.LogWarning("No terminal slot available for download: QueueId={QueueId}, URL={Url}, RetryCount={RetryCount}, NextRetryIn={RetryDelay}s",
                item.QueueId, item.Url, item.RetryCount, retryDelay / 1000);

            await UpdateQueueItemAsync(item);

            // Release throttle slot since we're not actually downloading
            await _throttleService.ReleaseSlotAsync(item.Domain, item.QueueId);

            // Remove from active downloads
            _activeDownloads.TryRemove(item.QueueId, out _);

            return;
        }

        _logger.LogDebug("Terminal slot acquired: SlotIndex={SlotIndex}, QueueId={QueueId}",
            terminal.SlotIndex, item.QueueId);

        using var ended = new CancellationTokenSource();
        _ = WatchDiskSpaceAsync(item, ended.Token);
        try
        {
            item.StartedDate = DateTime.UtcNow;
            item.Status = Models.DownloadStatus.Downloading;
            item.ProgressInfo = "Starting download...";
            item.BatchDownloadsAtOnce = item.BatchId is Guid batchId && _batches.TryGetValue(batchId, out var batch) && batch.Limits.MaxAtOnce > 0
                ? batch.Limits.MaxAtOnce
                : null;

            await UpdateQueueItemAsync(item);
            _logger.LogDebug("Queue item status updated to Downloading: QueueId={QueueId}", item.QueueId);

            // Retry loop with exponential backoff: how often and how long to wait are in Settings → Downloads
            var maxRetries = FailedDownloadRetries.Attempts(_settings.Pacing);
            var attempt = 0;
            var success = false;

            while (attempt < maxRetries && !success)
            {
                attempt++;
                if (attempt > 1)
                {
                    // Each attempt is a run of its own on the terminal it keeps: lines of the earlier yt-dlp
                    // process can no longer reach it, and the attempt's "Show terminal" finds its own output
                    await terminal.StartNewRunAsync();
                    terminal.AppendLine($"--- Retry attempt {attempt}/{maxRetries} ---");
                    _logger.LogInformation("Retrying download: QueueId={QueueId}, Attempt={Attempt}/{MaxRetries}",
                        item.QueueId, attempt, maxRetries);
                }

                var result = await _downloadService.DownloadVideoAsync(
                    item,
                    profile: null,
                    terminal,
                    item.CancellationTokenSource?.Token ?? CancellationToken.None);

                if (result && item.CheckedOnly)
                {
                    // "Always simulate", or only added to the library: the video was checked. Nothing was downloaded, and nothing went wrong
                    stopwatch.Stop();
                    item.Status = Models.DownloadStatus.Cancelled;
                    item.CompletedDate = DateTime.UtcNow;
                    item.RetryCount = attempt - 1;
                    item.NextRetryAt = null;
                    _logger.LogInformation("Download only checked its video: Title={Title}, QueueId={QueueId}", item.Title, item.QueueId);
                    break;
                }

                if (result)
                {
                    success = true;
                    stopwatch.Stop();
                    // The download may have given the video its channel
                    await _downloadService.FillSourceAsync(item);
                    item.Status = Models.DownloadStatus.Complete;
                    item.CompletedDate = DateTime.UtcNow;
                    item.Progress = 100;
                    if (!item.ProgressInfo.StartsWith("Complete", StringComparison.Ordinal))
                    {
                        item.ProgressInfo = "Complete";
                    }

                    item.RetryCount = attempt - 1; // Number of retries (0 if succeeded first time)
                    item.NextRetryAt = null; // Clear retry backoff

                    _logger.LogPerformance("QueueDownload", stopwatch.Elapsed, new
                    {
                        QueueId = item.QueueId,
                        Title = item.Title,
                        Url = item.Url,
                        Priority = item.Priority,
                        RetryCount = item.RetryCount,
                        FileSize = item.FileSizeBytes,
                        Success = true
                    });

                    _logger.LogInformation("Download completed: Title={Title}, QueueId={QueueId}, Duration={Duration}s, FileSize={FileSize}MB, Retries={Retries}",
                        item.Title, item.QueueId, stopwatch.Elapsed.TotalSeconds, item.FileSizeBytes / 1024.0 / 1024.0, item.RetryCount);
                }
                else
                {
                    // Being stopped is not a failure
                    item.CancellationTokenSource?.Token.ThrowIfCancellationRequested();

                    // An error Settings ignore skips the video: no retry, and it is not counted as failed
                    if (item.IgnoredError != null)
                    {
                        stopwatch.Stop();
                        item.Status = Models.DownloadStatus.Cancelled;
                        item.CompletedDate = DateTime.UtcNow;
                        item.RetryCount = attempt - 1;
                        item.NextRetryAt = null;
                        _logger.LogInformation("Download skipped (an error Settings ignore, or a custom download's filter): Title={Title}, QueueId={QueueId}, Reason={Error}",
                            item.Title, item.QueueId, item.IgnoredError);
                        break;
                    }

                    // Check if error is retryable
                    var errorType = item.ErrorType;
                    var isRetryable = DownloadService.IsRetryableError(errorType);

                    _logger.LogWarning("Download attempt failed: QueueId={QueueId}, Attempt={Attempt}, ErrorType={ErrorType}, IsRetryable={IsRetryable}",
                        item.QueueId, attempt, errorType, isRetryable);

                    // A finished file that could not be checked is left as it is: no automatic retry starts it again
                    if (isRetryable && attempt < maxRetries && !item.KeepUnprovenFiles)
                    {
                        // Wait before retrying with exponential backoff; longer after a rate limit when Settings say so
                        var delay = FailedDownloadRetries.WaitBeforeRetry(_settings.Pacing, attempt, errorType, RetryDelay);
                        var waitText = FailedDownloadRetries.Describe(delay);
                        if (FailedDownloadRetries.RateLimitWait(_settings.Pacing, errorType) != null && !string.IsNullOrEmpty(item.Domain))
                        {
                            // The site limits downloads: no other download from it starts while this one waits
                            _rateLimitedUntil[item.Domain] = DateTime.UtcNow + delay;
                            terminal.AppendLine($"\nThe site limited downloads (too many requests). Waiting {waitText} before retry {attempt}/{maxRetries - 1}; no other download from {item.Domain} starts meanwhile...");
                            _logger.LogWarning("Rate limited: QueueId={QueueId}, Domain={Domain}, waiting {Wait} before retry {Attempt}/{Retries}",
                                item.QueueId, item.Domain, waitText, attempt, maxRetries - 1);
                        }
                        else
                        {
                            terminal.AppendLine($"\nRetryable error ({errorType}). Waiting {waitText} before retry {attempt}/{maxRetries - 1}...");
                            _logger.LogInformation("Retryable error: QueueId={QueueId}, ErrorType={ErrorType}, waiting {Wait} before retry {Attempt}/{Retries}",
                                item.QueueId, errorType, waitText, attempt, maxRetries - 1);
                        }
                        item.Status = Models.DownloadStatus.Downloading;
                        item.ProgressInfo = $"Trying again in {waitText}...";
                        await Task.Delay(delay, item.CancellationTokenSource?.Token ?? CancellationToken.None);
                    }
                    else
                    {
                        // Not retryable or max retries reached
                        stopwatch.Stop();
                        item.Status = Models.DownloadStatus.Failed;
                        item.CompletedDate = DateTime.UtcNow;
                        item.ProgressInfo = "Failed";
                        item.RetryCount = attempt;
                        item.NextRetryAt = null; // Clear retry backoff

                        _logger.LogPerformance("QueueDownload", stopwatch.Elapsed, new
                        {
                            QueueId = item.QueueId,
                            Title = item.Title,
                            Url = item.Url,
                            Priority = item.Priority,
                            RetryCount = item.RetryCount,
                            Success = false
                        });

                        if (!isRetryable)
                        {
                            terminal.AppendLine($"\nError not retryable ({errorType}). Download failed.");
                            _logger.LogWarning("Download failed (not retryable): Title={Title}, QueueId={QueueId}, ErrorType={ErrorType}",
                                item.Title, item.QueueId, errorType);
                            if (errorType == YtDlpErrorType.InsufficientDiskSpace)
                                PauseForDiskSpace(item);
                        }
                        else if (item.KeepUnprovenFiles)
                        {
                            terminal.AppendLine("\nThe finished file could not be checked. It and its parts are kept; not retrying automatically.");
                            _logger.LogWarning("Download failed with an unchecked finished file; not retrying: Title={Title}, QueueId={QueueId}, ErrorType={ErrorType}, Attempts={Attempts}",
                                item.Title, item.QueueId, errorType, attempt);
                        }
                        else
                        {
                            terminal.AppendLine(maxRetries == 1
                                ? "\nAutomatic retries are off (Settings → Downloads). Download failed."
                                : $"\nMax retries ({maxRetries - 1}) reached. Download failed.");
                            _logger.LogWarning("Download failed (max retries): Title={Title}, QueueId={QueueId}, Attempts={Attempts}",
                                item.Title, item.QueueId, attempt);
                        }
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();

            // Pausing, and closing the application, set their own status first
            if (item.Status == Models.DownloadStatus.Downloading)
            {
                item.Status = Models.DownloadStatus.Cancelled;
                item.ProgressInfo = "Cancelled";
            }

            item.NextRetryAt = null; // Clear retry backoff

            _logger.LogInformation("Download cancelled: Title={Title}, QueueId={QueueId}, Duration={Duration}s, Status={Status}",
                item.Title, item.QueueId, stopwatch.Elapsed.TotalSeconds, item.Status);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();

            item.Status = Models.DownloadStatus.Failed;
            item.ErrorMessage = ex.Message;
            item.ProgressInfo = "Failed";
            item.NextRetryAt = null; // Clear retry backoff

            _logger.LogError(ex, "Download error: Title={Title}, QueueId={QueueId}, Duration={Duration}s, ErrorType={ErrorType}",
                item.Title, item.QueueId, stopwatch.Elapsed.TotalSeconds, ex.GetType().Name);
        }
        finally
        {
            await ended.CancelAsync();
            try
            {
                await _downloadService.FinishRedownloadAsync(item, terminal);
            }
            catch (Exception ex)
            {
                // What was set aside is written down: the next start puts it back
                _logger.LogError(ex, "Could not settle the re-download of {Url}", item.Url);
            }

            try
            {
                var success = item.Status == Models.DownloadStatus.Complete;
                if (item.Status == Models.DownloadStatus.Failed && !_isShuttingDown)
                    HoldStartsAfterFailure(item);
                TerminalService.Instance.ReleaseTerminal(terminal, success);
                _logger.LogDebug("Terminal slot released: SlotIndex={SlotIndex}, QueueId={QueueId}, Success={Success}",
                    terminal.SlotIndex, item.QueueId, success);
                await _throttleService.ReleaseSlotAsync(item.Domain, item.QueueId);
                await UpdateQueueItemAsync(item);
            }
            finally
            {
                _activeDownloads.TryRemove(item.QueueId, out _);
                _logger.LogDebug("Removed from active downloads: QueueId={QueueId}, RemainingActive={Count}",
                    item.QueueId, _activeDownloads.Count);
                await SkipListAfterErrorsAsync(item);
                RaiseDownloadEnded(item);
            }
        }

        // Process next item
        _ = ProcessNextDownloadAsync();
    }

    private void RaiseDownloadEnded(DownloadItem item)
    {
        if (_isShuttingDown)
            return;
        var ended = item.Status is Models.DownloadStatus.Complete or Models.DownloadStatus.Failed || item.EndedAsCheckedOnly;
        if (!ended && item.Status != Models.DownloadStatus.Cancelled)
            return;
        try
        {
            (ended ? DownloadEnded : DownloadCancelled)?.Invoke(this, item);
        }
        catch (Exception ex)
        {
            // Telling the user must never stop the queue
            _logger.LogError(ex, "A download-ended handler failed: QueueId={QueueId}", item.QueueId);
        }
    }

    private async Task<DownloadQueueItem> PersistQueueItemAsync(DownloadItem item)
    {
        var dbItem = new DownloadQueueItem
        {
            QueueId = item.QueueId,
            Url = item.Url,
            VpnRoute = item.VpnRoute,
            ProfileId = item.ProfileId,
            DownloadSections = item.DownloadSections,
            FileName = item.FileName,
            SkipLibrary = item.SkipLibrary,
            SaveFolder = item.SaveFolder,
            UnlistedChannelId = item.Unlisted?.ChannelId,
            UnlistedPlaylistId = item.Unlisted?.PlaylistId,
            UnlistedPosition = item.Unlisted?.Position ?? 0,
            IsTemporary = item.IsTemporary,
            FormatSelector = item.FormatSelector,
            SubtitleLanguages = item.SubtitleLanguages,
            AutoSubtitles = item.AutoSubtitles,
            CustomDownloadId = item.CustomDownloadId,
            IsRedownload = item.IsRedownload,
            CheckOnly = item.CheckOnly,
            LibraryFolderId = item.LibraryFolderId,
            SpeedLimitKbps = item.SpeedLimitKbps,
            BatchId = item.BatchId,
            Title = item.Title,
            ThumbnailUrl = item.ThumbnailUrl,
            Status = MapToDbStatus(item.Status),
            Priority = MapToDbPriority(item.Priority),
            QueuedDate = item.QueuedDate ?? DateTime.UtcNow,
            QueuePosition = await _queueRepository.GetNextQueuePositionAsync(),
            IsLiveRecording = item.IsLiveRecording
        };

        return await _queueRepository.AddAsync(dbItem);
    }

    private async Task UpdateQueueItemAsync(DownloadItem item)
    {
        var dbItem = await _queueRepository.GetByQueueIdAsync(item.QueueId);
        if (dbItem == null) return;

        dbItem.Status = MapToDbStatus(item.Status);
        dbItem.Priority = MapToDbPriority(item.Priority);
        dbItem.RetryCount = item.RetryCount;
        dbItem.ErrorMessage = item.ErrorMessage;
        dbItem.StartedDate = item.StartedDate;
        dbItem.CompletedDate = item.CompletedDate;
        dbItem.OutputFilePath = item.FilePath;
        dbItem.Title = item.Title;
        dbItem.ThumbnailUrl = item.ThumbnailUrl;
        dbItem.FileSizeBytes = item.FileSizeBytes;
        dbItem.IsLiveRecording = item.IsLiveRecording;
        dbItem.IsRedownload = item.IsRedownload;
        dbItem.CheckOnly = item.CheckOnly;
        dbItem.FileName = item.FileName;
        dbItem.LibraryFolderId = item.LibraryFolderId;
        dbItem.CheckedOnlyReason = item.EndedAsCheckedOnly ? item.ProgressInfo : null;

        await _queueRepository.UpdateAsync(dbItem);
    }

    private async Task ReorderQueuePositionsAsync()
    {
        var order = QueueItems.Select(q => q.QueueId).ToList();
        await _queueRepository.UpdateQueuePositionsAsync(order);
        _logger.LogDebug("Saved the order of {Count} queue items", order.Count);
    }

    private DownloadItem MapToDownloadItem(DownloadQueueItem dbItem)
    {
        return new DownloadItem
        {
            DatabaseId = dbItem.Id,
            QueueId = dbItem.QueueId,
            Url = dbItem.Url,
            VpnRoute = dbItem.VpnRoute,
            ProfileId = dbItem.ProfileId,
            DownloadSections = dbItem.DownloadSections,
            FileName = dbItem.FileName,
            SkipLibrary = dbItem.SkipLibrary,
            SaveFolder = dbItem.SaveFolder,
            Unlisted = dbItem.UnlistedChannelId == null && dbItem.UnlistedPlaylistId == null
                ? null
                : new Models.UnlistedSource(dbItem.UnlistedChannelId, dbItem.UnlistedPlaylistId, dbItem.UnlistedPosition),
            IsTemporary = dbItem.IsTemporary,
            FormatSelector = dbItem.FormatSelector,
            SubtitleLanguages = dbItem.SubtitleLanguages,
            AutoSubtitles = dbItem.AutoSubtitles,
            CustomDownloadId = dbItem.CustomDownloadId,
            IsRedownload = dbItem.IsRedownload,
            CheckOnly = dbItem.CheckOnly,
            LibraryFolderId = dbItem.LibraryFolderId,
            SpeedLimitKbps = dbItem.SpeedLimitKbps is > 0 ? dbItem.SpeedLimitKbps : null,
            BatchId = dbItem.BatchId,
            FilePath = dbItem.OutputFilePath,
            Progress = dbItem.Status == Models.Data.DownloadStatus.Complete ? 100 : 0,
            CheckedOnly = dbItem.CheckedOnlyReason != null,
            ProgressInfo = dbItem.CheckedOnlyReason ?? (dbItem.Status == Models.Data.DownloadStatus.Complete ? "Complete" : "Queued"),
            DownloadedBytes = dbItem.Status == Models.Data.DownloadStatus.Complete ? dbItem.FileSizeBytes ?? 0 : 0,
            TotalBytes = dbItem.FileSizeBytes ?? 0,
            Domain = ExtractDomain(dbItem.Url), // Extract domain from URL
            Title = dbItem.Title ?? "Unknown",
            ThumbnailUrl = dbItem.ThumbnailUrl ?? string.Empty,
            Status = MapFromDbStatus(dbItem.Status),
            Priority = MapFromDbPriority(dbItem.Priority),
            RetryCount = dbItem.RetryCount,
            ErrorMessage = dbItem.ErrorMessage ?? string.Empty,
            QueuedDate = dbItem.QueuedDate,
            StartedDate = dbItem.StartedDate,
            CompletedDate = dbItem.CompletedDate,
            FileSizeBytes = dbItem.FileSizeBytes ?? 0,
            // After a restart a recording waits for its stream again, unless it already completed
            IsLiveRecording = dbItem.IsLiveRecording,
            IsWaitingForStream = dbItem.IsLiveRecording && dbItem.Status != Models.Data.DownloadStatus.Complete
        };
    }

    private static Models.Data.DownloadStatus MapToDbStatus(Models.DownloadStatus status)
    {
        return status switch
        {
            Models.DownloadStatus.Queued => Models.Data.DownloadStatus.Queued,
            Models.DownloadStatus.Downloading => Models.Data.DownloadStatus.Downloading,
            Models.DownloadStatus.Paused => Models.Data.DownloadStatus.Paused,
            Models.DownloadStatus.Complete => Models.Data.DownloadStatus.Complete,
            Models.DownloadStatus.Failed => Models.Data.DownloadStatus.Failed,
            Models.DownloadStatus.Cancelled => Models.Data.DownloadStatus.Cancelled,
            _ => Models.Data.DownloadStatus.Queued
        };
    }

    private static Models.DownloadStatus MapFromDbStatus(Models.Data.DownloadStatus status)
    {
        return status switch
        {
            Models.Data.DownloadStatus.Queued => Models.DownloadStatus.Queued,
            Models.Data.DownloadStatus.Downloading => Models.DownloadStatus.Downloading,
            Models.Data.DownloadStatus.Paused => Models.DownloadStatus.Paused,
            Models.Data.DownloadStatus.Complete => Models.DownloadStatus.Complete,
            Models.Data.DownloadStatus.Failed => Models.DownloadStatus.Failed,
            Models.Data.DownloadStatus.Cancelled => Models.DownloadStatus.Cancelled,
            _ => Models.DownloadStatus.Queued
        };
    }

    private static Models.Data.DownloadPriority MapToDbPriority(Models.DownloadPriority priority)
    {
        return priority switch
        {
            Models.DownloadPriority.Low => Models.Data.DownloadPriority.Low,
            Models.DownloadPriority.Normal => Models.Data.DownloadPriority.Normal,
            Models.DownloadPriority.High => Models.Data.DownloadPriority.High,
            _ => Models.Data.DownloadPriority.Normal
        };
    }

    private static Models.DownloadPriority MapFromDbPriority(Models.Data.DownloadPriority priority)
    {
        return priority switch
        {
            Models.Data.DownloadPriority.Low => Models.DownloadPriority.Low,
            Models.Data.DownloadPriority.Normal => Models.DownloadPriority.Normal,
            Models.Data.DownloadPriority.High => Models.DownloadPriority.High,
            _ => Models.DownloadPriority.Normal
        };
    }

    /// <summary>
    /// Extracts the domain from a URL for throttling purposes
    /// </summary>
    /// <param name="url">The URL to extract domain from</param>
    /// <returns>Domain string (e.g., "youtube.com") or "unknown" if extraction fails</returns>
    private static string ExtractDomain(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return "unknown";

        try
        {
            var uri = new Uri(url);
            return uri.Host.ToLowerInvariant();
        }
        catch
        {
            return "unknown";
        }
    }
}
