using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using Serilog;

namespace MakeItOffline.Avalonia.Services.DesktopNotifications;

/// <summary>
/// Decides whether an app event also becomes an operating-system notification: notifications on, the event's
/// switch on, and (by default) only while the window is hidden, minimised or not focused. At most one notification
/// every <see cref="MinimumInterval"/>; the ones in between are merged into one. The notifier always runs on a
/// background thread: events come from the UI thread and from downloads, and a slow or stuck notifier (a toast
/// process that does not start) must never hold either up.
/// </summary>
public sealed class DesktopNotificationGate
{
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(5);

    private readonly Func<AppSettings> _getSettings;
    private readonly IDesktopNotifier? _notifier;
    private readonly Func<DateTime> _now;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly Action<Action> _runNotifier;
    private readonly object _lock = new();
    private readonly List<DesktopNotification> _pending = [];
    private DateTime _lastSent = DateTime.MinValue;
    private bool _flushScheduled;

    public DesktopNotificationGate(
        Func<AppSettings> getSettings,
        IDesktopNotifier? notifier,
        Func<DateTime>? now = null,
        Func<TimeSpan, Task>? delay = null,
        Action<Action>? runNotifier = null)
    {
        _getSettings = getSettings;
        _notifier = notifier;
        _now = now ?? (() => DateTime.UtcNow);
        _delay = delay ?? Task.Delay;
        _runNotifier = runNotifier ?? (work => _ = Task.Run(work));
    }

    /// <summary>Whether the app's window is shown and focused. Set by the app once its window exists.</summary>
    public Func<bool> IsInForeground { get; set; } = () => false;

    /// <summary>A click on a notification: shows the window on this screen ("Queue", "Subscriptions").</summary>
    public event Action<string?>? Activated;

    /// <summary>The last notification sent (or, with external programs suppressed, that would have been sent).</summary>
    public DesktopNotification? LastNotified { get; private set; }

    /// <summary>How many have been sent since the app started.</summary>
    public int SentCount { get; private set; }

    public static bool IsEnabled(NotificationSettings settings, AppEvent appEvent) => appEvent switch
    {
        AppEvent.DownloadFinished => settings.DownloadFinished,
        AppEvent.DownloadFailed => settings.DownloadFailed,
        AppEvent.NewVideos => settings.NewVideos,
        AppEvent.BackupFailed => settings.BackupFailed,
        AppEvent.LivestreamStarted or AppEvent.LivestreamEnded => settings.Livestreams,
        AppEvent.LowDiskSpace or AppEvent.AutoDeleted => settings.Storage,
        AppEvent.OperationEnded => settings.Operations,
        _ => true
    };

    /// <summary>
    /// Shows a notice now whatever the per-event switches and the window say (only notifications off stops it), e.g.
    /// that the app is still running in the tray.
    /// </summary>
    public void ShowNow(DesktopNotification notification)
    {
        if (!_getSettings().Notifications.Enabled)
            return;
        lock (_lock)
            SendLocked(notification);
    }

    /// <summary>Offers an event; returns whether it is (or will be, merged) sent.</summary>
    public bool Offer(DesktopNotification notification)
    {
        var settings = _getSettings().Notifications;
        if (!settings.Enabled || !IsEnabled(settings, notification.Event))
        {
            Log.Debug("OS notification off for {Event}: {Title}", notification.Event, notification.Title);
            return false;
        }

        bool foreground;
        try
        {
            foreground = IsInForeground();
        }
        catch (Exception ex)
        {
            Log.Debug("Could not tell whether the window is in front: {Error}", ex.Message);
            foreground = false;
        }

        if (settings.OnlyWhenInBackground && foreground)
        {
            Log.Debug("No OS notification while the window is in front: {Title}", notification.Title);
            return false;
        }

        lock (_lock)
        {
            var wait = _lastSent + MinimumInterval - _now();
            if (wait <= TimeSpan.Zero && _pending.Count == 0)
            {
                SendLocked(notification);
                return true;
            }

            _pending.Add(notification);
            if (!_flushScheduled)
            {
                _flushScheduled = true;
                _ = FlushAfterAsync(wait > TimeSpan.Zero ? wait : TimeSpan.Zero);
            }

            Log.Debug("OS notification merged with others: {Title}", notification.Title);
            return true;
        }
    }

    private async Task FlushAfterAsync(TimeSpan wait)
    {
        await _delay(wait);
        lock (_lock)
        {
            _flushScheduled = false;
            if (_pending.Count == 0)
                return;
            var merged = Merge(_pending);
            _pending.Clear();
            SendLocked(merged);
        }
    }

    /// <summary>One notification for several: their titles, and the screen they share (else none).</summary>
    internal static DesktopNotification Merge(IReadOnlyList<DesktopNotification> notifications)
    {
        if (notifications.Count == 1)
            return notifications[0];
        var screens = notifications.Select(n => n.Screen).Distinct().ToList();
        var shown = notifications.Take(3).Select(n => n.Title);
        var body = Loc.Join("\n", shown) + (notifications.Count > 3 ? Loc.F("General.AndNMore", notifications.Count - 3) : string.Empty);
        return new DesktopNotification(notifications[^1].Event, Loc.F("General.NNotifications", notifications.Count), body,
            screens.Count == 1 ? screens[0] : null);
    }

    private void SendLocked(DesktopNotification notification)
    {
        _lastSent = _now();
        LastNotified = notification;
        SentCount++;
        Log.Information("OS notification ({Notifier}): {Event} {Title} - {Body}", _notifier?.Name ?? "suppressed",
            notification.Event, notification.Title, notification.Body);
        var notifier = _notifier;
        if (notifier == null)
            return;

        _runNotifier(() =>
        {
            try
            {
                notifier.Show(notification, () =>
                {
                    Log.Information("OS notification clicked: {Title}", notification.Title);
                    if (notification.OnClick is { } click)
                        click();
                    else
                        Activated?.Invoke(notification.Screen);
                });
            }
            catch (Exception ex)
            {
                Log.Warning("Could not show an OS notification: {ErrorType}: {Message}", ex.GetType().Name, ex.Message);
            }
        });
    }
}
