using System;
using System.Threading;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// A session is like one of Tartube's operations: it starts with the first check or download while none runs, and ends
/// when no check runs and the queue has nothing left to download. The Library's Recent view can show what was found or
/// downloaded since the latest one started (LI5, Settings: 0 days).
/// </summary>
public sealed class DownloadSessionTracker
{
    private readonly AppSettings _settings;
    private readonly ILoggerService _logger;
    private readonly object _sync = new();
    private bool _downloading;
    private int _checks;

    public DownloadSessionTracker(AppSettings settings)
    {
        _settings = settings;
        _logger = LoggerService.ForContext<DownloadSessionTracker>();
    }

    /// <summary>The app's sessions, which checks join (<see cref="EnterCheck"/>); set once at start-up.</summary>
    internal static DownloadSessionTracker? Current { get; set; }

    /// <summary>Whether the queue is about to download something, so that what a check queued stays in its session.</summary>
    internal Func<bool>? DownloadsWaiting { get; set; }

    /// <summary>Whether a session is running.</summary>
    public bool IsOpen { get { lock (_sync) return _downloading || _checks > 0; } }

    /// <summary>A check, or a run of several checks, in the app's session until the result is disposed.</summary>
    internal static IDisposable? EnterCheck() => Current?.CheckStarting(DateTime.UtcNow);

    /// <summary>A download starts: a new session begins when none is running. Returns whether one began.</summary>
    public bool DownloadStarting(DateTime utcNow)
    {
        bool began;
        lock (_sync)
        {
            began = !_downloading && _checks == 0;
            _downloading = true;
        }

        if (began)
            Begin(utcNow);
        return began;
    }

    /// <summary>A check starts: a new session begins when none is running. It ends with the last check and download.</summary>
    public IDisposable CheckStarting(DateTime utcNow)
    {
        bool began;
        lock (_sync)
            began = _checks++ == 0 && !_downloading;

        if (began)
            Begin(utcNow);
        return new CheckScope(this);
    }

    /// <summary>The queue has nothing queued or downloading: the session ends once no check runs.</summary>
    public void QueueIdle()
    {
        lock (_sync)
        {
            if (!_downloading)
                return;
            _downloading = false;
            if (_checks > 0)
                return;
        }

        _logger.LogInformation("Session ended: nothing left in the queue");
        OperationNotices.Raise(Loc.T("OperationNotices.Downloads"), Loc.T("OperationNotices.QueueIsEmpty"));
    }

    private void Begin(DateTime utcNow)
    {
        _settings.LastDownloadSessionStartedAt = utcNow;
        _logger.LogInformation("Session of checks and downloads started at {Start:O}", utcNow);
    }

    private void CheckEnded()
    {
        var waiting = DownloadsWaiting?.Invoke() == true;
        lock (_sync)
        {
            if (--_checks > 0)
                return;
            _downloading |= waiting;
            if (_downloading)
                return;
        }

        _logger.LogInformation("Session ended: no check or download is running");
    }

    private sealed class CheckScope(DownloadSessionTracker tracker) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                tracker.CheckEnded();
        }
    }
}
