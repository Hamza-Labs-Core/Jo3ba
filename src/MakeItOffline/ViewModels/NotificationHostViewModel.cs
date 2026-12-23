using System;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Serilog;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for hosting and displaying notifications
/// </summary>
public partial class NotificationHostViewModel : ShownObject
{
    private readonly INotificationService _notificationService;
    private const int MaxVisibleNotifications = 3;

    /// <summary>
    /// Currently visible notifications
    /// </summary>
    public ObservableCollection<AppNotification> Notifications { get; } = new();

    /// <summary>
    /// Whether there are any notifications to display
    /// </summary>
    [ObservableProperty]
    private bool _hasNotifications;

    public NotificationHostViewModel(INotificationService notificationService)
    {
        _notificationService = notificationService;

        // Subscribe to notification events
        _notificationService.NotificationReceived += OnNotificationReceived;
        _notificationService.NotificationDismissed += OnNotificationDismissed;

        // Update HasNotifications when collection changes
        Notifications.CollectionChanged += (_, _) => HasNotifications = Notifications.Any();
    }

    private void OnNotificationReceived(object? sender, AppNotification notification)
    {
        Dispatcher.UIThread.Post(() =>
        {
            // Remove oldest notifications if we're at max capacity
            while (Notifications.Count >= MaxVisibleNotifications)
            {
                var oldest = Notifications.FirstOrDefault();
                if (oldest != null)
                {
                    Notifications.Remove(oldest);
                    Log.Debug("Removed oldest notification due to overflow: {Title}", oldest.Title);
                }
            }

            Notifications.Add(notification);
            Log.Debug("Added notification to host: {Title} (Total: {Count})", notification.Title, Notifications.Count);
        });
    }

    private void OnNotificationDismissed(object? sender, Guid notificationId)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var notification = Notifications.FirstOrDefault(n => n.Id == notificationId);
            if (notification != null)
            {
                Notifications.Remove(notification);
                Log.Debug("Dismissed notification from host: {Title} (Remaining: {Count})", notification.Title, Notifications.Count);
            }
        });
    }

    /// <summary>
    /// Command to dismiss a notification
    /// </summary>
    [RelayCommand]
    private void Dismiss(AppNotification? notification)
    {
        if (notification == null) return;
        _notificationService.Dismiss(notification.Id);
    }

    /// <summary>
    /// Command to execute a notification's action
    /// </summary>
    [RelayCommand]
    private void ExecuteAction(AppNotification? notification)
    {
        if (notification?.OnAction == null) return;

        Log.Debug("Executing notification action: {Title}", notification.Title);

        try
        {
            notification.OnAction();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error executing notification action: {Title}", notification.Title);
        }

        // Dismiss after action
        _notificationService.Dismiss(notification.Id);
    }

    /// <summary>
    /// Command to execute a notification's second action
    /// </summary>
    [RelayCommand]
    private void ExecuteSecondaryAction(AppNotification? notification)
    {
        if (notification?.OnSecondaryAction == null) return;

        Log.Debug("Executing notification second action: {Title}", notification.Title);

        try
        {
            notification.OnSecondaryAction();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error executing notification second action: {Title}", notification.Title);
        }

        _notificationService.Dismiss(notification.Id);
    }
}
