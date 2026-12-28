using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Checks one channel or playlist as its own operation, the same way for the Subscriptions screen, schedules and
/// anything else: live output in a terminal and on the operation, found videos kept on the operation with the
/// channel's VPN route, and the result in its description.
/// </summary>
public sealed class ChannelCheckRunner : IChannelCheckRunner
{
    private readonly ISubscriptionService _subscriptions;
    private readonly IOperationsHistoryService _history;
    private readonly Func<string, ICheckTerminal> _openTerminal;
    private readonly Func<Action, Task> _onUi;
    private readonly ILoggerService _logger;
    private readonly IDownloadRuleService? _rules;
    private readonly FoundVideoQueuer? _queuer;
    private readonly AppSettings? _settings;

    public ChannelCheckRunner(ISubscriptionService subscriptions)
        : this(subscriptions, null)
    {
    }

    /// <param name="rules">Rules judged on what each check finds: Skip and Download. Without them every video is offered.</param>
    /// <param name="queue">Where Download matches are queued.</param>
    /// <param name="settings">The batch limits of Download matches.</param>
    public ChannelCheckRunner(ISubscriptionService subscriptions, IDownloadRuleService? rules, IDownloadQueueManager? queue, AppSettings? settings)
        : this(subscriptions, null, rules: rules, queue: queue, settings: settings)
    {
    }

    /// <param name="history">Where the operation is listed; the app's Queue by default.</param>
    /// <param name="openTerminal">Opens a terminal for the output; a pooled terminal by default.</param>
    /// <param name="onUi">Changes what the screen shows; on the UI thread by default.</param>
    internal ChannelCheckRunner(
        ISubscriptionService subscriptions,
        IOperationsHistoryService? history,
        Func<string, ICheckTerminal>? openTerminal = null,
        Func<Action, Task>? onUi = null,
        IDownloadRuleService? rules = null,
        IDownloadQueueManager? queue = null,
        AppSettings? settings = null)
    {
        _subscriptions = subscriptions;
        _history = history ?? OperationsHistoryService.Instance;
        _logger = LoggerService.ForContext<ChannelCheckRunner>();
        _openTerminal = openTerminal ?? OpenPooledTerminal;
        _onUi = onUi ?? UiThread.RunAsync;
        _rules = rules;
        _settings = settings;
        _queuer = rules != null && queue != null ? new FoundVideoQueuer(queue, _onUi) : null;
    }

    /// <summary>The operation's title: "Check Seeded channel", "Check Seeded channel (scheduled)".</summary>
    public static string Title(string name, CheckTrigger trigger) => trigger switch
    {
        CheckTrigger.Schedule or CheckTrigger.CheckOnlySchedule => Loc.F("Subscriptions.CheckScheduled", name),
        CheckTrigger.Startup => Loc.F("Subscriptions.CheckAtStartup", name),
        _ => Loc.F("Subscriptions.CheckName", name)
    };

    public Task<ChannelCheckRun> CheckChannelAsync(int channelId, CheckTrigger trigger) =>
        CheckChannelAsync(channelId, trigger, CancellationToken.None);

    public Task<ChannelCheckRun> CheckChannelAsync(int channelId, CheckTrigger trigger, CancellationToken cancellationToken) =>
        AsOneRunAsync(run => CheckChannelInRunAsync(channelId, trigger, run, cancellationToken));

    public Task<ChannelCheckRun> CheckChannelAsync(int channelId, CheckTrigger trigger, LimitedRun run, CancellationToken cancellationToken) =>
        CheckChannelInRunAsync(channelId, trigger, run, cancellationToken);

    /// <summary>A check on its own is a run too, with the limits of Settings; null when there are none.</summary>
    private async Task<ChannelCheckRun> AsOneRunAsync(Func<LimitedRun?, Task<ChannelCheckRun>> check)
    {
        var limits = _settings == null ? BatchLimits.None : BatchLimits.FromSettings(_settings);
        if (limits.IsOff)
            return await check(null).ConfigureAwait(false);
        var run = new LimitedRun(limits, downloads: false);
        try
        {
            return await check(run).ConfigureAwait(false);
        }
        finally
        {
            await run.CompleteAsync().ConfigureAwait(false);
        }
    }

    private async Task<ChannelCheckRun> CheckChannelInRunAsync(int channelId, CheckTrigger trigger, LimitedRun? run, CancellationToken cancellationToken)
    {
        using var activity = new LibraryActivity();
        using var session = DownloadSessionTracker.EnterCheck();
        cancellationToken.ThrowIfCancellationRequested();
        var channel = await _subscriptions.GetChannelByIdAsync(channelId).ConfigureAwait(false);
        var name = channel?.Name ?? Loc.F("Subscriptions.ChannelNumber", channelId);
        LogDontCheck(channel?.DontCheck == true, name, trigger);
        return await RunAsync(name, trigger, channel != null, channel?.VpnRoute, (channelId, null), channel?.DontDownload == true, run,
            (output, countFound, token) => countFound != null
                ? _subscriptions.CheckChannelForNewVideosStreamingAsync(channelId, output, countFound, token)
                : token.CanBeCanceled
                ? _subscriptions.CheckChannelForNewVideosStreamingAsync(channelId, output, token)
                : _subscriptions.CheckChannelForNewVideosStreamingAsync(channelId, output),
            (result, error) => LogChecked(LogEvents.ChannelChecked, result, error, new
            {
                ChannelId = channelId,
                ChannelName = name,
                Trigger = trigger,
                NewVideosFound = result.NewVideos.Count,
                ExistingSkipped = result.ExistingVideosSkipped,
                TotalEntries = result.TotalEntriesFound,
                result.Success,
                Error = result.ErrorMessage
            }),
            count => new { ChannelId = channelId, Count = count },
            cancellationToken).ConfigureAwait(false);
    }

    public Task<ChannelCheckRun> CheckPlaylistAsync(int playlistId, CheckTrigger trigger) =>
        CheckPlaylistAsync(playlistId, trigger, CancellationToken.None);

    public Task<ChannelCheckRun> CheckPlaylistAsync(int playlistId, CheckTrigger trigger, CancellationToken cancellationToken) =>
        AsOneRunAsync(run => CheckPlaylistInRunAsync(playlistId, trigger, run, cancellationToken));

    public Task<ChannelCheckRun> CheckPlaylistAsync(int playlistId, CheckTrigger trigger, LimitedRun run, CancellationToken cancellationToken) =>
        CheckPlaylistInRunAsync(playlistId, trigger, run, cancellationToken);

    private async Task<ChannelCheckRun> CheckPlaylistInRunAsync(int playlistId, CheckTrigger trigger, LimitedRun? run, CancellationToken cancellationToken)
    {
        using var activity = new LibraryActivity();
        using var session = DownloadSessionTracker.EnterCheck();
        cancellationToken.ThrowIfCancellationRequested();
        var playlist = await _subscriptions.GetPlaylistByIdAsync(playlistId).ConfigureAwait(false);
        var name = playlist?.Name ?? Loc.F("Subscriptions.PlaylistNumber", playlistId);
        LogDontCheck(playlist?.DontCheck == true, name, trigger);
        return await RunAsync(name, trigger, playlist != null, playlist?.VpnRoute, (null, playlistId), playlist?.DontDownload == true, run,
            (output, countFound, token) => countFound != null
                ? _subscriptions.CheckPlaylistForNewVideosStreamingAsync(playlistId, output, countFound, token)
                : token.CanBeCanceled
                ? _subscriptions.CheckPlaylistForNewVideosStreamingAsync(playlistId, output, token)
                : _subscriptions.CheckPlaylistForNewVideosStreamingAsync(playlistId, output),
            (result, error) => LogChecked(LogEvents.PlaylistChecked, result, error, new
            {
                PlaylistId = playlistId,
                PlaylistName = name,
                Trigger = trigger,
                NewVideosFound = result.NewVideos.Count,
                ExistingSkipped = result.ExistingVideosSkipped,
                TotalEntries = result.TotalEntriesFound,
                result.Success,
                Error = result.ErrorMessage
            }),
            count => new { PlaylistId = playlistId, Count = count },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A check of one channel or playlist with "Don't check" on runs only when the person asked for it. Checks of many
    /// and schedules leave it out before they get here.
    /// </summary>
    private void LogDontCheck(bool dontCheck, string name, CheckTrigger trigger)
    {
        if (dontCheck)
            _logger.LogInformation("Checking {Name} although Don't check is on: Trigger={Trigger}", name, trigger);
    }

    /// <summary>A timer takes at most about 49 days, Settings a longer limit; no check runs that long.</summary>
    private static readonly TimeSpan LongestTimer = TimeSpan.FromDays(30);

    private async Task<ChannelCheckRun> RunAsync(
        string name,
        CheckTrigger trigger,
        bool exists,
        string? vpnRoute,
        (int? ChannelId, int? PlaylistId) source,
        bool dontDownload,
        LimitedRun? run,
        Func<Action<string>, Func<string?>?, CancellationToken, Task<ChannelCheckResult>> check,
        Action<ChannelCheckResult, Exception?> logChecked,
        Func<int, object> foundData,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("Check started: {Name}, Trigger={Trigger}", name, trigger);
        var operation = _history.AddOperation(OperationType.Check, Title(name, trigger), Loc.T("Subscriptions.CheckingForNewVideos"));
        if (!exists)
        {
            var gone = Loc.T("Subscriptions.NoLongerInTheLibrary");
            var missing = new ChannelCheckResult { Success = false, ErrorMessage = gone };
            logChecked(missing, null);
            await _onUi(() =>
            {
                operation.AppendOutput($"[ERROR] {gone}");
                operation.Description = Loc.F("ChannelSources.LineFailed", gone);
            }).ConfigureAwait(false);
            _history.Complete(operation, OperationStatus.Failed, gone);
            return new ChannelCheckRun(operation, missing);
        }

        if ((dontDownload || !UnlistedDownloads.Downloads(trigger)) &&
            await _subscriptions.AddsNoVideosAsync(source.ChannelId, source.PlaylistId).ConfigureAwait(false) &&
            (dontDownload || trigger == CheckTrigger.CheckOnlySchedule || _rules == null ||
             !await _subscriptions.RuleDownloadsFromAsync(source.ChannelId, source.PlaylistId).ConfigureAwait(false)))
        {
            // As in Tartube: without a library entry to make, a check that downloads nothing has nothing to do
            var why = Loc.T("Subscriptions.NotCheckedAddsNoVideos");
            _logger.LogInformation("Not checked: {Name} adds no videos to the library and nothing would be downloaded, Trigger={Trigger}", name, trigger);
            await _onUi(() =>
            {
                operation.AppendOutput(why);
                operation.Description = why;
            }).ConfigureAwait(false);
            _history.Complete(operation, OperationStatus.Completed, null);
            return new ChannelCheckRun(operation, new ChannelCheckResult { Success = true, ChannelName = name });
        }

        var terminal = _openTerminal(Loc.F("Subscriptions.CheckNameWithColon", name));
        terminal.LinkTo(operation);
        // Where nothing is downloaded the videos found count towards the run's limit; its time also ends a check under way
        var checkOnly = trigger == CheckTrigger.CheckOnlySchedule;
        Func<string?>? countFound = run is { Limits.MaxVideos: > 0 } && (!run.Downloads || dontDownload || checkOnly) ? run.CountFound : null;
        var timeUp = run?.TimeLeft == null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (run?.TimeLeft is { } left)
            timeUp!.CancelAfter(left <= TimeSpan.Zero ? TimeSpan.Zero : left < LongestTimer ? left : LongestTimer);
        var checkToken = timeUp?.Token ?? cancellationToken;
        var finished = false;
        // Also a check that ends early may have saved videos
        var mayHaveAdded = true;
        try
        {
            void Write(string line)
            {
                // Comments are read after the check, when another one may have the terminal
                if (!finished)
                    terminal.Write(line);
                operation.AppendOutput(line);
            }

            var result = await Task.Run(() => check(Write, countFound, checkToken), checkToken).ConfigureAwait(false);
            mayHaveAdded = !result.Success || result.NewVideos.Count > 0;

            // Rules decide first: skipped videos are not offered, Download matches are queued below
            var applied = result.Success ? await ApplyRulesAsync(result, source, Write).ConfigureAwait(false) : null;
            var cancelled = cancellationToken.IsCancellationRequested;
            if ((dontDownload || checkOnly || cancelled) && applied is { ToDownload.Count: > 0 })
            {
                // "Don't download", a "Check only" schedule, or cancelled after the list was read: what rules would queue stays offered with the other new videos instead
                result.NewVideos = result.NewVideos.Concat(applied.ToDownload.Select(m => m.Video)).ToList();
                result.QueuedByRules = 0;
                var why = dontDownload ? Loc.T("Subscriptions.DontDownloadIsOn")
                    : checkOnly ? Loc.T("Subscriptions.ThisScheduleOnlyChecks")
                    : Loc.T("Subscriptions.TheCheckWasCancelled");
                Write(Loc.F("Subscriptions.RulesQueueNone", why, applied.ToDownload.Count));
                _logger.LogInformation("Rules queue nothing from {Name}: {Why} ({Count} video(s) chosen)",
                    name, why, applied.ToDownload.Count);
                applied = null;
            }

            var newVideoCount = result.NewVideos.Count;
            logChecked(result, null);

            var rulesNote = applied is { Summary.Length: > 0 } ? Loc.Text($" ({applied.Summary})") : string.Empty;
            var message = result.Success
                ? (newVideoCount > 0
                    ? Loc.Together(Loc.F("Subscriptions.FoundNewVideosClickDownload", newVideoCount), rulesNote)
                    : Loc.Together(Loc.F("Subscriptions.NoNewVideosFoundCounts", result.ExistingVideosSkipped, result.TotalEntriesFound), rulesNote))
                : Loc.F("ChannelSources.LineFailed", result.ErrorMessage);

            await _onUi(() =>
            {
                // Found videos stay on the operation so the user can download them on the channel's route
                if (newVideoCount > 0 || applied?.ToDownload.Count > 0)
                    operation.VpnRoute = vpnRoute;
                if (newVideoCount > 0)
                    operation.AddFoundVideos(result.NewVideos);

                operation.Description = message;
            }).ConfigureAwait(false);

            if (applied?.ToDownload.Count > 0 && _queuer != null)
            {
                var limits = _settings == null ? null : BatchLimits.FromSettings(_settings);
                // Upcoming and live streams cannot be downloaded yet; the livestream watcher takes care of them
                var toQueue = applied.ToDownload.Select(m => m.Video).Where(v => !v.IsWaitingLivestream).ToList();
                var queued = await _queuer.QueueVideosAsync(operation, toQueue, limits, describe: false,
                    waitingStreams: applied.ToDownload.Count - toQueue.Count, run: run).ConfigureAwait(false);
                Write($"[{DateTime.Now:HH:mm:ss}] " + Loc.F("Subscriptions.QueuedOfVideosByRules", queued.Added, queued.Total));
                _logger.LogInformation("Rules queued {Queued} of {Count} videos from {Name} on route {Route}",
                    queued.Added, queued.Total, name, vpnRoute ?? "(app default)");
            }

            if (newVideoCount > 0)
                _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.NewVideosFound, foundData(newVideoCount));

            // The OS notification counts the videos rules queued too: they are new as well
            // Older videos held back are not news
            var foundCount = result.NewVideos.Count(v => !v.IsHeldOlderVideo) + (applied?.ToDownload.Count ?? 0);
            if (foundCount > 0)
                RaiseNewVideosFound(name, foundCount);

            _history.Complete(operation, result.Success ? OperationStatus.Completed : OperationStatus.Failed,
                result.Success ? null : result.ErrorMessage);
            terminal.Finish(result.Success);
            return new ChannelCheckRun(operation, result);
        }
        catch (OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested && timeUp?.IsCancellationRequested == true)
                run?.EndTime();
            var note = !cancellationToken.IsCancellationRequested && run?.Reached is { } reached
                ? Loc.F("Subscriptions.StoppedAfterLimit", reached)
                : Loc.T("Subscriptions.CancelledByUser");
            var stopped = new ChannelCheckResult { Success = false, ErrorMessage = note };
            terminal.Write($"[{DateTime.Now:HH:mm:ss}] {note}");
            await _onUi(() =>
            {
                operation.AppendOutput(note);
                operation.Description = cancellationToken.IsCancellationRequested || run?.Reached == null ? Loc.T("MainWindow.Cancelled") : note;
            }).ConfigureAwait(false);
            _history.Complete(operation, OperationStatus.Cancelled, note);
            terminal.Finish(false);
            _logger.LogInformation("Check cancelled: {Name}, Trigger={Trigger}, Reason={Reason}", name, trigger, note);
            return new ChannelCheckRun(operation, stopped);
        }
        catch (Exception ex)
        {
            var failed = new ChannelCheckResult { Success = false, ErrorMessage = ex.Message };
            logChecked(failed, ex);
            var error = $"[ERROR] {ex.GetType().Name}: {ex.Message}";
            terminal.Write(error);
            await _onUi(() =>
            {
                operation.AppendOutput(error);
                operation.Description = Loc.F("ChannelSources.LineFailed", ex.Message);
            }).ConfigureAwait(false);
            _history.Complete(operation, OperationStatus.Failed, ex.Message);
            terminal.Finish(false);
            return new ChannelCheckRun(operation, failed);
        }
        finally
        {
            finished = true;
            if (mayHaveAdded)
                RaiseVideosAdded();
            // Only now: what was found is handed over, and nothing waits for them. The run's time limit ends them too
            _ = _subscriptions.RunAfterChecksAsync().ContinueWith(_ => timeUp?.Dispose(), TaskScheduler.Default);
        }
    }

    /// <summary>A check ended that may have added videos to the library, also one that failed or was cancelled.</summary>
    public static event Action? VideosAdded;

    /// <summary>Tells the open Library that a check may have added videos.</summary>
    internal static void RaiseVideosAdded()
    {
        try
        {
            VideosAdded?.Invoke();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Could not tell the Library about the videos a check added");
        }
    }

    /// <summary>A check found new videos: the channel's or playlist's name and how many. Once per check.</summary>
    public static event Action<string, int>? NewVideosFound;

    /// <summary>Tells whoever listens (the OS notifications) that a check found new videos.</summary>
    public static void RaiseNewVideosFound(string name, int count)
    {
        try
        {
            NewVideosFound?.Invoke(name, count);
        }
        catch (Exception ex)
        {
            LoggerService.ForContext<ChannelCheckRunner>().LogError(ex, "A new-videos handler failed for {Name}", name);
        }
    }

    /// <summary>
    /// Judges the rules on the videos a check found and writes what they decided. Afterwards the result's new
    /// videos are only those no rule decided; the counts are kept on the result.
    /// </summary>
    private async Task<FoundVideoRules?> ApplyRulesAsync(ChannelCheckResult result, (int? ChannelId, int? PlaylistId) source, Action<string> write)
    {
        if (_rules == null || result.NewVideos.Count == 0)
            return null;

        try
        {
            var eligible = result.NewVideos.Where(v => !v.SkipAutomaticDownload).ToList();
            if (eligible.Count == 0)
                return null;
            var applied = await _rules.ApplyToFoundVideosAsync(eligible, source.ChannelId, source.PlaylistId).ConfigureAwait(false);
            foreach (var note in applied.Notes)
                write($"  {note}");
            result.NewVideos = applied.Unmatched.Concat(result.NewVideos.Where(v => v.SkipAutomaticDownload)).ToList();
            result.SkippedByRules = applied.Skipped.Count;
            result.QueuedByRules = applied.ToDownload.Count;
            return applied;
        }
        catch (Exception ex)
        {
            // A broken rule must not lose the videos: they are offered as without rules
            _logger.LogError(ex, "Rules could not be judged; every found video is offered");
            write($"[WARN] Rules could not be used: {ex.Message}");
            return null;
        }
    }

    private void LogChecked(string checkedEvent, ChannelCheckResult result, Exception? error, object data)
    {
        if (error != null)
            _logger.LogError(error, "Event: {Event}, Data: {@Data}", checkedEvent, data);
        else if (result.Success)
            _logger.LogInformation("Event: {Event}, Data: {@Data}", checkedEvent, data);
        else
            _logger.LogWarning("Event: {Event}, Data: {@Data}", checkedEvent, data);
    }

    private ICheckTerminal OpenPooledTerminal(string title)
    {
#pragma warning disable CS0618 // The pool reuses the oldest finished terminal, as the Subscriptions screen always did
        var terminal = TerminalService.Instance.CreateTerminal(title);
#pragma warning restore CS0618
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.TerminalCreated, new { TerminalId = terminal.Id, Title = terminal.Title });
        return new PooledTerminal(terminal);
    }

    private sealed class PooledTerminal(TerminalInstance terminal) : ICheckTerminal
    {
        public void Write(string line) => terminal.AppendLine(line);

        public void Finish(bool success) => TerminalService.Instance.ReleaseTerminal(terminal, success);

        public void LinkTo(OperationHistoryEntry operation) =>
            operation.TerminalRunId = terminal.Attach(TerminalOwner.For(operation));
    }
}
