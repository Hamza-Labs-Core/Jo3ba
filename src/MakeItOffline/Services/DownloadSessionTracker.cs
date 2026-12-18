using System;
using System.Threading;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// A download session runs from the first download the queue starts until the queue has nothing left to download, like
/// one of Tartube's download operations. The Library's Recent view can show what was downloaded since the latest one
/// started (LI5, Settings: 0 days).
/// </summary>
public sealed class DownloadSessionTracker
{
    private readonly AppSettings _settings;
    private readonly ILoggerService _logger;
    private int _open;

    public DownloadSessionTracker(AppSettings settings)
    {
        _settings = settings;
        _logger = LoggerService.ForContext<DownloadSessionTracker>();
    }

    /// <summary>Whether a session is running.</summary>
    public bool IsOpen => Volatile.Read(ref _open) == 1;

    /// <summary>A download starts: a new session begins when none is running. Returns whether one began.</summary>
    public bool DownloadStarting(DateTime utcNow)
    {
        if (Interlocked.Exchange(ref _open, 1) == 1)
            return false;

        _settings.LastDownloadSessionStartedAt = utcNow;
        _logger.LogInformation("Download session started at {Start:O}", utcNow);
        return true;
    }

    /// <summary>The queue has nothing queued or downloading: the session ends.</summary>
    public void QueueIdle()
    {
        if (Interlocked.Exchange(ref _open, 0) == 1)
            _logger.LogInformation("Download session ended: nothing left in the queue");
    }
}
