using System;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services.DesktopNotifications;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Turns finished and failed downloads, and checks that found new videos, into app events: OS notifications when
/// Settings allow them, and an in-app toast with Add login and the log buttons when a site needs a login. Other
/// failures keep their details in the queue row, so a long list of failures does not fill the screen with toasts.
/// </summary>
public sealed class DownloadAlerts : IDisposable
{
    private readonly IDownloadQueueManager _queue;
    private readonly INotificationService _notifications;
    private readonly ILoggerService _logger;

    public DownloadAlerts(IDownloadQueueManager queue, INotificationService notifications)
    {
        _queue = queue;
        _notifications = notifications;
        _logger = LoggerService.ForContext<DownloadAlerts>();
        _queue.DownloadEnded += OnDownloadEnded;
        ChannelCheckRunner.NewVideosFound += OnNewVideosFound;
        OperationNotices.Ended += OnOperationEnded;
    }

    /// <summary>"Title — Channel: X · Playlist: Y", as the downloads list shows it.</summary>
    public static string Describe(DownloadItem item)
    {
        var title = DownloadItem.IsPlaceholderTitle(item.Title) ? item.Url : item.Title;
        return string.IsNullOrWhiteSpace(item.Source) ? title : $"{title} — {item.Source}";
    }

    internal void OnDownloadEnded(object? sender, DownloadItem item)
    {
        var text = Describe(item);
        if (item.Status == DownloadStatus.Complete)
        {
            _notifications.ShowEvent(AppEvent.DownloadFinished,
                new AppNotification { Type = NotificationType.Success, Title = Loc.T("General.Finished"), Message = text },
                showToast: false, screen: "Queue");
            return;
        }

        if (item.Status != DownloadStatus.Failed)
            return;

        _logger.LogInformation("Download failed, telling the user: {Title}, NeedsLogin={NeedsLogin}", text, item.NeedsLogin);
        if (item.NeedsLogin)
        {
            var url = item.Url;
            _notifications.ShowEvent(AppEvent.DownloadFailed, new AppNotification
            {
                Type = NotificationType.Error,
                Title = Loc.T("DownloadAlerts.ThisSiteNeedsALogin"),
                Message = Loc.F("DownloadAlerts.AddALoginForTheSite", text),
                Details = item.ErrorMessage,
                ActionText = Loc.T("Common.AddLogin"),
                OnAction = () => QueueViewModel.RequestLogin(url),
                AutoDismissSeconds = 60
            }, showToast: true, screen: "Queue");
            return;
        }

        _notifications.ShowEvent(AppEvent.DownloadFailed, new AppNotification
        {
            Type = NotificationType.Error,
            Title = Loc.T("General.Failed"),
            Message = text,
            Details = item.ErrorMessage
        }, showToast: false, screen: "Queue");
    }

    internal void OnNewVideosFound(string name, int count)
    {
        _notifications.ShowEvent(AppEvent.NewVideos, new AppNotification
        {
            Type = NotificationType.Info,
            Title = Loc.T("Library.NewVideos"),
            Message = Loc.F(count == 1 ? "DownloadAlerts.OneNewVideoIn" : "DownloadAlerts.NewVideosIn", count, name)
        }, showToast: false, screen: "Subscriptions");
    }

    internal void OnOperationEnded(string name, string result) =>
        _notifications.ShowEvent(AppEvent.OperationEnded, new AppNotification { Type = NotificationType.Info, Title = name, Message = Loc.Shown(result) },
            showToast: false, screen: "Queue");

    public void Dispose()
    {
        _queue.DownloadEnded -= OnDownloadEnded;
        ChannelCheckRunner.NewVideosFound -= OnNewVideosFound;
        OperationNotices.Ended -= OnOperationEnded;
    }
}
