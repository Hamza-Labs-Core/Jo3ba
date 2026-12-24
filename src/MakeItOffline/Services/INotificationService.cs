using System;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for displaying notifications to the user
/// </summary>
public interface INotificationService
{
    /// <summary>
    /// Event raised when a notification is received and should be displayed
    /// </summary>
    event EventHandler<AppNotification>? NotificationReceived;

    /// <summary>
    /// Event raised when a notification should be dismissed
    /// </summary>
    event EventHandler<Guid>? NotificationDismissed;

    /// <summary>
    /// Shows an informational notification
    /// </summary>
    /// <param name="title">Notification title</param>
    /// <param name="message">Notification message</param>
    /// <param name="autoDismissSeconds">Seconds before auto-dismiss (0 = no auto-dismiss)</param>
    void ShowInfo(string title, string message, int autoDismissSeconds = 5);

    /// <summary>
    /// Shows a success notification
    /// </summary>
    /// <param name="title">Notification title</param>
    /// <param name="message">Notification message</param>
    /// <param name="autoDismissSeconds">Seconds before auto-dismiss (0 = no auto-dismiss)</param>
    void ShowSuccess(string title, string message, int autoDismissSeconds = 5);

    /// <summary>
    /// Shows a warning notification
    /// </summary>
    /// <param name="title">Notification title</param>
    /// <param name="message">Notification message</param>
    /// <param name="autoDismissSeconds">Seconds before auto-dismiss (0 = no auto-dismiss)</param>
    void ShowWarning(string title, string message, int autoDismissSeconds = 8);

    /// <summary>
    /// Shows an error notification
    /// </summary>
    /// <param name="title">Notification title</param>
    /// <param name="message">Notification message</param>
    /// <param name="autoDismissSeconds">Seconds before auto-dismiss (0 = no auto-dismiss)</param>
    void ShowError(string title, string message, int autoDismissSeconds = 0);

    /// <summary>
    /// Shows a warning with details for its Copy button (e.g. the exception message and when it happened)
    /// </summary>
    void ShowWarning(string title, string message, string? details, int autoDismissSeconds = 8);

    /// <summary>
    /// Shows an error with details for its Copy button (e.g. the exception message and when it happened)
    /// </summary>
    void ShowError(string title, string message, string? details, int autoDismissSeconds = 0);

    /// <summary>
    /// Tells the user about an app event in one place: an in-app toast (unless <paramref name="showToast"/> is false)
    /// and, when Settings → Notifications allow it, an operating-system notification. A click on that shows the
    /// window on <paramref name="screen"/> ("Queue", "Subscriptions").
    /// </summary>
    void ShowEvent(DesktopNotifications.AppEvent appEvent, AppNotification notification, bool showToast = true, string? screen = null);

    /// <summary>
    /// Shows an update notification with an action button
    /// </summary>
    /// <param name="title">Notification title</param>
    /// <param name="message">Notification message</param>
    /// <param name="onAction">Action to execute when button is clicked</param>
    /// <param name="actionText">Text for the action button</param>
    void ShowUpdate(string title, string message, Action? onAction, string? actionText = null);

    /// <summary>
    /// Shows a custom notification
    /// </summary>
    /// <param name="notification">The notification to show</param>
    void Show(AppNotification notification);

    /// <summary>
    /// Dismisses a specific notification
    /// </summary>
    /// <param name="notificationId">The ID of the notification to dismiss</param>
    void Dismiss(Guid notificationId);

    /// <summary>
    /// Dismisses all active notifications
    /// </summary>
    void DismissAll();
}
