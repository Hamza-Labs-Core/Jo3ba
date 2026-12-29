using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Background service for managing scheduled downloads
/// </summary>
public class SchedulerService : IDisposable
{
    private readonly IScheduledDownloadRepository _repository;
    private readonly IDownloadQueueManager _queueManager;
    private readonly IChannelCheckRunner _checkRunner;
    private readonly FoundVideoQueuer _foundVideoQueuer;
    private readonly Func<bool> _isUpdatingYtDlp;
    private readonly Func<DateTime> _utcNow;
    private readonly ISubscriptionService? _subscriptions;
    private readonly AppSettings? _settings;
    private readonly QuitWhenDone? _quitWhenDone;
    private readonly IFolderRepository? _folders;
    private readonly ILivestreamRecorder? _recorder;
    private int _startupSchedulesRan;
    private readonly ILoggerService _logger;
    private Timer? _timer;
    private bool _isProcessing;
    private bool _disposed;
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    /// <summary>
    /// Interval for checking schedules (in seconds)
    /// Default: 60 seconds (1 minute)
    /// </summary>
    public int CheckIntervalSeconds { get; set; } = 60;

    /// <param name="isUpdatingYtDlp">Whether yt-dlp is being replaced right now; schedules wait until it is done.</param>
    /// <param name="utcNow">The current time; the clock by default.</param>
    /// <param name="onUi">Changes what the screen shows; on the UI thread by default.</param>
    /// <param name="subscriptions">The subscribed channels and playlists, for schedules that check all of them.</param>
    /// <param name="settings">The default batch limits; without settings, batches have no limits.</param>
    /// <param name="quitWhenDone">Quits the app after a run of a schedule that says so.</param>
    /// <param name="folders">The library folders, for schedules that check the channels and playlists of one.</param>
    /// <param name="recorder">Records live streams, for schedules that run a custom download which wants only those.</param>
    public SchedulerService(
        IScheduledDownloadRepository repository,
        IDownloadQueueManager queueManager,
        IChannelCheckRunner checkRunner,
        Func<bool>? isUpdatingYtDlp = null,
        Func<DateTime>? utcNow = null,
        Func<Action, Task>? onUi = null,
        ISubscriptionService? subscriptions = null,
        AppSettings? settings = null,
        QuitWhenDone? quitWhenDone = null,
        IFolderRepository? folders = null,
        ILivestreamRecorder? recorder = null)
    {
        _recorder = recorder;
        _quitWhenDone = quitWhenDone;
        _folders = folders;
        _subscriptions = subscriptions;
        _settings = settings;
        _repository = repository;
        _queueManager = queueManager;
        _checkRunner = checkRunner;
        _foundVideoQueuer = new FoundVideoQueuer(queueManager, onUi);
        _isUpdatingYtDlp = isUpdatingYtDlp ?? (() => YtDlpUpdateGate.IsUpdating);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _logger = LoggerService.ForContext<SchedulerService>();

        _logger.LogInformation("SchedulerService initialized with {Interval}s check interval", CheckIntervalSeconds);
    }

    #region Service Lifecycle

    /// <summary>
    /// Start the scheduler background service
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("SchedulerService starting...");

        try
        {
            var migrated = await _repository.MigrateOldSchedulesAsync();
            if (migrated > 0)
                _logger.LogInformation("Moved {Count} schedule(s) to the form with several channels and playlists", migrated);
        }
        catch (Exception ex)
        {
            // Old schedules still run from their channel; only the form shows them differently
            _logger.LogError(ex, "Could not move old schedules to the form with several channels and playlists");
        }

        // Start timer to check schedules periodically
        _timer = new Timer(
            async _ => await ProcessSchedulesAsync(),
            null,
            TimeSpan.Zero, // Start immediately
            TimeSpan.FromSeconds(CheckIntervalSeconds));

        _logger.LogInformation("SchedulerService started successfully");
    }

    /// <summary>
    /// Runs the enabled At-startup schedules, once per launch, one after another: those with no delay at once, the
    /// others when their minutes after the call have passed. Call it in the background after the library is loaded.
    /// </summary>
    /// <param name="wait">Waits the given time; <see cref="Task.Delay(TimeSpan, CancellationToken)"/> by default.</param>
    /// <returns>How many ran.</returns>
    public async Task<int> RunStartupSchedulesAsync(Func<TimeSpan, CancellationToken, Task>? wait = null,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _startupSchedulesRan, 1) == 1)
        {
            _logger.LogDebug("At-startup schedules already ran in this launch");
            return 0;
        }

        using var activity = new LibraryActivity();
        var started = _utcNow();
        wait ??= Task.Delay;
        var schedules = (await _repository.GetEnabledAsync()).Where(s => s.ScheduleType == ScheduleType.AtStartup)
            .OrderBy(s => Math.Max(0, s.StartDelayMinutes)).ToList();
        _logger.LogInformation("Running {Count} At-startup schedule(s), {Delayed} of them some minutes after startup",
            schedules.Count, schedules.Count(s => s.StartDelayMinutes > 0));
        var ran = 0;
        var stop = StopToken;
        // One that cannot run yet comes back a cycle later, so a delayed one does not wait for it
        var waiting = new PriorityQueue<(ScheduledDownload Schedule, bool Again), (DateTime Due, int Order)>();
        var order = 0;
        foreach (var schedule in schedules)
            waiting.Enqueue((schedule, false), (started.AddMinutes(Math.Max(0, schedule.StartDelayMinutes)), order++));
        while (waiting.TryDequeue(out var next, out var at))
        {
            var schedule = next.Schedule;
            try
            {
                if (next.Again || schedule.StartDelayMinutes > 0)
                {
                    var due = at.Due - _utcNow();
                    if (due > TimeSpan.Zero)
                    {
                        if (!next.Again)
                            _logger.LogInformation("At-startup schedule {ScheduleName} waits {Minutes} minute(s) after startup",
                                schedule.Name, schedule.StartDelayMinutes);
                        var stopsWaiting = StopToken;
                        await wait(due, cancellationToken);
                        if (next.Again && stopsWaiting.IsCancellationRequested)
                        {
                            _logger.LogInformation("At-startup schedule {ScheduleName} does not run: checks were stopped while it waited", schedule.Name);
                            continue;
                        }

                        stop = StopToken;
                    }

                    // It may have been switched off or deleted while it waited
                    var current = await _repository.GetByIdAsync(schedule.Id);
                    if (current is not { IsEnabled: true } || current.ScheduleType != ScheduleType.AtStartup)
                    {
                        _logger.LogInformation("At-startup schedule {ScheduleId} was changed while it waited and does not run", schedule.Id);
                        continue;
                    }
                }

                var result = await ExecuteScheduleAsync(schedule.Id, false, CheckTrigger.Startup, stop);
                if (result == WaitingForUpdate || result == WaitingForDownloads)
                    waiting.Enqueue((schedule, true), (_utcNow().AddSeconds(CheckIntervalSeconds), order++));
                else if (result != null)
                    ran++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInformation("At-startup schedules stopped: the app is closing");
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "At-startup schedule failed: {ScheduleName} (ID: {ScheduleId})", schedule.Name, schedule.Id);
            }
        }

        return ran;
    }

    /// <summary>
    /// Stop the scheduler background service
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("SchedulerService stopping...");

        _timer?.Change(Timeout.Infinite, 0);

        // Wait for any in-progress processing to complete
        await _semaphore.WaitAsync(cancellationToken);
        try
        {
            _logger.LogInformation("SchedulerService stopped successfully");
        }
        finally
        {
            _semaphore.Release();
        }
    }

    #endregion

    private CancellationTokenSource _stopChecks = new();

    /// <summary>
    /// Ends the checks of the schedules that run now, and of those that wait for them, for "Stop checks and downloads". They
    /// run again at their next time.
    /// </summary>
    public void StopChecks() => Interlocked.Exchange(ref _stopChecks, new CancellationTokenSource()).Cancel();

    private CancellationToken StopToken => Volatile.Read(ref _stopChecks).Token;

    #region Schedule Processing

    /// <summary>
    /// Process all due schedules (called by background timer)
    /// </summary>
    public async Task ProcessSchedulesAsync()
    {
        // Prevent processing if disposed
        if (_disposed)
        {
            return;
        }

        // Prevent concurrent processing
        if (_isProcessing)
        {
            _logger.LogDebug("Schedule processing already in progress, skipping this cycle");
            return;
        }

        try
        {
            await _semaphore.WaitAsync();
        }
        catch (ObjectDisposedException)
        {
            // The app closed between the check above and here; an error in a timer callback would end the process
            return;
        }

        using var activity = new LibraryActivity();
        try
        {
            _isProcessing = true;
            var stopwatch = Stopwatch.StartNew();

            var dueSchedules = await GetDueSchedulesAsync();
            var scheduleCount = dueSchedules.Count();

            if (scheduleCount == 0)
            {
                _logger.LogDebug("No due schedules found");
                return;
            }

            var plan = ScheduleOverlap.Plan(dueSchedules);
            _logger.LogInformation("Processing {Count} due schedule(s): {Order}", scheduleCount,
                string.Join(", ", plan.Select(s => $"{s.Name} ({s.Priority}{(s.Exclusive ? ", exclusive" : "")})")));
            var stop = StopToken;
            foreach (var schedule in plan)
            {
                try
                {
                    await ExecuteScheduleAsync(schedule.Id, false, CheckTrigger.Schedule, stop);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to execute schedule: {ScheduleName} (ID: {ScheduleId})",
                        schedule.Name, schedule.Id);
                }
            }

            stopwatch.Stop();
            _logger.LogPerformance("ProcessSchedules", stopwatch.Elapsed, new
            {
                SchedulesProcessed = scheduleCount,
                Duration = stopwatch.ElapsedMilliseconds
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during schedule processing");
        }
        finally
        {
            _isProcessing = false;
            if (!_disposed)
            {
                try
                {
                    _semaphore.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Semaphore was disposed during processing - ignore
                }
            }
        }
    }

    /// <summary>
    /// Get all schedules that are due to run now
    /// </summary>
    public async Task<IEnumerable<ScheduledDownload>> GetDueSchedulesAsync()
    {
        try
        {
            return await _repository.GetDueSchedulesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to retrieve due schedules");
            return Array.Empty<ScheduledDownload>();
        }
    }

    /// <summary>What a schedule run says when its channel was removed. The schedule is switched off.</summary>
    public const string ChannelGone = "Channel no longer exists";

    /// <summary>What a schedule run says when yt-dlp was being updated. It runs in the next cycle.</summary>
    public const string WaitingForUpdate = "Waiting: yt-dlp is being updated";

    /// <summary>What a schedule run says when it waits for the downloads. It runs in a later cycle, once they are done.</summary>
    internal static string WaitingForDownloads => Loc.Saved("Schedule.SkippedBusy");

    /// <summary>
    /// Run a schedule: a channel schedule checks the channel as its own operation and queues what it finds on the
    /// channel's route; a URL schedule queues the URL. Then the next run is set to its next time in the future, so a
    /// schedule missed while the app was closed runs once.
    /// </summary>
    /// <param name="runNow">The user asked for it: it runs even when switched off, and its next run stays as it is.</param>
    /// <param name="trigger">Shown in its checks' titles; a schedule by default.</param>
    /// <returns>What happened, as saved in the schedule's last result; null when it did not run.</returns>
    public Task<string?> ExecuteScheduleAsync(int scheduleId, bool runNow = false, CheckTrigger trigger = CheckTrigger.Schedule) =>
        ExecuteScheduleAsync(scheduleId, runNow, trigger, StopToken);

    private async Task<string?> ExecuteScheduleAsync(int scheduleId, bool runNow, CheckTrigger trigger, CancellationToken stop)
    {
        using var activity = new LibraryActivity();
        var stopwatch = Stopwatch.StartNew();
        _logger.LogDebug("ExecuteScheduleAsync started: ScheduleId={ScheduleId}, RunNow={RunNow}", scheduleId, runNow);

        var schedule = await _repository.GetByIdAsync(scheduleId);
        if (schedule == null)
        {
            _logger.LogWarning("Schedule not found: ScheduleId={ScheduleId}", scheduleId);
            return null;
        }

        if (!schedule.IsEnabled && !runNow)
        {
            _logger.LogDebug("Schedule is disabled, skipping: {ScheduleName} (ID: {ScheduleId})",
                schedule.Name, scheduleId);
            return null;
        }

        if (_isUpdatingYtDlp())
        {
            // Nothing is saved: the next cycle runs it once the update is done
            _logger.LogInformation("Schedule {ScheduleName} (ID: {ScheduleId}) waits: yt-dlp is being updated, it runs in the next cycle",
                schedule.Name, scheduleId);
            return WaitingForUpdate;
        }

        if (schedule.SkipWhenBusy && !runNow && ScheduleOverlap.IsQueueBusy(_queueManager.QueueItems.ToList()))
        {
            // It stays due, as in Tartube: a cycle after the downloads are done runs it
            var waits = WaitingForDownloads;
            if (schedule.LastResult != waits)
            {
                schedule.LastResult = waits;
                await _repository.UpdateLastResultAsync(schedule.Id, waits);
                _logger.LogInformation("Schedule {ScheduleName} (ID: {ScheduleId}) waits until no downloads run or wait", schedule.Name, scheduleId);
            }

            return waits;
        }

        try
        {
            _logger.LogInformation("Schedule started: {ScheduleName} (ID: {ScheduleId}, Type: {ScheduleType}, RunNow: {RunNow})",
                schedule.Name, scheduleId, schedule.ScheduleType, runNow);

            string result;
            var stops = new ScheduleStops(this, schedule);
            if (schedule.EffectiveTargetKind == ScheduleTargetKind.Url && SubscriptionUrls.IsListPage(schedule.Url))
            {
                result = Loc.Saved("Queue.CannotAddAList");
                _logger.LogWarning("Schedule {ScheduleName}: {Url} is a channel or playlist, not a video; nothing is queued", schedule.Name, schedule.Url ?? "");
            }
            else if (schedule.EffectiveTargetKind == ScheduleTargetKind.Url)
            {
                var limits = LimitsFor(schedule);
                if (limits.IsOff)
                    await _queueManager.AddToQueueAsync(schedule.Url!, Models.DownloadPriority.Normal);
                else
                    stops.Watch(await _queueManager.AddBatchToQueueAsync([schedule.Url!], null, limits));
                result = $"Queued {schedule.Url}";
                _logger.LogInformation("Queued download for schedule: {ScheduleName}, URL: {Url}", schedule.Name, schedule.Url ?? "");
            }
            else
            {
                var targets = await ResolveTargetsAsync(schedule);
                var ownFolders = await ResolveVideoFoldersAsync(schedule);
                if (targets.Count == 0 && ownFolders == null && schedule.EffectiveTargetKind == ScheduleTargetKind.Chosen)
                {
                    // Removing a channel removes it from its schedules; checking nothing every minute helps no one
                    schedule.IsEnabled = false;
                    schedule.LastResult = ChannelGone;
                    await _repository.UpdateAsync(schedule);
                    _logger.LogWarning("Schedule {ScheduleName} (ID: {ScheduleId}) switched off: {Result}", schedule.Name, scheduleId, ChannelGone);
                    return ChannelGone;
                }

                using var wholeLists = schedule.ReadWholeList ? WholeListChecks.Begin() : null;
                result = schedule.Mode == ScheduleMode.CustomDownload
                    ? await RunCustomDownloadAsync(schedule, targets, trigger, stops, stop)
                    : await CheckTargetsAsync(schedule, targets, trigger, stops, stop, ownFolders);
            }

            var now = _utcNow();
            schedule.LastRunTime = now;
            schedule.LastResult = stops.Saved(result);
            if (!runNow)
            {
                SetNextRun(schedule, now);
            }

            await _repository.UpdateAsync(schedule);

            stopwatch.Stop();
            _logger.LogPerformance("ExecuteSchedule", stopwatch.Elapsed, new
            {
                ScheduleId = scheduleId,
                ScheduleName = schedule.Name,
                ScheduleType = schedule.ScheduleType,
                Result = result,
                NextRunTime = schedule.NextRunTime
            });

            _logger.LogInformation("Schedule finished: {ScheduleName}: {Result}. Next run: {NextRunTime} (enabled: {IsEnabled})",
                schedule.Name, result, schedule.NextRunTime, schedule.IsEnabled);
            if (schedule.QuitWhenFinished)
            {
                // Not awaited: the count-down before quitting must not hold up the other schedules
                if (_quitWhenDone != null)
                    _ = _quitWhenDone.ScheduleFinishedAsync(schedule.Name);
                else
                    _logger.LogWarning("Schedule {ScheduleName} quits Jo3ba when finished, but nothing can quit it here", schedule.Name);
            }

            return result;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Failed to execute schedule: {ScheduleName} (ID: {ScheduleId})",
                schedule.Name, scheduleId);
            throw;
        }
    }

    /// <summary>One channel or playlist a run checks, with its "Don't check" and "Don't download" switches.</summary>
    private sealed record Target(int? ChannelId, int? PlaylistId, string Name, bool DontCheck = false, bool DontDownload = false);

    /// <summary>
    /// What the schedule checks now: every subscribed channel and playlist for "all", else its chosen ones that
    /// still exist.
    /// </summary>
    private async Task<IReadOnlyList<Target>> ResolveTargetsAsync(ScheduledDownload schedule)
    {
        var folders = _folders == null ? [] : await _folders.GetAllAsync();
        var switches = new FolderSwitches(folders);
        if (schedule.EffectiveTargetKind == ScheduleTargetKind.All)
        {
            if (_subscriptions == null)
                return [];
            var channels = await _subscriptions.GetAllChannelSubscriptionsAsync();
            var playlists = await _subscriptions.GetAllPlaylistSubscriptionsAsync();
            return channels.Where(c => c.IsSubscribed).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(c => new Target(c.Id, null, c.Name, c.DontCheck || switches.SkipCheck(c.LibraryFolderId),
                    c.DontDownload || switches.SkipDownload(c.LibraryFolderId)))
                .Concat(playlists.Where(p => p.IsSubscribed).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(p => new Target(null, p.Id, p.Name, p.DontCheck || switches.SkipCheck(p.LibraryFolderId),
                    p.DontDownload || switches.SkipDownload(p.LibraryFolderId))))
                .ToList();
        }

        if (schedule.Targets.Count > 0)
        {
            // A target whose channel or playlist was removed is skipped
            var chosen = schedule.Targets.Where(t => t.FolderId == null && (t.Channel != null || t.Playlist != null))
                .Select(t => new Target(t.ChannelId, t.PlaylistId, t.Name,
                    (t.Channel?.DontCheck ?? t.Playlist?.DontCheck ?? false) || switches.SkipCheck(t.Channel?.LibraryFolderId ?? t.Playlist?.LibraryFolderId),
                    (t.Channel?.DontDownload ?? t.Playlist?.DontDownload ?? false) || switches.SkipDownload(t.Channel?.LibraryFolderId ?? t.Playlist?.LibraryFolderId)))
                .ToList();
            if (schedule.ChosenFolders.Count > 0)
            {
                // Each channel and playlist once, even when it is chosen and in a chosen folder too
                foreach (var target in await ResolveFoldersAsync(schedule, folders, switches))
                {
                    if (!chosen.Any(c => c.ChannelId == target.ChannelId && c.PlaylistId == target.PlaylistId))
                        chosen.Add(target);
                }
            }

            return chosen;
        }

        return schedule.ChannelId is int channelId && schedule.Channel != null
            ? [new Target(channelId, null, schedule.Channel.Name, schedule.Channel.DontCheck || switches.SkipCheck(schedule.Channel.LibraryFolderId),
                    schedule.Channel.DontDownload || switches.SkipDownload(schedule.Channel.LibraryFolderId))]
            : [];
    }

    /// <summary>
    /// The channels and playlists in the schedule's library folders and their subfolders, as they are now. A removed
    /// folder adds nothing.
    /// </summary>
    private async Task<IReadOnlyList<Target>> ResolveFoldersAsync(ScheduledDownload schedule, IEnumerable<Folder> rows, FolderSwitches switches)
    {
        if (_folders == null || _subscriptions == null)
        {
            _logger.LogWarning("Schedule {ScheduleName} checks library folders, but the folders cannot be read here", schedule.Name);
            return [];
        }

        var folders = rows.Select(f => (f.Id, f.ParentFolderId)).ToList();
        var ids = new HashSet<int>();
        foreach (var folderId in schedule.ChosenFolders)
        {
            var subtree = LibraryFolderTree.SubtreeIds(folders, folderId);
            if (subtree.Count == 0)
                _logger.LogInformation("Schedule {ScheduleName} skips library folder {FolderId}: it was removed", schedule.Name, folderId);
            ids.UnionWith(subtree);
        }

        if (ids.Count == 0)
            return [];

        var channels = await _subscriptions.GetAllChannelSubscriptionsAsync();
        var playlists = await _subscriptions.GetAllPlaylistSubscriptionsAsync();
        var targets = channels.Where(c => c.LibraryFolderId is int id && ids.Contains(id))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => new Target(c.Id, null, c.Name, c.DontCheck || switches.SkipCheck(c.LibraryFolderId),
                    c.DontDownload || switches.SkipDownload(c.LibraryFolderId)))
            .Concat(playlists.Where(p => p.LibraryFolderId is int id && ids.Contains(id))
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(p => new Target(null, p.Id, p.Name, p.DontCheck || switches.SkipCheck(p.LibraryFolderId),
                    p.DontDownload || switches.SkipDownload(p.LibraryFolderId))))
            .ToList();
        _logger.LogInformation("Schedule {ScheduleName}: {Folders} library folder(s) hold {Count} channel(s) and playlist(s)",
            schedule.Name, ids.Count, targets.Count);
        return targets;
    }

    /// <summary>
    /// The schedule's library folders with their subfolders, whose own videos it downloads too, without those with "Don't
    /// check" on. Null when it has none, or they were all removed.
    /// </summary>
    private async Task<IReadOnlyCollection<int>?> ResolveVideoFoldersAsync(ScheduledDownload schedule)
    {
        if (_folders == null || _subscriptions == null || schedule.EffectiveTargetKind != ScheduleTargetKind.Chosen || schedule.ChosenFolders.Count == 0)
            return null;

        var rows = (await _folders.GetAllAsync()).ToList();
        var ids = LibraryFolderTree.SubtreeIds(rows.Select(f => (f.Id, f.ParentFolderId)).ToList(), schedule.ChosenFolders);
        if (ids.Count == 0)
            return null;
        var switches = new FolderSwitches(rows);
        return ids.Where(id => !switches.SkipCheck(id)).ToList();
    }

    /// <summary>
    /// Queues the videos that are in the schedule's folders by themselves and not downloaded yet, in the run's batch when
    /// it has limits. Those already in the queue are left alone.
    /// </summary>
    /// <returns>How many were queued.</returns>
    private async Task<int> QueueFolderVideosAsync(ScheduledDownload schedule, IReadOnlyCollection<int> folderIds, LimitedRun? limited, CancellationToken stop)
    {
        var active = (_queueManager.QueueItems?.ToList() ?? [])
            .Where(q => !q.CheckOnly && q.Status is Models.DownloadStatus.Queued or Models.DownloadStatus.Downloading or Models.DownloadStatus.Paused)
            .Select(q => q.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var videos = (await _subscriptions!.GetPendingOfFoldersAsync(folderIds, null, true) ?? []).Where(v => !active.Contains(v.Url)).ToList();
        if (videos.Count == 0)
            return 0;

        foreach (var video in videos)
        {
            stop.ThrowIfCancellationRequested();
            await _queueManager.RemoveEndedAsync(video.Url);
        }

        var added = 0;
        if (limited is { Limits.IsOff: false })
        {
            (_, added) = await limited.QueueAsync(_queueManager, videos);
        }
        else
        {
            foreach (var video in videos)
            {
                stop.ThrowIfCancellationRequested();
                try
                {
                    await _queueManager.AddToQueueAsync(video.Url, Models.DownloadPriority.Normal, video.VpnRoute, video.ProfileId);
                    added++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Schedule {ScheduleName} could not queue {Url}", schedule.Name, video.Url);
                }
            }
        }

        _logger.LogInformation("Schedule {ScheduleName} queued {Queued} of {Count} video(s) that are in its library folders by themselves",
            schedule.Name, added, videos.Count);
        return added;
    }

    /// <summary>
    /// The batch limits of the schedule's downloads: its own, over the Settings default; with its own number at once,
    /// speed limit and priority.
    /// </summary>
    public BatchLimits LimitsFor(ScheduledDownload schedule) =>
        (_settings == null ? BatchLimits.None : BatchLimits.FromSettings(_settings))
        .With(schedule.LimitVideos, schedule.LimitMegabytes, schedule.LimitMinutes)
        .Running(schedule.MaxDownloadsAtOnce, schedule.SpeedLimitKbps, ScheduleOverlap.DownloadPriorityOf(schedule.Priority));

    /// <summary>
    /// One run of the schedule, whose checks and downloads share its limits. Null when neither the schedule nor Settings
    /// has any; a schedule set to "no limit" still needs the run, so that its checks do not take the limits of Settings.
    /// </summary>
    private LimitedRun? StartRun(ScheduledDownload schedule, ScheduleStops stops)
    {
        var limits = LimitsFor(schedule);
        return limits.IsOff && (_settings == null || BatchLimits.FromSettings(_settings).IsOff)
            ? null
            : new LimitedRun(limits, schedule.Mode != ScheduleMode.CheckOnly, _utcNow) { OnBatch = stops.Watch };
    }

    /// <summary>The run is over: its batch may stop now, and the result says so when its checks stopped at a limit.</summary>
    private static async Task CompleteRunAsync(LimitedRun? run, ScheduleStops stops)
    {
        if (run == null)
            return;
        if (run.Reached is { } reached)
            stops.Add(reached);
        await run.CompleteAsync();
    }

    /// <summary>
    /// Runs the schedule's custom download on its channels and playlists, with the schedule's limits. When the custom
    /// download was removed from Settings, the schedule checks and downloads as usual (as in Tartube) and says so.
    /// </summary>
    private async Task<string> RunCustomDownloadAsync(ScheduledDownload schedule, IReadOnlyList<Target> targets, CheckTrigger trigger, ScheduleStops stops, CancellationToken stop)
    {
        if (CustomDownloads.Find(_settings, schedule.CustomDownloadId) is not { } set)
        {
            _logger.LogWarning("Schedule {ScheduleName}: its custom download {CustomDownloadId} was removed; it checks and downloads as usual",
                schedule.Name, schedule.CustomDownloadId ?? "(none)");
            return Loc.Saved("Schedule.CustomDownloadRemoved", await CheckTargetsAsync(schedule, targets, trigger, stops, stop, await ResolveVideoFoldersAsync(schedule)));
        }

        if (CustomDownloads.Problem(set) is { } problem)
        {
            _logger.LogWarning("Schedule {ScheduleName}: custom download {CustomDownload} not run: {Problem}", schedule.Name, set.Name, problem);
            return Loc.Saved("Schedule.CustomDownloadNotRun", set.Name, problem);
        }

        if (_subscriptions == null)
        {
            _logger.LogWarning("Schedule {ScheduleName}: custom download {CustomDownload} cannot run without the subscriptions", schedule.Name, set.Name);
            return Loc.Saved("CustomDownloads.CannotRun");
        }

        var runner = new CustomDownloadRunner(_subscriptions, _checkRunner, _queueManager, _folders, _logger, _recorder);
        var limited = StartRun(schedule, stops);
        try
        {
            var outcome = await runner.RunAsync(set,
                new CustomDownloadTargets(
                    targets.Where(t => t.ChannelId != null).Select(t => t.ChannelId!.Value).ToList(),
                    targets.Where(t => t.PlaylistId != null).Select(t => t.PlaylistId!.Value).ToList(),
                    schedule.EffectiveTargetKind == ScheduleTargetKind.Chosen ? schedule.ChosenFolders : [])
                {
                    IncludesOtherVideos = schedule.EffectiveTargetKind == ScheduleTargetKind.All
                },
                stop,
                options: new CustomDownloadRunOptions
                {
                    Trigger = trigger,
                    SkipDontCheck = true,
                    CheckDontDownload = true,
                    Run = limited,
                    ShouldStop = () => _disposed
                });
            return Loc.InEnglish(outcome.Describe(set));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            _logger.LogInformation("Schedule {ScheduleName}: custom download {CustomDownload} stopped by the user", schedule.Name, set.Name);
            return Loc.Saved("CustomDownloads.Stopped");
        }
        finally
        {
            await CompleteRunAsync(limited, stops);
        }
    }

    /// <summary>
    /// Checks each channel and playlist as its own operation, one after another, never at once. Check and download
    /// queues what each found on its route, all as one batch; check only leaves the videos on the operations. Nothing
    /// more is checked once the run reached a limit. Last, check and download queues the videos that are in
    /// <paramref name="ownFolders"/> by themselves.
    /// </summary>
    private async Task<string> CheckTargetsAsync(ScheduledDownload schedule, IReadOnlyList<Target> targets, CheckTrigger trigger, ScheduleStops stops, CancellationToken stop,
        IReadOnlyCollection<int>? ownFolders = null)
    {
        var takesFolderVideos = ownFolders is { Count: > 0 } && schedule.Mode != ScheduleMode.CheckOnly;
        if (targets.Count == 0 && !takesFolderVideos)
        {
            _logger.LogInformation("Schedule {ScheduleName} has nothing to check: no subscriptions", schedule.Name);
            return "Nothing to check: no subscriptions";
        }

        // "Don't check" keeps a channel or playlist out of schedules; each one left out is logged
        foreach (var skipped in targets.Where(t => t.DontCheck))
            _logger.LogInformation("Schedule {ScheduleName} skips {Target}: Don't check is on", schedule.Name, skipped.Name);
        if (targets.Any(t => t.DontCheck))
        {
            targets = targets.Where(t => !t.DontCheck).ToList();
            if (targets.Count == 0 && !takesFolderVideos)
                return Loc.Saved("Subscriptions.NothingToCheckAllSkippedShort");
        }

        var limits = LimitsFor(schedule);
        var limited = StartRun(schedule, stops);
        var checkOnly = schedule.Mode == ScheduleMode.CheckOnly;
        if (checkOnly)
            trigger = CheckTrigger.CheckOnlySchedule;
        _logger.LogInformation("Schedule {ScheduleName} checks {Count} channel(s) and playlist(s), {Mode}, limits {Limits}, downloads {Running}",
            schedule.Name, targets.Count, schedule.Mode, limits.Describe(), limits.DescribeRunning());

        // One session for all of them, so the Recent view keeps what the first of them found
        using var session = DownloadSessionTracker.EnterCheck();
        int found = 0, queued = 0, failed = 0, checkedCount = 0, ofFolders = 0;
        string? lastError = null;
        try
        {
            foreach (var target in targets)
            {
                if (_disposed || stop.IsCancellationRequested)
                    break;
                if (limited?.Reached is { } reached)
                {
                    _logger.LogInformation("Schedule {ScheduleName} stops before {Target}: limit reached ({Limit})", schedule.Name, target.Name, reached);
                    break;
                }

                var run = (target.ChannelId, limited) switch
                {
                    (int channelId, null) => await _checkRunner.CheckChannelAsync(channelId, trigger, stop),
                    (int channelId, _) => await _checkRunner.CheckChannelAsync(channelId, trigger, limited, stop),
                    (null, null) => await _checkRunner.CheckPlaylistAsync(target.PlaylistId!.Value, trigger, stop),
                    _ => await _checkRunner.CheckPlaylistAsync(target.PlaylistId!.Value, trigger, limited, stop)
                };
                if (stop.IsCancellationRequested)
                    break;
                // The time limit ends a check under way, which did not fail
                if (!run.Result.Success && limited?.Reached != null)
                    break;
                checkedCount++;
                if (!run.Result.Success)
                {
                    failed++;
                    lastError = run.Result.ErrorMessage;
                    continue;
                }

                var newVideos = run.Operation.FoundVideos.Count;
                found += newVideos;
                if (checkOnly || newVideos == 0)
                    continue;
                if (target.DontDownload)
                {
                    // Checked, so its new videos are in the library; nothing is queued for it
                    _logger.LogInformation("Schedule {ScheduleName} does not queue the {Found} new video(s) of {Target}: Don't download is on",
                        schedule.Name, newVideos, target.Name);
                    continue;
                }

                var result = await _foundVideoQueuer.QueueFoundAsync(run.Operation, limits, run: limited);
                queued += result.Added;
                _logger.LogInformation("Schedule {ScheduleName} queued {Queued} of {Found} video(s) of {Target}",
                    schedule.Name, result.Added, newVideos, target.Name);
            }

            if (takesFolderVideos && !_disposed && !stop.IsCancellationRequested && limited?.Reached == null)
                ofFolders = await QueueFolderVideosAsync(schedule, ownFolders!, limited, stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Stopped just before a check began
        }
        finally
        {
            await CompleteRunAsync(limited, stops);
        }

        if (stop.IsCancellationRequested)
        {
            _logger.LogInformation("Schedule {ScheduleName} stopped by the user after {Checked} of {Count} check(s)", schedule.Name, checkedCount, targets.Count);
            return Loc.Saved("Schedule.Stopped", checkedCount, targets.Count);
        }

        if (targets.Count == 0)
            return Loc.Saved("Schedule.OnlyFolderVideos", ofFolders);
        var checks = DescribeChecks();
        return ofFolders == 0 ? checks : Loc.Saved("Schedule.FolderVideos", checks, ofFolders);

        string DescribeChecks()
        {
            if (targets.Count == 1 && checkedCount == 1)
            {
                if (failed == 1)
                    return $"Check failed: {lastError}";
                if (found == 0)
                    return "No new videos";
                return checkOnly
                    ? $"Found {found} new videos: Download All on its check"
                    : $"Queued {queued} of {found} videos";
            }

            var summary = $"Checked {checkedCount - failed} of {targets.Count}: " + (found == 0
                ? "no new videos"
                : checkOnly ? $"{found} new videos wait for Download All on their checks" : $"queued {queued} of {found} videos");
            return failed > 0 ? $"{summary}; {failed} failed ({lastError})" : summary;
        }
    }

    /// <summary>
    /// The batches of one run. A batch that stops at its limit adds "stopped at limit" to the schedule's last result:
    /// in the result saved after the run, or later in the saved result.
    /// </summary>
    private sealed class ScheduleStops(SchedulerService owner, ScheduledDownload schedule)
    {
        private readonly object _lock = new();
        private readonly List<string> _reasons = new();
        private string? _saved;

        public void Watch(DownloadBatch batch)
        {
            batch.Stopped += stop => _ = OnStoppedAsync(stop);
            if (batch.Stop is { } stopped)
                _ = OnStoppedAsync(stopped);
        }

        /// <summary>The run's checks stopped at this limit.</summary>
        public void Add(string reason)
        {
            lock (_lock)
                _reasons.Add(reason);
        }

        /// <summary>The result to save now, with the stops so far; later stops update it.</summary>
        public string Saved(string result)
        {
            lock (_lock)
            {
                _saved = result;
                return Describe(result, _reasons);
            }
        }

        private static string Describe(string result, List<string> reasons) =>
            reasons.Count == 0 ? result : $"{result}; stopped at limit ({string.Join(", ", reasons.Distinct())})";

        private async Task OnStoppedAsync(BatchStop stop)
        {
            string? update;
            lock (_lock)
            {
                _reasons.Add(stop.Reason);
                update = _saved == null ? null : Describe(_saved, _reasons);
            }

            owner._logger.LogInformation("Schedule {ScheduleName}: a batch {Message}", schedule.Name, stop.Message);
            if (update == null)
                return;

            try
            {
                await owner._repository.UpdateLastResultAsync(schedule.Id, update);
            }
            catch (Exception ex)
            {
                owner._logger.LogError(ex, "Could not save that schedule {ScheduleName} stopped at its limit", schedule.Name);
            }
        }
    }

    private void SetNextRun(ScheduledDownload schedule, DateTime now)
    {
        if (schedule.ScheduleType == ScheduleType.Once)
        {
            // Disable one-time schedules after execution
            schedule.IsEnabled = false;
            _logger.LogInformation("Disabled one-time schedule after execution: {ScheduleName}", schedule.Name);
            return;
        }

        if (schedule.ScheduleType == ScheduleType.AtStartup)
        {
            // It runs at the next start, not by the clock
            schedule.NextRunTime = ScheduledDownload.NotByTheClock;
            return;
        }

        if (schedule.ScheduleType == ScheduleType.Custom && !string.IsNullOrWhiteSpace(schedule.CronExpression))
        {
            // Cron times are the user's local times
            var nextLocal = ParseCronExpression(schedule.CronExpression, now.ToLocalTime());
            schedule.NextRunTime = DateTime.SpecifyKind(nextLocal, DateTimeKind.Local).ToUniversalTime();
        }
        else
        {
            schedule.NextRunTime = NextRunAfter(schedule, now);
        }

        _logger.LogDebug("Next run calculated: {NextRunTime} (Type: {ScheduleType})", schedule.NextRunTime, schedule.ScheduleType);
    }

    #endregion

    #region Schedule Calculation

    /// <summary>
    /// The first time after <paramref name="now"/> that a repeating schedule last due at <paramref name="anchor"/>
    /// runs again, in UTC. However many runs were missed, the answer is in the future, so they are made up once.
    /// The time of day stays the same in local time, also across a daylight saving change; a monthly schedule keeps
    /// its day, or the month's last day when the month is shorter.
    /// </summary>
    public static DateTime NextOccurrenceAfter(ScheduleType type, DateTime anchor, DateTime now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var anchorLocal = TimeZoneInfo.ConvertTimeFromUtc(AsUtc(anchor), zone);
        var nowUtc = AsUtc(now);

        Func<int, DateTime> step = type switch
        {
            ScheduleType.Weekly => n => anchorLocal.AddDays(7.0 * n),
            ScheduleType.Monthly => n => anchorLocal.AddMonths(n),
            _ => n => anchorLocal.AddDays(n)
        };

        // Start near now, so a schedule missed for years does not count every day
        var period = type switch { ScheduleType.Weekly => 7.0, ScheduleType.Monthly => 31.0, _ => 1.0 };
        var n = Math.Max(1, (int)((nowUtc - AsUtc(anchor)).TotalDays / period) - 1);
        while (true)
        {
            var utc = ToUtc(step(n), zone);
            if (utc > nowUtc)
            {
                return utc;
            }

            n++;
        }
    }

    /// <summary>
    /// The first run of the schedule after <paramref name="now"/>, from its last due time: every N minutes counts
    /// elapsed time; weekly on chosen days keeps its local time of day; the others as <see cref="NextOccurrenceAfter"/>.
    /// </summary>
    public static DateTime NextRunAfter(ScheduledDownload schedule, DateTime now, TimeZoneInfo? zone = null) => schedule.ScheduleType switch
    {
        ScheduleType.Interval => NextIntervalAfter(schedule.NextRunTime, schedule.IntervalMinutes, now),
        ScheduleType.Weekly when schedule.Weekdays != ScheduleWeekdays.None => NextWeekdayAfter(schedule.NextRunTime, schedule.Weekdays, now, zone),
        ScheduleType.AtStartup => ScheduledDownload.NotByTheClock,
        _ => NextOccurrenceAfter(schedule.ScheduleType, schedule.NextRunTime, now, zone)
    };

    /// <summary>The first time after <paramref name="now"/> that is a whole number of intervals after <paramref name="anchor"/>, in UTC.</summary>
    public static DateTime NextIntervalAfter(DateTime anchor, int intervalMinutes, DateTime now)
    {
        var start = AsUtc(anchor);
        var nowUtc = AsUtc(now);
        var interval = TimeSpan.FromMinutes(Math.Max(1, intervalMinutes));
        if (start > nowUtc)
            return start;
        var periods = (long)((nowUtc - start).Ticks / interval.Ticks) + 1;
        return start + TimeSpan.FromTicks(interval.Ticks * periods);
    }

    /// <summary>
    /// The first chosen weekday after <paramref name="now"/> at the local time of day of <paramref name="anchor"/>,
    /// in UTC; today counts when that time is still to come.
    /// </summary>
    public static DateTime NextWeekdayAfter(DateTime anchor, ScheduleWeekdays days, DateTime now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var timeOfDay = TimeZoneInfo.ConvertTimeFromUtc(AsUtc(anchor), zone).TimeOfDay;
        var nowUtc = AsUtc(now);
        var today = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone).Date;
        for (var day = 0; day <= 7; day++)
        {
            var date = today.AddDays(day);
            if (!days.HasFlag(ScheduledDownload.ToFlag(date.DayOfWeek)))
                continue;
            var utc = ToUtc(date + timeOfDay, zone);
            if (utc > nowUtc)
                return utc;
        }

        // No day chosen: as a plain weekly schedule
        return NextOccurrenceAfter(ScheduleType.Weekly, anchor, now, zone);
    }

    private static DateTime AsUtc(DateTime time) => time.Kind switch
    {
        DateTimeKind.Local => time.ToUniversalTime(),
        _ => DateTime.SpecifyKind(time, DateTimeKind.Utc)
    };

    private static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // A time the clocks skip in spring happens an hour later that day
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    /// <summary>
    /// Parse cron expression and calculate next run time
    /// Format: "minute hour day month dayOfWeek"
    /// Example: "0 2 * * *" = Every day at 2:00 AM
    /// </summary>
    public static DateTime ParseCronExpression(string cronExpression, DateTime baseTime) =>
        // A saved schedule with an expression that cannot be read runs daily
        CronSchedule.TryParse(cronExpression, out var cron) ? cron.NextAfter(baseTime) ?? baseTime.AddDays(1) : baseTime.AddDays(1);

    #endregion

    #region CRUD Operations

    /// <summary>
    /// Create a new scheduled download
    /// </summary>
    public async Task<ScheduledDownload> CreateScheduleAsync(ScheduledDownload schedule)
    {
        _logger.LogInformation("Creating new schedule: {ScheduleName}, Type: {ScheduleType}",
            schedule.Name, schedule.ScheduleType);

        if (!schedule.IsValid())
        {
            throw new ArgumentException("Invalid schedule configuration", nameof(schedule));
        }

        var result = await _repository.AddAsync(schedule);

        _logger.LogInformation("Schedule created: {ScheduleName} (ID: {ScheduleId}), Next run: {NextRunTime}",
            result.Name, result.Id, result.NextRunTime);

        return result;
    }

    /// <summary>
    /// Update an existing scheduled download
    /// </summary>
    public async Task<ScheduledDownload> UpdateScheduleAsync(ScheduledDownload schedule)
    {
        _logger.LogInformation("Updating schedule: {ScheduleName} (ID: {ScheduleId})",
            schedule.Name, schedule.Id);

        var result = await _repository.UpdateAsync(schedule);

        _logger.LogInformation("Schedule updated: {ScheduleName} (ID: {ScheduleId})",
            result.Name, result.Id);

        return result;
    }

    /// <summary>Adds a channel, playlist or library folder to a schedule; false when that schedule no longer takes one.</summary>
    public async Task<bool> AddTargetAsync(int scheduleId, ScheduledDownloadTarget target)
    {
        var added = await _repository.AddTargetAsync(scheduleId, target);
        _logger.LogInformation("Target for schedule {ScheduleId} added: {Added} (channel {ChannelId}, playlist {PlaylistId}, folder {FolderId})",
            scheduleId, added, target.ChannelId, target.PlaylistId, target.FolderId);
        return added;
    }

    /// <summary>
    /// Delete a scheduled download
    /// </summary>
    public async Task DeleteScheduleAsync(int scheduleId)
    {
        _logger.LogInformation("Deleting schedule: ScheduleId={ScheduleId}", scheduleId);

        await _repository.DeleteAsync(scheduleId);

        _logger.LogInformation("Schedule deleted: ScheduleId={ScheduleId}", scheduleId);
    }

    /// <summary>
    /// Get schedule statistics
    /// </summary>
    public async Task<ScheduleStatistics> GetStatisticsAsync()
    {
        var total = await _repository.GetTotalCountAsync();
        var enabled = await _repository.GetEnabledCountAsync();

        return new ScheduleStatistics
        {
            TotalSchedules = total,
            EnabledSchedules = enabled,
            DisabledSchedules = total - enabled
        };
    }

    #endregion

    #region IDisposable

    public void Dispose()
    {
        _disposed = true;
        _timer?.Dispose();
        _semaphore?.Dispose();
    }

    #endregion
}

/// <summary>
/// Statistics for scheduled downloads
/// </summary>
public class ScheduleStatistics
{
    public int TotalSchedules { get; set; }
    public int EnabledSchedules { get; set; }
    public int DisabledSchedules { get; set; }
}
