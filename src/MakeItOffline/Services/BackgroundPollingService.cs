using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Checks all subscriptions for new videos while the app runs, every
/// <see cref="AppSettings.SubscriptionPollingIntervalMinutes"/> minutes. A change of the interval, or of
/// <see cref="AppSettings.SubscriptionBackgroundChecks"/>, applies at once: the next check is counted again from now.
/// Only one check runs at a time. Schedules are separate (<see cref="SchedulerService"/>) and run when this is off.
/// </summary>
public class BackgroundPollingService : IDisposable
{
    /// <summary>The shortest wait between two background checks, whatever the settings file holds.</summary>
    public const int MinimumIntervalMinutes = 5;

    private readonly ISubscriptionService _subscriptionService;
    private readonly AutoDownloadService? _autoDownloadService;
    private readonly AppSettings _settings;
    private readonly ILoggerService _logger;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private ITimer? _timer;
    private long _generation;
    private bool _isRunning;
    private bool _isChecking;
    private bool _disposed;
    private DateTimeOffset? _nextCheckAt;

    public BackgroundPollingService(
        ISubscriptionService subscriptionService,
        AppSettings settings,
        AutoDownloadService? autoDownloadService = null,
        TimeProvider? timeProvider = null)
    {
        _logger = LoggerService.ForContext<BackgroundPollingService>();
        _subscriptionService = subscriptionService;
        _autoDownloadService = autoDownloadService;
        _settings = settings;
        _time = timeProvider ?? TimeProvider.System;
        _settings.PropertyChanged += OnSettingsChanged;

        _logger.LogInformation("BackgroundPollingService initialized: Enabled={Enabled}, PollingInterval={IntervalMinutes}min, AutoDownload={AutoDownloadEnabled}",
            settings.SubscriptionBackgroundChecks,
            settings.SubscriptionPollingIntervalMinutes,
            autoDownloadService != null);
    }

    /// <summary>Raised when the next check time changes: a check starts or ends, or the settings change.</summary>
    public event EventHandler? NextCheckChanged;

    /// <summary>When the next background check runs, or null when none is planned (off, stopped or checking).</summary>
    public DateTimeOffset? NextCheckAt
    {
        get { lock (_gate) return _nextCheckAt; }
    }

    public bool IsRunning
    {
        get { lock (_gate) return _isRunning; }
    }

    /// <summary>True while a background check runs.</summary>
    public bool IsChecking
    {
        get { lock (_gate) return _isChecking; }
    }

    /// <summary>The check that runs now, if any (for tests).</summary>
    internal Task? CurrentCheck { get; private set; }

    /// <summary>
    /// Start the background checks. The first check runs right away when background checks are on.
    /// </summary>
    public void Start()
    {
        bool checkNow;
        lock (_gate)
        {
            if (_isRunning || _disposed)
                return;

            _isRunning = true;
            // A check left over from before a Stop is still running: it plans the next one when it ends
            checkNow = _settings.SubscriptionBackgroundChecks && !_isChecking;
            if (checkNow)
            {
                _isChecking = true;
                _generation++;
            }
            else
            {
                ScheduleLocked();
            }
        }

        _logger.LogInformation("Background checks started: Enabled={Enabled}, Interval={IntervalMinutes}min",
            _settings.SubscriptionBackgroundChecks, IntervalMinutes);
        RaiseNextCheckChanged();

        if (checkNow)
            CurrentCheck = Task.Run(RunCheckAsync);
    }

    /// <summary>
    /// Stop the background checks. A check that runs now finishes, and no other is planned.
    /// </summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (!_isRunning)
                return;

            _isRunning = false;
            _generation++;
            _timer?.Dispose();
            _timer = null;
            _nextCheckAt = null;
        }

        _logger.LogInformation("Background polling service stopped");
        RaiseNextCheckChanged();
    }

    private CancellationTokenSource _stopCheck = new();

    /// <summary>Ends the check that runs now, for "Stop checks and downloads"; the next one is planned as usual.</summary>
    public void StopCheck() => Interlocked.Exchange(ref _stopCheck, new CancellationTokenSource()).Cancel();

    private int IntervalMinutes => Math.Max(MinimumIntervalMinutes, _settings.SubscriptionPollingIntervalMinutes);

    /// <summary>Plans the next check from now, or none when background checks are off. Call with the lock held.</summary>
    private void ScheduleLocked()
    {
        _generation++;
        _timer?.Dispose();
        _timer = null;
        _nextCheckAt = null;
        if (!_isRunning || _isChecking || !_settings.SubscriptionBackgroundChecks)
            return;

        var due = TimeSpan.FromMinutes(IntervalMinutes);
        var generation = _generation;
        _nextCheckAt = _time.GetUtcNow() + due;
        // A new one-shot timer each time: a call of an older timer is told apart by its generation and ignored
        _timer = _time.CreateTimer(_ => OnTimer(generation), null, due, Timeout.InfiniteTimeSpan);
    }

    private void OnTimer(long generation)
    {
        lock (_gate)
        {
            if (!_isRunning || _isChecking || generation != _generation || !_settings.SubscriptionBackgroundChecks)
                return;

            _isChecking = true;
            _nextCheckAt = null;
            _timer?.Dispose();
            _timer = null;
        }

        RaiseNextCheckChanged();
        CurrentCheck = RunCheckAsync();
    }

    private async Task RunCheckAsync()
    {
        try
        {
            await CheckAllSubscriptionsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking subscriptions in background polling");
        }
        finally
        {
            DateTimeOffset? next;
            lock (_gate)
            {
                _isChecking = false;
                ScheduleLocked();
                next = _nextCheckAt;
            }

            _logger.LogDebug("Background check finished, next check at {NextCheckAt}", Describe(next));
            RaiseNextCheckChanged();
        }
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(AppSettings.SubscriptionPollingIntervalMinutes) or nameof(AppSettings.SubscriptionBackgroundChecks)))
            return;

        DateTimeOffset? next;
        bool checking;
        lock (_gate)
        {
            if (!_isRunning || _disposed)
                return;

            checking = _isChecking;
            // While a check runs, the next one is planned when it ends, with the new settings
            if (!checking)
                ScheduleLocked();
            next = _nextCheckAt;
        }

        _logger.LogInformation("Background check settings changed: Enabled={Enabled}, Interval={IntervalMinutes}min, NextCheckAt={NextCheckAt}, CheckRunning={Checking}",
            _settings.SubscriptionBackgroundChecks, IntervalMinutes, Describe(next), checking);
        RaiseNextCheckChanged();
    }

    private static string Describe(DateTimeOffset? next) => next?.ToString("O", CultureInfo.InvariantCulture) ?? "none";

    private void RaiseNextCheckChanged()
    {
        try
        {
            NextCheckChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A handler of NextCheckChanged failed");
        }
    }

    /// <summary>
    /// The line shown next to the setting: "Next check at 14:05", "Background checks are off", or
    /// "Checking subscriptions now". Empty when the checks have not started.
    /// </summary>
    /// <param name="text">Looks up a text of the interface catalog by key.</param>
    public string DescribeNextCheck()
    {
        if (!_settings.SubscriptionBackgroundChecks)
            return Loc.T("Subscriptions.BackgroundChecksOff");

        DateTimeOffset? next;
        lock (_gate)
        {
            if (_isChecking)
                return Loc.T("Subscriptions.CheckingNow");
            if (!_isRunning)
                return string.Empty;
            next = _nextCheckAt;
        }

        if (next is not { } at)
            return string.Empty;

        var zone = _time.LocalTimeZone;
        var local = TimeZoneInfo.ConvertTime(at, zone);
        var today = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), zone).Date;
        return Loc.F("Subscriptions.NextCheckAt", local.Date == today ? Loc.Text($"{local:t}") : Loc.Text($"{local:g}"));
    }

    /// <summary>
    /// Manually trigger a check of all subscriptions
    /// </summary>
    public async Task CheckAllSubscriptionsAsync()
    {
        var stop = Volatile.Read(ref _stopCheck).Token;
        using var activity = new LibraryActivity();
        using var session = DownloadSessionTracker.EnterCheck();
        var stopwatch = Stopwatch.StartNew();
        _logger.LogDebug("CheckAllSubscriptionsAsync started (background polling)");
        var mayHaveAdded = true;

        try
        {
            _logger.LogInformation("Background polling: Checking all subscriptions for new videos...");

            var newVideos = await _subscriptionService.CheckAllSubscriptionsForNewVideosAsync(stop);
            stop.ThrowIfCancellationRequested();

            // Convert IEnumerable to list to get count and reuse
            var newVideosList = new System.Collections.Generic.List<Models.Data.Video>(newVideos);
            var count = newVideosList.Count;
            mayHaveAdded = count > 0;

            // Trigger auto-download for new videos from subscriptions with AutoDownload=true
            var queuedCount = 0;
            if (_autoDownloadService != null && count > 0)
            {
                try
                {
                    // Pass already-fetched videos to avoid duplicate subscription check
                    queuedCount = await _autoDownloadService.QueueVideosForAutoDownloadAsync(newVideosList);
                    _logger.LogInformation("Auto-download: Queued {QueuedCount} videos for download", queuedCount);
                }
                catch (Exception autoDownloadEx)
                {
                    _logger.LogError(autoDownloadEx, "Auto-download failed after polling");
                }
            }

            stopwatch.Stop();

            _logger.LogPerformance("BackgroundPollingCheck", stopwatch.Elapsed, new
            {
                NewVideosFound = count,
                VideosQueued = queuedCount,
                PollingIntervalMinutes = _settings.SubscriptionPollingIntervalMinutes
            });

            _logger.LogInformation("Background polling completed: Found {Count} new videos, queued {QueuedCount} for download in {Duration}s",
                count, queuedCount, stopwatch.Elapsed.TotalSeconds);
            // Older videos held back from automatic downloads are not news
            var newCount = newVideosList.FindAll(v => !v.IsHeldOlderVideo).Count;
            if (newCount > 0)
                ChannelCheckRunner.RaiseNewVideosFound(Loc.T("Subscriptions.YourSubscriptions"), newCount);
            else
                OperationNotices.Raise(Loc.T("OperationNotices.SubscriptionCheck"), Loc.T("Subscriptions.NoNewVideosFound"));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            _logger.LogInformation("Background polling stopped by the user after {Duration}s", stopwatch.Elapsed.TotalSeconds);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Background polling failed after {Duration}ms", stopwatch.ElapsedMilliseconds);
            throw;
        }
        finally
        {
            if (mayHaveAdded)
                ChannelCheckRunner.RaiseVideosAdded();
            // Only now: the downloads of what was found do not wait for them
            _ = _subscriptionService.RunAfterChecksAsync();
        }
    }

    /// <summary>
    /// Get the current polling interval in minutes
    /// </summary>
    public int GetPollingIntervalMinutes()
    {
        return _settings.SubscriptionPollingIntervalMinutes;
    }

    /// <summary>
    /// Change the polling interval. It applies at once: the next check is counted from now.
    /// </summary>
    public void UpdatePollingInterval(int intervalMinutes)
    {
        _settings.SubscriptionPollingIntervalMinutes = intervalMinutes;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        Stop();
        lock (_gate)
        {
            _disposed = true;
        }

        _settings.PropertyChanged -= OnSettingsChanged;
        GC.SuppressFinalize(this);
    }
}
