using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for clipboard URL detection notification popup
/// </summary>
public partial class ClipboardNotificationViewModel : ViewModelBase
{
    private readonly ILogger<ClipboardNotificationViewModel> _logger;
    private readonly IDownloadQueueManager _queueManager;
    private readonly ISubscriptionService _subscriptionService;
    private readonly DownloadService _downloadService;

    [ObservableProperty]
    private UrlDetectionResult? _detectedUrl;

    [ObservableProperty]
    private string _title = Loc.T("Common.Loading");

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private string _thumbnailUrl = string.Empty;

    [ObservableProperty]
    private bool _isLoadingPreview = false;

    [ObservableProperty]
    private bool _showSubscribeButton = false;

    [ObservableProperty]
    private string _platform = Loc.T("Common.Unknown");

    [ObservableProperty]
    private string _urlTypeText = "URL";

    [ObservableProperty]
    private bool _isVisible = false;

    /// <summary>
    /// Event raised when the notification should be closed
    /// </summary>
    public event EventHandler? CloseRequested;

    public ClipboardNotificationViewModel(
        ILogger<ClipboardNotificationViewModel> logger,
        IDownloadQueueManager queueManager,
        ISubscriptionService subscriptionService,
        DownloadService downloadService)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _queueManager = queueManager ?? throw new ArgumentNullException(nameof(queueManager));
        _subscriptionService = subscriptionService ?? throw new ArgumentNullException(nameof(subscriptionService));
        _downloadService = downloadService ?? throw new ArgumentNullException(nameof(downloadService));
    }

    /// <summary>
    /// Show notification with detected URL
    /// </summary>
    public async Task ShowNotificationAsync(UrlDetectionResult urlResult, bool fetchPreview = true)
    {
        if (urlResult == null)
        {
            _logger.LogWarning("ShowNotificationAsync called with null URL result");
            return;
        }

        _logger.LogInformation("Showing clipboard notification for {Type} URL: {Url}",
            urlResult.UrlType, urlResult.NormalizedUrl);

        DetectedUrl = urlResult;
        Platform = urlResult.Platform;
        UrlTypeText = GetUrlTypeText(urlResult.UrlType);
        ShowSubscribeButton = urlResult.UrlType == UrlType.Channel;

        // Set default title
        Title = GetDefaultTitle(urlResult);
        Description = urlResult.NormalizedUrl;

        IsVisible = true;

        // Fetch preview info if enabled
        if (fetchPreview && urlResult.UrlType == UrlType.Video)
        {
            await FetchVideoPreviewAsync(urlResult.NormalizedUrl);
        }
    }

    /// <summary>
    /// Fetch video metadata for preview
    /// </summary>
    private async Task FetchVideoPreviewAsync(string url)
    {
        try
        {
            IsLoadingPreview = true;
            _logger.LogDebug("Fetching video preview for: {Url}", url);

            // Create a temporary download item for fetching info
            var tempItem = new DownloadItem
            {
                Url = url
            };

            var videoInfo = await _downloadService.FetchVideoInfoAsync(tempItem);

            if (videoInfo != null)
            {
                Title = videoInfo.Title ?? Title;
                Description = videoInfo.Description ?? Description;
                // Empty when the VPN was used: pictures are loaded without it
                ThumbnailUrl = tempItem.ThumbnailUrl;

                _logger.LogDebug("Video preview loaded: {Title}", Title);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to fetch video preview for URL: {Url}", url);
            // Keep default title/description on error
        }
        finally
        {
            IsLoadingPreview = false;
        }
    }

    [RelayCommand]
    private async Task AddToQueueAsync()
    {
        if (DetectedUrl == null) return;

        try
        {
            _logger.LogInformation("Adding URL to download queue: {Url}", DetectedUrl.NormalizedUrl);

            // AddToQueueAsync expects a string URL
            await _queueManager.RemoveEndedAsync(DetectedUrl.NormalizedUrl);
            await _queueManager.AddToQueueAsync(DetectedUrl.NormalizedUrl);

            _logger.LogInformation("Successfully added to queue: {Title}", Title);

            // Close notification
            Close();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to add URL to queue: {Url}", DetectedUrl?.NormalizedUrl);
        }
    }

    [RelayCommand]
    private async Task SubscribeAsync()
    {
        if (DetectedUrl == null || DetectedUrl.UrlType != UrlType.Channel)
        {
            _logger.LogWarning("Subscribe called but URL is not a channel");
            return;
        }

        try
        {
            _logger.LogInformation("Subscribing to channel: {Url}", DetectedUrl.NormalizedUrl);

            // SubscribeToChannelAsync expects URL and autoDownload bool
            await _subscriptionService.SubscribeToChannelAsync(DetectedUrl.NormalizedUrl, false);

            _logger.LogInformation("Successfully subscribed to channel");

            // Close notification
            Close();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to subscribe to channel: {Url}", DetectedUrl?.NormalizedUrl);
        }
    }

    [RelayCommand]
    private void Dismiss()
    {
        _logger.LogDebug("Notification dismissed by user");
        Close();
    }

    private void Close()
    {
        IsVisible = false;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private string GetDefaultTitle(UrlDetectionResult result)
    {
        return result.UrlType switch
        {
            UrlType.Video => Loc.T("ClipboardNotification.VideoDetected"),
            UrlType.Channel => Loc.F("ClipboardNotification.ChannelDetected",
                result.ChannelUsername ?? result.ChannelId ?? Loc.T("Common.Unknown")),
            UrlType.Playlist => Loc.T("Queue.PlaylistDetected"),
            UrlType.Short => Loc.T("ClipboardNotification.YouTubeShortDetected"),
            UrlType.LiveStream => Loc.T("ClipboardNotification.LiveStreamDetected"),
            _ => Loc.T("ClipboardNotification.URLDetected")
        };
    }

    private string GetUrlTypeText(UrlType urlType)
    {
        return urlType switch
        {
            UrlType.Video => Loc.T("VideoPlayer.Video"),
            UrlType.Channel => Loc.T("ClipboardNotification.Channel"),
            UrlType.Playlist => Loc.T("ClipboardNotification.Playlist"),
            UrlType.Short => Loc.T("ClipboardNotification.Short"),
            UrlType.LiveStream => Loc.T("ClipboardNotification.LiveStream"),
            _ => "URL"
        };
    }

    /// <summary>
    /// Auto-dismiss notification after timeout
    /// </summary>
    public async Task AutoDismissAfterAsync(int seconds)
    {
        if (seconds <= 0) return;

        _logger.LogDebug("Auto-dismiss scheduled for {Seconds} seconds", seconds);

        await Task.Delay(TimeSpan.FromSeconds(seconds));

        if (IsVisible)
        {
            _logger.LogDebug("Auto-dismissing notification");
            Dismiss();
        }
    }
}
