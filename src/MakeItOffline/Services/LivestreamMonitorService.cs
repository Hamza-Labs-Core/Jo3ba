using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What one look at the watched streams found.</summary>
public sealed record LivestreamCheckResult(int Watched, int WentLive, int Ended, int GaveUp, int Failed, int Queued)
{
    public bool HasChanges => WentLive + Ended + GaveUp + Queued > 0;

    public string Summary
    {
        get
        {
            var parts = new List<string> { Loc.F("LivestreamCheck.Watched", Watched) };
            if (WentLive > 0) parts.Add(Loc.F("LivestreamCheck.WentLive", WentLive));
            if (Ended > 0) parts.Add(Loc.F("LivestreamCheck.Ended", Ended));
            if (GaveUp > 0) parts.Add(Loc.F("LivestreamCheck.NoLongerWatched", GaveUp));
            if (Queued > 0) parts.Add(Loc.F("LivestreamCheck.QueuedForDownload", Queued));
            if (Failed > 0) parts.Add(Loc.F("LivestreamCheck.CouldNotBeChecked", Failed));
            return Loc.F("LivestreamCheck.Summary", Loc.Join(", ", parts));
        }
    }
}

/// <summary>
/// Watches the upcoming and live streams the library knows of: tells when one starts or ends, records it when the
/// settings say so, and handles it once it has finished.
/// </summary>
public interface ILivestreamMonitorService : IDisposable
{
    void Start();
    void Stop();

    /// <summary>Looks at the watched streams now, whatever the interval.</summary>
    Task<LivestreamCheckResult> CheckNowAsync(CancellationToken cancellationToken = default);
}

public sealed class LivestreamMonitorService : ILivestreamMonitorService
{
    /// <summary>At most this many streams are looked at in one tick, the nearest start first; the rest wait.</summary>
    public const int MaxPerTick = 50;

    /// <summary>A finished stream the site is still processing is waited for this long.</summary>
    public static readonly TimeSpan PostLiveLimit = TimeSpan.FromHours(12);

    /// <summary>A stream is looked at this often around its start time, however long the interval in Settings is.</summary>
    public static readonly TimeSpan NearStartInterval = TimeSpan.FromMinutes(1);

    /// <summary>How long after its start time a stream that has not started is still looked at that often.</summary>
    public static readonly TimeSpan NearStartFor = TimeSpan.FromMinutes(30);

    /// <summary>
    /// A stream whose page has said for this long that it was removed, is private or for members is no longer watched.
    /// Not at once: a channel may hide a stream for a moment after it ends.
    /// </summary>
    public static readonly TimeSpan GoneLimit = TimeSpan.FromHours(3);

    /// <summary>Since when each watched stream (by video ID) has been gone. Read and written inside a tick.</summary>
    private readonly Dictionary<int, DateTime> _goneSince = [];

    /// <summary>The "is live" popup of each stream (by video ID), hidden once the stream is no longer live.</summary>
    private readonly ConcurrentDictionary<int, Guid> _startNotices = new();

    private static readonly TimeSpan IdleStep = TimeSpan.FromSeconds(5);

    private readonly IVideoRepository _videos;
    private readonly ISubscriptionService _subscriptions;
    private readonly INotificationService _notifications;
    private readonly ILivestreamRecorder _recorder;
    private readonly IDownloadQueueManager _queue;
    private readonly AppSettings _settings;
    private readonly Func<DateTime> _utcNow;
    private readonly Func<string, IOperationLog> _operationLog;
    private readonly LivestreamBrowser _browser;
    private readonly AutoDownloadService? _autoDownload;
    private readonly ILivestreamAlarm _alarm;
    private readonly ILoggerService _logger;
    private readonly SemaphoreSlim _tick = new(1, 1);
    private CancellationTokenSource? _loop;
    private DateTime _lastCheck = DateTime.MinValue;
    private DateTime _lastNearCheck = DateTime.MinValue;

    public LivestreamMonitorService(
        IVideoRepository videos,
        ISubscriptionService subscriptions,
        INotificationService notifications,
        ILivestreamRecorder recorder,
        IDownloadQueueManager queue,
        AppSettings settings,
        ILivestreamAlarm alarm,
        LivestreamBrowser browser,
        AutoDownloadService autoDownload)
        : this(videos, subscriptions, notifications, recorder, queue, settings, null, null, browser, alarm, autoDownload)
    {
    }

    internal LivestreamMonitorService(
        IVideoRepository videos,
        ISubscriptionService subscriptions,
        INotificationService notifications,
        ILivestreamRecorder recorder,
        IDownloadQueueManager queue,
        AppSettings settings,
        Func<DateTime>? utcNow,
        Func<string, IOperationLog>? operationLog,
        LivestreamBrowser browser,
        ILivestreamAlarm? alarm = null,
        AutoDownloadService? autoDownload = null)
    {
        _videos = videos;
        _subscriptions = subscriptions;
        _notifications = notifications;
        _recorder = recorder;
        _queue = queue;
        _settings = settings;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _operationLog = operationLog ?? (title => QueueOperationLog.Start(title, OperationType.Check));
        _browser = browser;
        _autoDownload = autoDownload;
        // Tests that give no alarm hear nothing
        _alarm = alarm ?? SilentAlarm.Instance;
        _logger = LoggerService.ForContext<LivestreamMonitorService>();
        _subscriptions.LivestreamChanged += OnChangeSeenByCheck;
        _notifications.NotificationDismissed += OnNotificationDismissed;
    }

    /// <summary>The handling of the last change a check saw, for tests.</summary>
    internal Task LastChange { get; private set; } = Task.CompletedTask;

    /// <summary>Read each time: saving Settings replaces the object, and changes apply without a restart.</summary>
    private LivestreamSettings Settings => _settings.Livestreams ?? new LivestreamSettings();

    public void Start()
    {
        if (_loop != null)
            return;

        _loop = new CancellationTokenSource();
        var token = _loop.Token;
        _ = Task.Run(() => RunAsync(token), token);
        _logger.LogInformation("Livestream watcher started: Watch={Watch}, IntervalMinutes={Interval}",
            Settings.Watch, Settings.CheckIntervalMinutes);
    }

    public void Stop()
    {
        if (_loop == null)
            return;

        _loop.Cancel();
        _loop.Dispose();
        _loop = null;
        _logger.LogInformation("Livestream watcher stopped");
    }

    public void Dispose()
    {
        _subscriptions.LivestreamChanged -= OnChangeSeenByCheck;
        _notifications.NotificationDismissed -= OnNotificationDismissed;
        Stop();
        _tick.Dispose();
    }

    private async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var settings = Settings;
                var interval = TimeSpan.FromMinutes(Math.Clamp(settings.CheckIntervalMinutes, 1, 60));
                if (settings.Watch && _utcNow() - _lastCheck >= interval)
                    await CheckNowAsync(token);
                else if (settings.Watch && interval > NearStartInterval && _utcNow() - _lastNearCheck >= NearStartInterval)
                    await CheckNearStartAsync(token);
                await HideEndedNoticesAsync();

                await Task.Delay(IdleStep, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Livestream watcher tick failed");
                await Task.Delay(IdleStep, token).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    public async Task<LivestreamCheckResult> CheckNowAsync(CancellationToken cancellationToken = default)
    {
        await _tick.WaitAsync(cancellationToken);
        using var activity = new LibraryActivity();
        try
        {
            _lastCheck = _lastNearCheck = _utcNow();
            return await CheckAsync(await _videos.GetWatchedLivestreamsAsync(MaxPerTick), cancellationToken);
        }
        finally
        {
            _tick.Release();
        }
    }

    /// <summary>Looks only at the streams that should be starting about now.</summary>
    internal async Task<LivestreamCheckResult> CheckNearStartAsync(CancellationToken cancellationToken = default)
    {
        await _tick.WaitAsync(cancellationToken);
        try
        {
            var now = _lastNearCheck = _utcNow();
            var near = (await _videos.GetWatchedLivestreamsAsync(MaxPerTick))
                .Where(v => v.LiveStatus == VideoLiveStatus.Upcoming && v.LiveStartsAt is { } start &&
                            start <= now + NearStartInterval && start >= now - NearStartFor)
                .ToList();
            if (near.Count == 0)
                return new LivestreamCheckResult(0, 0, 0, 0, 0, 0);
            using var activity = new LibraryActivity();
            return await CheckAsync(near, cancellationToken);
        }
        finally
        {
            _tick.Release();
        }
    }

    private void OnNotificationDismissed(object? sender, Guid notificationId)
    {
        foreach (var notice in _startNotices.Where(n => n.Value == notificationId))
            _startNotices.TryRemove(notice);
    }

    /// <summary>
    /// Hides the "is live" popups of streams that are no longer live. It reads the saved status, so it does not matter
    /// what saw the end: this watcher, a channel check, a finished recording, "Not a livestream" or a deleted video.
    /// </summary>
    internal async Task HideEndedNoticesAsync()
    {
        foreach (var notice in _startNotices)
        {
            if (await _videos.GetByIdAsync(notice.Key) is { LiveStatus: VideoLiveStatus.Live } || !_startNotices.TryRemove(notice))
                continue;
            _logger.LogInformation("Hiding the \"is live\" popup, the stream is no longer live: VideoId={VideoId}", notice.Key);
            _notifications.Dismiss(notice.Value);
        }
    }

    private void OnChangeSeenByCheck(object? sender, LivestreamChange change) =>
        LastChange = Task.Run(() => HandleChangeAsync(change));

    /// <summary>
    /// A channel or playlist check saw a stream start or end before the watcher did, and saved it: the same notification,
    /// alarm, recording and download follow as when the watcher sees it.
    /// </summary>
    private async Task HandleChangeAsync(LivestreamChange change)
    {
        // An aired premiere is an ordinary new video: it downloads also when streams are not watched
        var premiereAired = change is { From: VideoLiveStatus.Upcoming, To: VideoLiveStatus.NotLive };
        if (!Settings.Watch && !premiereAired)
            return;

        try
        {
            await _tick.WaitAsync();
            try
            {
                if (await _videos.GetLivestreamAsync(change.VideoId) is not { } video)
                {
                    _logger.LogInformation("Stream changed but it must not be checked: VideoId={VideoId}", change.VideoId);
                    return;
                }

                var tick = new Tick();
                if (premiereAired)
                    await PremiereAiredAsync(video, tick);
                else if (change is { From: VideoLiveStatus.Upcoming, To: VideoLiveStatus.Live })
                    await StartedAsync(video, tick);
                else if (change.From is VideoLiveStatus.Upcoming or VideoLiveStatus.Live && LiveStatusText.IsFinished(change.To))
                    await FinishedAsync(video, change.To, tick);
                else if (change is { From: VideoLiveStatus.PostLive, To: VideoLiveStatus.WasLive })
                    await RunEndActionAsync(video, tick);
                LogOperation(tick, 1);
            }
            finally
            {
                _tick.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not handle the change of stream {VideoId} a check saw", change.VideoId);
        }
    }

    private sealed class Tick
    {
        public List<string> Lines { get; } = [];
        public int WentLive { get; set; }
        public int Ended { get; set; }
        public int GaveUp { get; set; }
        public int Failed { get; set; }
        public int Queued { get; set; }
    }

    private async Task<LivestreamCheckResult> CheckAsync(IReadOnlyList<Video> watched, CancellationToken cancellationToken)
    {
        if (watched.Count == 0)
        {
            _logger.LogDebug("Livestream check: nothing to watch");
            return new LivestreamCheckResult(0, 0, 0, 0, 0, 0);
        }

        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation("Livestream check started: Watched={Count}", watched.Count);
        var tick = new Tick();
        tick.Lines.Add($"[{DateTime.Now:HH:mm:ss}] Checking {watched.Count} livestreams...");

        // One after another, so many watched streams do not hit the site at once
        foreach (var video in watched)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await CheckOneAsync(video, tick);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                tick.Failed++;
                tick.Lines.Add($"  FAILED: {video.Title}: {ex.Message}");
                _logger.LogError(ex, "Livestream check of {Url} failed", video.Url);
            }
        }

        var result = LogOperation(tick, watched.Count);
        _logger.LogInformation("{Summary} in {Duration}ms", result.Summary, stopwatch.ElapsedMilliseconds);
        return result;
    }

    private LivestreamCheckResult LogOperation(Tick tick, int watched)
    {
        var result = new LivestreamCheckResult(watched, tick.WentLive, tick.Ended, tick.GaveUp, tick.Failed, tick.Queued);
        // Only a check that changed something is shown in the operations list, so the list stays tidy
        if (result.HasChanges)
        {
            var log = _operationLog(Loc.T("LivestreamCheck.Title"));
            foreach (var line in tick.Lines)
                log.Line(line);
            log.Finish(tick.Failed == 0, result.Summary);
        }

        return result;
    }

    private async Task CheckOneAsync(Video video, Tick tick)
    {
        var now = _utcNow();
        var fetched = await _subscriptions.FetchVideoAsync(video.Url, video.Channel?.VpnRoute);
        VideoLiveStatus status;
        DateTime? startsAt;
        if (fetched.Success && fetched.Data != null)
        {
            status = LiveStatusText.FromVideoData(fetched.Data);
            startsAt = LiveStatusText.StartsAt(fetched.Data, status);
        }
        else if (LiveStatusText.IsNotStartedError(fetched.ErrorOutput, now, out startsAt))
        {
            status = VideoLiveStatus.Upcoming;
        }
        else
        {
            var error = string.Join(" ", YtDlpOutput.GetErrors(fetched.ErrorOutput)).Trim();
            if (await GaveUpOnGoneAsync(video, fetched.ErrorOutput, error, now, tick))
                return;

            // The status stays as it was; the next tick tries again
            tick.Failed++;
            tick.Lines.Add($"  FAILED: {video.Title}: {error}");
            _logger.LogWarning("Livestream check could not read {Url} ({Status}): {Error}", video.Url, video.LiveStatus, error);
            return;
        }

        _goneSince.Remove(video.Id);

        // A watched stream that no longer says it is one has ended
        if (status == VideoLiveStatus.NotLive && video.LiveStatus is VideoLiveStatus.Live or VideoLiveStatus.PostLive)
            status = VideoLiveStatus.WasLive;

        switch (video.LiveStatus, status)
        {
            case (VideoLiveStatus.Upcoming, VideoLiveStatus.Upcoming):
                await StillUpcomingAsync(video, startsAt, now, tick);
                break;
            case (VideoLiveStatus.Upcoming, VideoLiveStatus.Live):
                await WentLiveAsync(video, tick);
                break;
            case (VideoLiveStatus.Upcoming or VideoLiveStatus.Live, VideoLiveStatus.WasLive or VideoLiveStatus.PostLive):
                await EndedAsync(video, status, tick);
                break;
            case (VideoLiveStatus.PostLive, VideoLiveStatus.WasLive):
                if (!await SaveStatusAsync(video, VideoLiveStatus.WasLive, null))
                    break;
                tick.Lines.Add($"  READY: {video.Title}: the finished video is ready");
                await RunEndActionAsync(video, tick);
                break;
            case (VideoLiveStatus.PostLive, VideoLiveStatus.PostLive):
                if (now - (video.LiveStatusChangedAt ?? now) >= PostLiveLimit)
                {
                    _logger.LogWarning("Still processing after {Hours}h, handled as finished: {Url}", PostLiveLimit.TotalHours, video.Url);
                    if (!await SaveStatusAsync(video, VideoLiveStatus.WasLive, null))
                        break;
                    tick.Lines.Add($"  READY: {video.Title}: still processing after {PostLiveLimit.TotalHours:0} hours, handled as finished");
                    await RunEndActionAsync(video, tick);
                }
                else
                {
                    tick.Lines.Add($"  PROCESSING: {video.Title}");
                }

                break;
            case (VideoLiveStatus.Upcoming, VideoLiveStatus.NotLive):
                if (await SaveStatusAsync(video, VideoLiveStatus.NotLive, null))
                    await PremiereAiredAsync(video, tick);
                break;
            default:
                tick.Lines.Add($"  {LiveStatusText.CheckLabel(status, startsAt ?? video.LiveStartsAt) ?? status.ToString().ToUpperInvariant()}: {video.Title}");
                if (startsAt != null && startsAt != video.LiveStartsAt)
                    await SaveStatusAsync(video, video.LiveStatus, startsAt);
                break;
        }
    }

    /// <summary>
    /// A premiere has aired: sites then report an ordinary video, not a finished stream. It downloads like a video a
    /// check just found, by the rules and the auto-download of its channel or playlist. A choice for this stream, and
    /// "download the finished video" in Settings, go before that.
    /// </summary>
    private async Task PremiereAiredAsync(Video video, Tick tick)
    {
        tick.Ended++;
        var download = video.LiveDownloadOverride ??
                       (Settings.WhenStreamEnds == StreamEndAction.DownloadFinished && !video.SkipAutomaticDownload &&
                        video.Channel is not { DontDownload: true } ? true : null);
        var queued = 0;
        if (video.LiveRecording is LiveRecordingState.Complete or LiveRecordingState.Recording)
        {
            tick.Lines.Add($"  AIRED: {video.Title}: it was recorded");
        }
        else if (download == true)
        {
            await _queue.AddToQueueAsync(video.Url, Models.DownloadPriority.Normal, video.Channel?.VpnRoute);
            queued = 1;
        }
        else if (download == null && _autoDownload != null)
        {
            queued = await _autoDownload.QueueVideosForAutoDownloadAsync([video]);
        }

        tick.Queued += queued;
        tick.Lines.Add(queued > 0 ? $"  QUEUED: {video.Title}: it has aired" : $"  AIRED: {video.Title}: now an ordinary video, not downloaded by itself");
        _logger.LogInformation("Now an ordinary video, watching stops: {Url}, Queued={Queued}, Choice={Choice}", video.Url, queued, download);
    }

    /// <summary>
    /// Stops watching a stream that is gone for good, which would otherwise be asked for every few minutes for ever. A
    /// network failure, a rate limit or a login that is missing says nothing about the stream.
    /// </summary>
    private async Task<bool> GaveUpOnGoneAsync(Video video, string[]? output, string error, DateTime now, Tick tick)
    {
        var gone = DownloadService.ParseYtDlpError(output) is YtDlpErrorType.VideoUnavailable or YtDlpErrorType.ChannelUnavailable ||
                   error.Contains("private video", StringComparison.OrdinalIgnoreCase) ||
                   error.Contains("video is private", StringComparison.OrdinalIgnoreCase) ||
                   error.Contains("members-only", StringComparison.OrdinalIgnoreCase) ||
                   error.Contains("join this channel", StringComparison.OrdinalIgnoreCase);
        if (!gone)
            return false;

        if (_goneSince.TryAdd(video.Id, now) || now - _goneSince[video.Id] < GoneLimit)
            return false;

        _goneSince.Remove(video.Id);
        await SaveStatusAsync(video, video.LiveStatus == VideoLiveStatus.Upcoming ? VideoLiveStatus.NotLive : VideoLiveStatus.WasLive, null);
        tick.GaveUp++;
        tick.Lines.Add($"  GAVE UP: {video.Title}: {error}");
        _logger.LogInformation("Stopped watching a stream that is gone for {Hours} hours: {Url}, Error={Error}", GoneLimit.TotalHours, video.Url, error);
        return true;
    }

    private async Task StillUpcomingAsync(Video video, DateTime? startsAt, DateTime now, Tick tick)
    {
        var scheduled = startsAt ?? video.LiveStartsAt ?? video.LiveStatusChangedAt ?? video.CreatedAt;
        var giveUp = TimeSpan.FromHours(Math.Max(1, Settings.GiveUpHours));
        if (now - scheduled >= giveUp)
        {
            await SaveStatusAsync(video, VideoLiveStatus.NotLive, null);
            tick.GaveUp++;
            tick.Lines.Add($"  GAVE UP: {video.Title}: not started {giveUp.TotalHours:0} hours after its time");
            _logger.LogInformation("Stopped watching a stream that has not started: {Url}, Scheduled={Scheduled}, GiveUpHours={Hours}",
                video.Url, scheduled.ToString("o"), giveUp.TotalHours);
            return;
        }

        if (startsAt != null && startsAt != video.LiveStartsAt)
            await SaveStatusAsync(video, VideoLiveStatus.Upcoming, startsAt);
        tick.Lines.Add($"  {LiveStatusText.CheckLabel(VideoLiveStatus.Upcoming, startsAt ?? video.LiveStartsAt)}: {video.Title}");
    }

    private async Task WentLiveAsync(Video video, Tick tick)
    {
        if (await SaveStatusAsync(video, VideoLiveStatus.Live, null))
            await StartedAsync(video, tick);
    }

    private async Task StartedAsync(Video video, Tick tick)
    {
        tick.WentLive++;
        tick.Lines.Add($"  WENT LIVE: {video.Title}");
        var channel = video.Channel?.Name ?? video.Uploader ?? Loc.T("LivestreamMonitor.AChannel");
        _logger.LogInformation("Stream went live: {Url}, Channel={Channel}", video.Url, channel);

        var record = ShouldAutoRecord(video) && video.LiveRecording != LiveRecordingState.Recording;
        if (_browser.OpenOnStart(video, Settings))
            tick.Lines.Add($"  OPENED IN BROWSER: {video.Title}");

        if (video.LiveNotifyOverride ?? Settings.NotifyOnStart)
        {
            // The toast, and an OS notification when those are on; a click on that opens the stream, as in Tartube
            var notice = new AppNotification
            {
                Type = NotificationType.Info,
                Title = Loc.F("LivestreamMonitor.IsLive", channel, video.Title),
                Message = record ? Loc.T("LivestreamMonitor.RecordingItAsSettingsSubscriptions") : video.Title,
                ActionText = Loc.T("Common.OpenInBrowser"),
                OnAction = () => _browser.Open(video),
                OnDesktopClick = () => _browser.Open(video),
                SecondaryActionText = record || video.LiveRecording == LiveRecordingState.Recording ? null : Loc.T("Common.Record"),
                OnSecondaryAction = () => _ = RecordFromNotificationAsync(video),
                AutoDismissSeconds = 0
            };
            if (_startNotices.TryRemove(video.Id, out var earlier))
                _notifications.Dismiss(earlier);
            _startNotices[video.Id] = notice.Id;
            _notifications.ShowEvent(DesktopNotifications.AppEvent.LivestreamStarted, notice, screen: "Library");
        }
        else
        {
            _logger.LogInformation("Not notifying: start notifications are off, in Settings or for this stream");
        }

        if (_alarm.StreamStarted(video.Id, Settings, video.LiveAlarmOverride))
            tick.Lines.Add($"  ALARM: {video.Title}");

        if (record)
        {
            tick.Lines.Add($"  RECORDING: {video.Title}");
            await _recorder.RecordAsync(video);
        }
    }

    private async Task RecordFromNotificationAsync(Video video)
    {
        try
        {
            _logger.LogInformation("Record pressed on the notification: {Url}", video.Url);
            await _recorder.RecordAsync(video);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not record {Url}", video.Url);
        }
    }

    private bool ShouldAutoRecord(Video video) => video.LiveRecordOverride ?? Settings.AutoRecord switch
    {
        // "Don't download" on its channel: nothing records or downloads its videos by itself
        _ when video.SkipAutomaticDownload || video.Channel is { DontDownload: true } => false,
        AutoRecordMode.AllChannels => true,
        AutoRecordMode.AutoDownloadChannels => video.Channel is { IsSubscribed: true, AutoDownload: true },
        _ => false
    };

    private async Task EndedAsync(Video video, VideoLiveStatus status, Tick tick)
    {
        if (await SaveStatusAsync(video, status, null))
            await FinishedAsync(video, status, tick);
    }

    private async Task FinishedAsync(Video video, VideoLiveStatus status, Tick tick)
    {
        tick.Ended++;
        tick.Lines.Add($"  ENDED: {video.Title}{(status == VideoLiveStatus.PostLive ? " (the site is still processing it)" : string.Empty)}");
        _logger.LogInformation("Stream ended: {Url}, Status={Status}", video.Url, status);

        // A stream whose notifications were turned off tells nothing at its end either
        if (Settings.NotifyOnEnd && video.LiveNotifyOverride != false)
        {
            _notifications.ShowEvent(DesktopNotifications.AppEvent.LivestreamEnded, new AppNotification
            {
                Type = NotificationType.Info,
                Title = Loc.F("LivestreamMonitor.HasEnded", video.Title),
                Message = video.Channel?.Name ?? video.Uploader ?? string.Empty,
                AutoDismissSeconds = 8
            }, screen: "Library");
        }

        // The finished video can only be downloaded once the site has processed it
        if (status == VideoLiveStatus.WasLive)
            await RunEndActionAsync(video, tick);
    }

    /// <returns>Whether the status changed now; false when a check saw it first or "Not a livestream" was chosen.</returns>
    private async Task<bool> SaveStatusAsync(Video video, VideoLiveStatus status, DateTime? startsAt)
    {
        // The choices may have changed while the watcher was fetching this batch.
        var update = await _videos.UpdateLiveStatusAsync(video.Id, status, startsAt);
        (video.LiveNotifyOverride, video.LiveAlarmOverride, video.LiveOpenOverride, video.LiveRecordOverride, video.LiveDownloadOverride) = update.Actions;
        video.LiveStatus = status;
        video.LiveStartsAt = startsAt ?? video.LiveStartsAt;
        return update.Changed;
    }

    /// <summary>
    /// A stream that has finished: a complete recording is the video, unless this stream was chosen to be downloaded;
    /// otherwise the setting decides whether the finished video is downloaded, through the queue like any channel video.
    /// </summary>
    private async Task RunEndActionAsync(Video watched, Tick tick)
    {
        var video = await _videos.GetByIdAsync(watched.Id) ?? watched;
        var recorded = video.LiveRecording == LiveRecordingState.Complete;
        if (recorded && video.LiveDownloadOverride != true)
        {
            tick.Lines.Add($"  RECORDED: {video.Title}: the recording is complete");
            _logger.LogInformation("Stream ended with a complete recording; nothing more to do: {Url}", video.Url);
            return;
        }

        if (video.LiveRecording == LiveRecordingState.Recording)
        {
            tick.Lines.Add($"  RECORDING: {video.Title}: the recording ends with the stream");
            return;
        }

        var action = Settings.WhenStreamEnds;
        if (action == StreamEndAction.Automatic)
            action = video.Channel is { IsSubscribed: true, AutoDownload: true, DontDownload: false } ? StreamEndAction.DownloadFinished : StreamEndAction.DoNothing;
        // "Don't download" on its channel: the finished stream stays in the library, not downloaded. A choice for
        // this stream goes before both.
        var download = video.LiveDownloadOverride ??
                       (!watched.SkipAutomaticDownload && !video.SkipAutomaticDownload && video.Channel is not { DontDownload: true } &&
                        (action == StreamEndAction.DownloadFinished ||
                         (action == StreamEndAction.DownloadIfInterrupted && video.LiveRecording == LiveRecordingState.Interrupted)));
        _logger.LogInformation("Stream finished: {Url}, Recording={Recording}, Setting={Setting}, Action={Action}, Download={Download}",
            video.Url, video.LiveRecording, Settings.WhenStreamEnds, action, download);
        if (!download)
        {
            tick.Lines.Add($"  FINISHED: {video.Title}: nothing to do ({action})");
            return;
        }

        // "Always simulate" only checks the finished video: its recording stays the video's file
        if (await _videos.FindAlwaysSimulateAsync(video.Url) == null)
            await SetRecordingAsideAsync(video);
        await ClearEndedRecordingsAsync(video.Url);
        if (recorded)
        {
            // yt-dlp's archive may list the recording, which would skip the finished video
            await _queue.AddToQueueAsync(video.Url, Models.DownloadPriority.Normal, video.Channel?.VpnRoute, null, null, false, null,
                new Models.DownloadChoices(IsRedownload: true));
        }
        else
        {
            await _queue.AddToQueueAsync(video.Url, Models.DownloadPriority.Normal, video.Channel?.VpnRoute);
        }

        tick.Queued++;
        tick.Lines.Add($"  QUEUED: {video.Title}: the finished video");
    }

    /// <summary>
    /// The finished video downloads under the video's name; a recording already there is kept beside it as
    /// "Title (live recording).ts", a file that goes with the video.
    /// </summary>
    private async Task SetRecordingAsideAsync(Video video)
    {
        var recording = video.FilePath;
        if (string.IsNullOrEmpty(recording) || !File.Exists(recording))
            return;

        var aside = LiveRecordingFiles.AsideName(recording);
        try
        {
            File.Move(recording, aside, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not set the recording {File} aside; the finished video is not downloaded over it", recording);
            throw;
        }

        var tracked = await _videos.GetByIdForEditAsync(video.Id);
        if (tracked != null)
        {
            tracked.FilePath = null;
            tracked.FileSizeBytes = null;
            tracked.Status = Models.Data.DownloadStatus.Queued;
            await _videos.UpdateAsync(tracked);
        }

        _logger.LogInformation("Recording kept beside the finished video: {From} -> {To}", recording, aside);
    }

    /// <summary>A stopped or failed recording row in the queue would keep the finished video from being queued.</summary>
    private async Task ClearEndedRecordingsAsync(string url)
    {
        foreach (var row in _queue.QueueItems.Where(q => q.Url == url && q.IsLiveRecording &&
                                                         q.Status is not (Models.DownloadStatus.Downloading or Models.DownloadStatus.Complete)).ToList())
        {
            await _queue.RemoveFromQueueAsync(row.QueueId);
        }
    }
}

/// <summary>An alarm that never sounds, for monitors made without one.</summary>
internal sealed class SilentAlarm : ILivestreamAlarm
{
    public static readonly SilentAlarm Instance = new();

    public bool StreamStarted(int videoId, LivestreamSettings settings, bool? alarmOverride = null) => false;

    public bool PlayChosen(LivestreamSettings settings) => false;
}
