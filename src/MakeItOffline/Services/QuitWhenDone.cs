using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Quits Jo3ba when the downloads are done, like Tartube's "shut down Tartube when downloads finish" and its scheduled
/// downloads' shut down option. Only the app quits, the way Quit in the tray does; the computer is never shut down.
/// <list type="bullet">
/// <item>Settings → Downloads → <see cref="AppSettings.QuitWhenDownloadsFinish"/>: after a download ends and nothing
/// is queued or downloading any more.</item>
/// <item>A schedule with <see cref="Models.Data.ScheduledDownload.QuitWhenFinished"/>: once its run is over (its checks
/// done and what they queued) and nothing is queued or downloading.</item>
/// </list>
/// Before quitting it says so and waits <see cref="DefaultGrace"/>; a download that starts meanwhile, or
/// <b>Stay open</b> on the notice, keeps Jo3ba open.
/// </summary>
public sealed class QuitWhenDone : IDisposable
{
    /// <summary>How long Jo3ba waits, after saying it will quit, before it quits.</summary>
    public static readonly TimeSpan DefaultGrace = TimeSpan.FromSeconds(30);

    private readonly IDownloadQueueManager _queue;
    private readonly AppSettings _settings;
    private readonly INotificationService? _notifications;
    private readonly Action _quit;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeSpan _grace;
    private readonly ILoggerService _logger;
    private readonly object _lock = new();
    private readonly List<string> _schedules = [];
    private CancellationTokenSource? _countdown;
    private bool _quitting;

    /// <param name="quit">Closes the app; by default the way Quit in the tray does.</param>
    /// <param name="delay">Waits; <see cref="Task.Delay(TimeSpan, CancellationToken)"/> by default.</param>
    /// <param name="grace">How long to wait before quitting; <see cref="DefaultGrace"/> by default.</param>
    public QuitWhenDone(IDownloadQueueManager queue, AppSettings settings, INotificationService? notifications = null,
        Action? quit = null, Func<TimeSpan, CancellationToken, Task>? delay = null, TimeSpan? grace = null)
    {
        _queue = queue;
        _settings = settings;
        _notifications = notifications;
        _quit = quit ?? QuitApp;
        _delay = delay ?? Task.Delay;
        _grace = grace ?? DefaultGrace;
        _logger = LoggerService.ForContext<QuitWhenDone>();
        _queue.DownloadEnded += OnDownloadEnded;
    }

    /// <summary>The schedules whose finished run waits for the downloads to end before Jo3ba quits.</summary>
    public IReadOnlyList<string> WaitingSchedules
    {
        get
        {
            lock (_lock)
                return _schedules.ToList();
        }
    }

    /// <summary>Whether Jo3ba quits once the downloads are done.</summary>
    public bool IsArmed => _settings.QuitWhenDownloadsFinish || WaitingSchedules.Count > 0;

    /// <summary>Whether the count-down before quitting is running.</summary>
    public bool IsCountingDown
    {
        get
        {
            lock (_lock)
                return _countdown != null;
        }
    }

    /// <summary>Nothing is queued or downloading. Paused, finished, failed and cancelled downloads do not wait.</summary>
    public static bool IsIdle(IEnumerable<DownloadItem>? items) =>
        items == null || !items.Any(item => item.Status is DownloadStatus.Queued or DownloadStatus.Downloading);

    /// <summary>
    /// A run of the schedule has finished and it quits Jo3ba: quit once its downloads, and any others, are done.
    /// </summary>
    public Task ScheduleFinishedAsync(string scheduleName)
    {
        lock (_lock)
        {
            if (!_schedules.Contains(scheduleName, StringComparer.Ordinal))
                _schedules.Add(scheduleName);
        }

        _logger.LogInformation("Schedule {ScheduleName} finished its run: Jo3ba quits once nothing is queued or downloading", scheduleName);
        return CheckAsync($"schedule {scheduleName} finished");
    }

    /// <summary>Keeps Jo3ba open: stops the count-down and forgets the schedules that waited.</summary>
    public void StayOpen()
    {
        CancellationTokenSource? countdown;
        lock (_lock)
        {
            countdown = _countdown;
            _countdown = null;
            _schedules.Clear();
        }

        countdown?.Cancel();
        _logger.LogInformation("Stay open chosen: Jo3ba does not quit now{Setting}",
            _settings.QuitWhenDownloadsFinish ? "; it quits again after the next downloads, as Settings → Downloads says" : string.Empty);
    }

    private void OnDownloadEnded(object? sender, DownloadItem item) => _ = CheckAsync($"download ended ({item.Status})");

    /// <summary>Starts the count-down when Jo3ba should quit now, then quits unless something changed meanwhile.</summary>
    internal async Task CheckAsync(string reason)
    {
        if (!IsArmed || !IsQueueIdle())
            return;

        CancellationTokenSource countdown;
        lock (_lock)
        {
            if (_countdown != null || _quitting)
                return;
            countdown = new CancellationTokenSource();
            _countdown = countdown;
        }

        var why = Reason();
        _logger.LogInformation("All downloads are done ({Reason}): Jo3ba quits in {Seconds} seconds because {Why}",
            reason, (int)_grace.TotalSeconds, why);
        _notifications?.Show(new AppNotification
        {
            Type = NotificationType.Info,
            Title = Loc.T("QuitWhenDone.Title"),
            Message = Loc.F("QuitWhenDone.Message", (int)_grace.TotalSeconds),
            ActionText = Loc.T("QuitWhenDone.StayOpen"),
            OnAction = StayOpen,
            AutoDismissSeconds = (int)_grace.TotalSeconds
        });

        try
        {
            await _delay(_grace, countdown.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_countdown, countdown))
                    _countdown = null;
            }
        }

        if (!IsArmed)
        {
            _logger.LogInformation("Not quitting: quitting when downloads finish was turned off meanwhile");
            return;
        }

        if (!IsQueueIdle())
        {
            _logger.LogInformation("Not quitting: a download was queued meanwhile; Jo3ba quits once it is done");
            return;
        }

        lock (_lock)
        {
            if (_quitting)
                return;
            _quitting = true;
        }

        _logger.LogInformation("Quitting Jo3ba: all downloads are done and {Why}", why);
        _quit();
    }

    /// <summary>
    /// <see cref="IsIdle"/> for the queue. The list may change on the UI thread while it is read here; then it is
    /// read again.
    /// </summary>
    private bool IsQueueIdle()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return IsIdle(_queue.QueueItems?.ToArray());
            }
            catch (InvalidOperationException) when (attempt < 5)
            {
                Thread.Sleep(20);
            }
        }
    }

    private string Reason()
    {
        var schedules = WaitingSchedules;
        var parts = new List<string>();
        if (_settings.QuitWhenDownloadsFinish)
            parts.Add("Settings → Downloads says to quit when downloads finish");
        if (schedules.Count > 0)
            parts.Add($"schedule {string.Join(", ", schedules)} quits when finished");
        return string.Join(" and ", parts);
    }

    /// <summary>Closes the app the way Quit in the tray does: its own closing stops downloads and saves.</summary>
    private static void QuitApp() => Dispatcher.UIThread.Post(() =>
    {
        if (global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.TryShutdown();
    });

    public void Dispose()
    {
        _queue.DownloadEnded -= OnDownloadEnded;
        lock (_lock)
        {
            _countdown?.Cancel();
            _countdown = null;
        }
    }
}
