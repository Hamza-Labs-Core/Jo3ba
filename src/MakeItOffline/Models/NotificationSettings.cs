using CommunityToolkit.Mvvm.ComponentModel;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Operating-system notifications (outside the app's window), per event.
/// </summary>
public partial class NotificationSettings : ObservableObject
{
    /// <summary>Operating-system notifications at all.</summary>
    [ObservableProperty]
    private bool _enabled = true;

    [ObservableProperty]
    private bool _downloadFinished = true;

    [ObservableProperty]
    private bool _downloadFailed = true;

    /// <summary>A channel or playlist check found new videos (one summary per check).</summary>
    [ObservableProperty]
    private bool _newVideos = true;

    [ObservableProperty]
    private bool _backupFailed = true;

    /// <summary>A watched livestream started or ended (only when Settings → Subscriptions → Livestreams notifies).</summary>
    [ObservableProperty]
    private bool _livestreams = true;

    /// <summary>Downloads paused for low disk space, and what auto-delete removed by itself.</summary>
    [ObservableProperty]
    private bool _storage = true;

    /// <summary>Every operation that ends, also a check that found nothing (Tartube's notices). Off by default.</summary>
    [ObservableProperty]
    private bool _operations;

    /// <summary>Only while the window is hidden, minimised or not focused; otherwise the in-app toast is enough.</summary>
    [ObservableProperty]
    private bool _onlyWhenInBackground = true;
}
