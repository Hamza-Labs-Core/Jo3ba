using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Settings for clipboard monitoring functionality
/// </summary>
public partial class ClipboardMonitorSettings : ShownObject
{
    /// <summary>
    /// Look at the clipboard without being asked and offer the links that are copied.
    /// Default: false; Add Download takes a copied link when it is opened. Saved under a name of its own: up to
    /// 1.0.0-beta.44 it was on for everybody, and "Enabled" in their settings was not a choice.
    /// </summary>
    [ObservableProperty]
    [property: JsonPropertyName("WatchClipboard")]
    private bool _enabled;

    /// <summary>
    /// Automatically add detected URLs to download queue without prompting
    /// If false, shows a notification popup with action buttons
    /// Default: false (prompt user)
    /// </summary>
    [ObservableProperty]
    private bool _autoAddToQueue = false;

    /// <summary>
    /// Monitor clipboard continuously in background (every N seconds)
    /// If false, only checks clipboard when app gains focus
    /// Default: false (focus-based monitoring)
    /// </summary>
    [ObservableProperty]
    private bool _continuousMonitoring = false;

    /// <summary>
    /// Polling interval in seconds for continuous clipboard monitoring
    /// Default: 2 seconds
    /// </summary>
    [ObservableProperty]
    private int _pollingIntervalSeconds = 2;

    /// <summary>
    /// Notification style preference
    /// Options: "Toast" (system notification), "Popup" (in-app window), "Silent" (no notification, just auto-add)
    /// Default: "Popup"
    /// </summary>
    [ObservableProperty]
    private string _notificationStyle = "Popup";

    /// <summary>
    /// Auto-dismiss notification after N seconds (0 = no auto-dismiss)
    /// Default: 10 seconds
    /// </summary>
    [ObservableProperty]
    private int _notificationTimeoutSeconds = 10;

    /// <summary>
    /// Show video preview information (title, thumbnail) in notification
    /// Requires fetching metadata from yt-dlp
    /// Default: true
    /// </summary>
    [ObservableProperty]
    private bool _showPreviewInfo = true;

    /// <summary>
    /// Automatically subscribe to channels instead of just downloading videos
    /// Only applies when a channel URL is detected
    /// Default: false
    /// </summary>
    [ObservableProperty]
    private bool _autoSubscribeToChannels = false;

    /// <summary>
    /// Ignore duplicate URLs that were already processed
    /// Default: true
    /// </summary>
    [ObservableProperty]
    private bool _ignoreDuplicates = true;
}
