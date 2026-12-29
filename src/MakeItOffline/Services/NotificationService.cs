using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using MakeItOffline.Avalonia.Models;
using Serilog;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for displaying notifications to the user
/// </summary>
public class NotificationService : INotificationService
{
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _dismissTimers = new();

    public NotificationService()
    {
    }

    public NotificationService(DesktopNotifications.DesktopNotificationGate? desktop)
    {
        Desktop = desktop;
    }

    /// <summary>Operating-system notifications; none in unit tests.</summary>
    public DesktopNotifications.DesktopNotificationGate? Desktop { get; }

    /// <inheritdoc />
    public event EventHandler<AppNotification>? NotificationReceived;

    /// <inheritdoc />
    public event EventHandler<Guid>? NotificationDismissed;

    /// <inheritdoc />
    public void ShowInfo(string title, string message, int autoDismissSeconds = 5)
    {
        Show(new AppNotification
        {
            Type = NotificationType.Info,
            Title = title,
            Message = Loc.Shown(message),
            AutoDismissSeconds = autoDismissSeconds
        });
    }

    /// <inheritdoc />
    public void ShowSuccess(string title, string message, int autoDismissSeconds = 5)
    {
        Show(new AppNotification
        {
            Type = NotificationType.Success,
            Title = title,
            Message = Loc.Shown(message),
            AutoDismissSeconds = autoDismissSeconds
        });
    }

    /// <inheritdoc />
    public void ShowWarning(string title, string message, int autoDismissSeconds = 8)
    {
        Show(new AppNotification
        {
            Type = NotificationType.Warning,
            Title = title,
            Message = Loc.Shown(message),
            AutoDismissSeconds = autoDismissSeconds
        });
    }

    /// <inheritdoc />
    public void ShowError(string title, string message, int autoDismissSeconds = 0)
    {
        Show(new AppNotification
        {
            Type = NotificationType.Error,
            Title = title,
            Message = Loc.Shown(message),
            AutoDismissSeconds = autoDismissSeconds
        });
    }

    /// <inheritdoc />
    public void ShowWarning(string title, string message, string? details, int autoDismissSeconds = 8)
    {
        Show(new AppNotification
        {
            Type = NotificationType.Warning,
            Title = title,
            Message = Loc.Shown(message),
            Details = details,
            AutoDismissSeconds = autoDismissSeconds
        });
    }

    /// <inheritdoc />
    public void ShowError(string title, string message, string? details, int autoDismissSeconds = 0)
    {
        Show(new AppNotification
        {
            Type = NotificationType.Error,
            Title = title,
            Message = Loc.Shown(message),
            Details = details,
            AutoDismissSeconds = autoDismissSeconds
        });
    }

    /// <summary>Details for a toast about an exception: its type, message and when it happened.</summary>
    public static string DescribeException(Exception ex) => FormattableString.Invariant($"{ex.GetType().Name}: {ex.Message}\nAt {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

    /// <inheritdoc />
    public void ShowEvent(DesktopNotifications.AppEvent appEvent, AppNotification notification, bool showToast = true, string? screen = null)
    {
        Log.Information("App event {Event}: {Title} - {Message}", appEvent, notification.Title, notification.Message);
        if (showToast)
            Show(notification);

        // A failure's OS notification says where the details are; the toast carries them with the log buttons
        var body = notification.Type == NotificationType.Error
            ? Loc.F("Saved.OpenJo3baForDetails", notification.Message)
            : notification.Message;
        Desktop?.Offer(new DesktopNotifications.DesktopNotification(appEvent, notification.Title, body, screen, notification.OnDesktopClick));
    }

    /// <inheritdoc />
    public void ShowUpdate(string title, string message, Action? onAction, string? actionText = null)
    {
        Show(new AppNotification
        {
            Type = NotificationType.Update,
            Title = title,
            Message = Loc.Shown(message),
            ActionText = actionText ?? Loc.T("Initialization.UpdateNow"),
            OnAction = onAction,
            AutoDismissSeconds = 0 // Update notifications don't auto-dismiss
        });
    }

    /// <inheritdoc />
    public void Show(AppNotification notification)
    {
        Log.Debug("Showing notification: {Title} ({Type})", notification.Title, notification.Type);

        // Ensure we're on the UI thread (or invoke directly when running headless without Avalonia Application)
        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
        {
            RaiseNotificationReceived(notification);
        }
        else
        {
            Dispatcher.UIThread.Post(() => RaiseNotificationReceived(notification));
        }

        // Set up auto-dismiss timer if needed
        if (notification.AutoDismissSeconds > 0)
        {
            SetupAutoDismiss(notification);
        }
    }

    /// <inheritdoc />
    public void Dismiss(Guid notificationId)
    {
        Log.Debug("Dismissing notification: {NotificationId}", notificationId);

        // Cancel any pending auto-dismiss timer
        if (_dismissTimers.TryRemove(notificationId, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }

        // Ensure we're on the UI thread (or invoke directly when running headless without Avalonia Application)
        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
        {
            NotificationDismissed?.Invoke(this, notificationId);
        }
        else
        {
            Dispatcher.UIThread.Post(() => NotificationDismissed?.Invoke(this, notificationId));
        }
    }

    /// <inheritdoc />
    public void DismissAll()
    {
        Log.Debug("Dismissing all notifications");

        // Cancel all pending timers
        foreach (var kvp in _dismissTimers)
        {
            if (_dismissTimers.TryRemove(kvp.Key, out var cts))
            {
                cts.Cancel();
                cts.Dispose();
            }
            Dismiss(kvp.Key);
        }
    }

    private void RaiseNotificationReceived(AppNotification notification)
    {
        NotificationReceived?.Invoke(this, notification);
    }

    private void SetupAutoDismiss(AppNotification notification)
    {
        var cts = new CancellationTokenSource();
        _dismissTimers[notification.Id] = cts;

        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(notification.AutoDismissSeconds), cts.Token);
                Dismiss(notification.Id);
            }
            catch (OperationCanceledException)
            {
                // Timer was cancelled, notification was dismissed manually
            }
            finally
            {
                if (_dismissTimers.TryRemove(notification.Id, out var removedCts))
                {
                    removedCts.Dispose();
                }
            }
        }, cts.Token);
    }
}
