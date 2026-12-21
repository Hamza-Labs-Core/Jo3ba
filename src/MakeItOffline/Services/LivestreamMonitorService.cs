using System;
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
            var parts = new List<string> { $"{Watched} watched" };
            if (WentLive > 0) parts.Add($"{WentLive} went live");
            if (Ended > 0) parts.Add($"{Ended} ended");
            if (GaveUp > 0) parts.Add($"{GaveUp} no longer watched");
            if (Queued > 0) parts.Add($"{Queued} queued for download");
            if (Failed > 0) parts.Add($"{Failed} could not be checked");
            return $"Livestream check: {string.Join(", ", parts)}";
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
    private readonly ILivestreamAlarm _alarm;
    private readonly ILoggerService _logger;
    private readonly SemaphoreSlim _tick = new(1, 1);
    private CancellationTokenSource? _loop;
    private DateTime _lastCheck = DateTime.MinValue;

    public LivestreamMonitorService(
        IVideoRepository videos,
        ISubscriptionService subscriptions,
        INotificationService notifications,
        ILivestreamRecorder recorder,
        IDownloadQueueManager queue,
        AppSettings settings,
        ILivestreamAlarm alarm,
        LivestreamBrowser browser)
        : this(videos, subscriptions, notifications, recorder, queue, settings, null, null, browser, alarm)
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
        ILivestreamAlarm? alarm = null)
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
        // Tests that give no alarm hear nothing
        _alarm = alarm ?? SilentAlarm.Instance;
        _logger = LoggerService.ForContext<LivestreamMonitorService>();
    }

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
            _lastCheck = _utcNow();
            return await CheckAsync(cancellationToken);
        }
        finally
        {
            _tick.Release();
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

    private async Task<LivestreamCheckResult> CheckAsync(CancellationToken cancellationToken)
    {
        var watched = await _videos.GetWatchedLivestreamsAsync(MaxPerTick);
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

        var result = new LivestreamCheckResult(watched.Count, tick.WentLive, tick.Ended, tick.GaveUp, tick.Failed, tick.Queued);
        _logger.LogInformation("{Summary} in {Duration}ms", result.Summary, stopwatch.ElapsedMilliseconds);

        // Only a check that changed something is shown in the operations list, so the list stays tidy
        if (result.HasChanges)
        {
            var log = _operationLog("Livestream check");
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
            // The status stays as it was; the next tick tries again
            tick.Failed++;
            var error = string.Join(" ", YtDlpOutput.GetErrors(fetched.ErrorOutput)).Trim();
            tick.Lines.Add($"  FAILED: {video.Title}: {error}");
            _logger.LogWarning("Livestream check could not read {Url} ({Status}): {Error}", video.Url, video.LiveStatus, error);
            return;
        }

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
                await SaveStatusAsync(video, VideoLiveStatus.WasLive, null);
                tick.Lines.Add($"  READY: {video.Title}: the finished video is ready");
                await RunEndActionAsync(video, tick);
                break;
            case (VideoLiveStatus.PostLive, VideoLiveStatus.PostLive):
                if (now - (video.LiveStatusChangedAt ?? now) >= PostLiveLimit)
                {
                    _logger.LogWarning("Still processing after {Hours}h, handled as finished: {Url}", PostLiveLimit.TotalHours, video.Url);
                    await SaveStatusAsync(video, VideoLiveStatus.WasLive, null);
                    tick.Lines.Add($"  READY: {video.Title}: still processing after {PostLiveLimit.TotalHours:0} hours, handled as finished");
                    await RunEndActionAsync(video, tick);
                }
                else
                {
                    tick.Lines.Add($"  PROCESSING: {video.Title}");
                }

                break;
            case (VideoLiveStatus.Upcoming, VideoLiveStatus.NotLive):
                await SaveStatusAsync(video, VideoLiveStatus.NotLive, null);
                tick.GaveUp++;
                tick.Lines.Add($"  NOT A STREAM: {video.Title}: no longer watched");
                _logger.LogInformation("No longer a stream, watching stops: {Url}", video.Url);
                break;
            default:
                tick.Lines.Add($"  {LiveStatusText.CheckLabel(status, startsAt ?? video.LiveStartsAt) ?? status.ToString().ToUpperInvariant()}: {video.Title}");
                if (startsAt != null && startsAt != video.LiveStartsAt)
                    await SaveStatusAsync(video, video.LiveStatus, startsAt);
                break;
        }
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
        await SaveStatusAsync(video, VideoLiveStatus.Live, null);
        tick.WentLive++;
        tick.Lines.Add($"  WENT LIVE: {video.Title}");
        var channel = video.Channel?.Name ?? video.Uploader ?? Loc.T("LivestreamMonitor.AChannel");
        _logger.LogInformation("Stream went live: {Url}, Channel={Channel}", video.Url, channel);

        var record = ShouldAutoRecord(video) && video.LiveRecording != LiveRecordingState.Recording;
        if (_browser.OpenOnStart(video, Settings))
            tick.Lines.Add($"  OPENED IN BROWSER: {video.Title}");

        if (Settings.NotifyOnStart)
        {
            // The toast, and an OS notification when those are on; a click on that shows the Library
            _notifications.ShowEvent(DesktopNotifications.AppEvent.LivestreamStarted, new AppNotification
            {
                Type = NotificationType.Info,
                Title = $"{channel} is live: {video.Title}",
                Message = record ? Loc.T("LivestreamMonitor.RecordingItAsSettingsSubscriptions") : video.Title,
                ActionText = Loc.T("Common.OpenInBrowser"),
                OnAction = () => _browser.Open(video),
                SecondaryActionText = record || video.LiveRecording == LiveRecordingState.Recording ? null : Loc.T("Common.Record"),
                OnSecondaryAction = () => _ = RecordFromNotificationAsync(video),
                AutoDismissSeconds = 0
            }, screen: "Library");
        }
        else
        {
            _logger.LogInformation("Not notifying: notifications for started streams are off");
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

    private bool ShouldAutoRecord(Video video) => Settings.AutoRecord switch
    {
        // "Don't download" on its channel: nothing records or downloads its videos by itself
        _ when video.SkipAutomaticDownload || video.Channel is { DontDownload: true } => false,
        AutoRecordMode.AllChannels => true,
        AutoRecordMode.AutoDownloadChannels => video.Channel is { IsSubscribed: true, AutoDownload: true },
        _ => false
    };

    private async Task EndedAsync(Video video, VideoLiveStatus status, Tick tick)
    {
        await SaveStatusAsync(video, status, null);
        tick.Ended++;
        tick.Lines.Add($"  ENDED: {video.Title}{(status == VideoLiveStatus.PostLive ? " (the site is still processing it)" : string.Empty)}");
        _logger.LogInformation("Stream ended: {Url}, Status={Status}", video.Url, status);

        if (Settings.NotifyOnEnd)
        {
            _notifications.ShowEvent(DesktopNotifications.AppEvent.LivestreamEnded, new AppNotification
            {
                Type = NotificationType.Info,
                Title = $"{video.Title} has ended",
                Message = video.Channel?.Name ?? video.Uploader ?? string.Empty,
                AutoDismissSeconds = 8
            }, screen: "Library");
        }

        // The finished video can only be downloaded once the site has processed it
        if (status == VideoLiveStatus.WasLive)
            await RunEndActionAsync(video, tick);
    }

    private async Task SaveStatusAsync(Video video, VideoLiveStatus status, DateTime? startsAt)
    {
        // The alarm may have changed while the watcher was fetching this batch.
        var update = await _videos.UpdateLiveStatusAsync(video.Id, status, startsAt);
        video.LiveAlarmOverride = update.AlarmOverride;
        video.LiveStatus = status;
        video.LiveStartsAt = startsAt ?? video.LiveStartsAt;
    }

    /// <summary>
    /// A stream that has finished: a complete recording is the video; otherwise the setting decides whether the
    /// finished video is downloaded, through the queue like any channel video.
    /// </summary>
    private async Task RunEndActionAsync(Video watched, Tick tick)
    {
        var video = await _videos.GetByIdAsync(watched.Id) ?? watched;
        if (video.LiveRecording == LiveRecordingState.Complete)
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
        // "Don't download" on its channel: the finished stream stays in the library, not downloaded
        var download = !watched.SkipAutomaticDownload && !video.SkipAutomaticDownload && video.Channel is not { DontDownload: true } &&
                       (action == StreamEndAction.DownloadFinished ||
                        (action == StreamEndAction.DownloadIfInterrupted && video.LiveRecording == LiveRecordingState.Interrupted));
        _logger.LogInformation("Stream finished: {Url}, Recording={Recording}, Setting={Setting}, Action={Action}, Download={Download}",
            video.Url, video.LiveRecording, Settings.WhenStreamEnds, action, download);
        if (!download)
        {
            tick.Lines.Add($"  FINISHED: {video.Title}: nothing to do ({action})");
            return;
        }

        await SetRecordingAsideAsync(video);
        await ClearEndedRecordingsAsync(video.Url);
        await _queue.AddToQueueAsync(video.Url, Models.DownloadPriority.Normal, video.Channel?.VpnRoute);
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
