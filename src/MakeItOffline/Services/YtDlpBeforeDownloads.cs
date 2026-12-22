using System;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Settings → Tools → Update yt-dlp before downloads (Tartube's operation_auto_update_flag): when the queue is about to
/// start a download and nothing else is downloading, yt-dlp is updated first and the queue waits for it. At most once an
/// hour, so that short downloads one after the other do not each ask GitHub. An update that fails or takes too long
/// never keeps downloads from starting.
/// </summary>
internal sealed class YtDlpBeforeDownloads(Func<Task<bool>> update, ILoggerService logger, Func<DateTime>? utcNow = null)
{
    internal static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    internal static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(2);

    private readonly Func<DateTime> _utcNow = utcNow ?? (() => DateTime.UtcNow);
    private readonly object _lock = new();
    private Task? _running;
    private DateTime? _startedAt;
    private bool _gaveUpWaiting;

    /// <summary>
    /// Whether the queue has to wait before it starts a download. Starts the update when it is due.
    /// </summary>
    /// <param name="enabled">The setting.</param>
    /// <param name="idle">Whether nothing is downloading or recording: yt-dlp is not replaced while it is in use.</param>
    public bool MustWait(bool enabled, bool idle)
    {
        lock (_lock)
        {
            var now = _utcNow();
            if (_running is { IsCompleted: false })
            {
                if (now - _startedAt < LongestWait)
                    return true;
                if (!_gaveUpWaiting)
                {
                    _gaveUpWaiting = true;
                    logger.LogWarning("Updating yt-dlp takes longer than {Minutes} minutes; downloads start without waiting for it", LongestWait.TotalMinutes);
                }

                return false;
            }

            if (!enabled || !idle || now - _startedAt < Interval)
                return false;

            _startedAt = now;
            _gaveUpWaiting = false;
            logger.LogInformation("Updating yt-dlp before downloads start");
            _running = Task.Run(UpdateAsync);
            return true;
        }
    }

    /// <summary>The update that was started last, for tests.</summary>
    internal Task Running => _running ?? Task.CompletedTask;

    private async Task UpdateAsync()
    {
        try
        {
            if (await update())
                logger.LogInformation("yt-dlp is up to date; downloads start");
            else
                logger.LogWarning("yt-dlp could not be updated before downloads; they start with the installed version");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Updating yt-dlp before downloads failed; they start with the installed version");
        }
    }
}
