using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Settings related to application and yt-dlp updates
/// </summary>
public partial class UpdateSettings : ObservableObject
{
    /// <summary>
    /// Whether to automatically check for yt-dlp updates on startup
    /// Default: true
    /// </summary>
    [ObservableProperty]
    private bool _checkForUpdatesOnStartup = true;

    /// <summary>
    /// Whether to automatically update yt-dlp when an update is available
    /// Default: false (show notification instead)
    /// </summary>
    [ObservableProperty]
    private bool _autoUpdateYtDlp = false;

    /// <summary>
    /// Update yt-dlp before downloads start (Tartube's operation_auto_update_flag): when nothing is downloading, and at
    /// most once an hour. See <see cref="Services.YtDlpBeforeDownloads"/>. Default: false
    /// </summary>
    [ObservableProperty]
    private bool _updateYtDlpBeforeDownloads;

    /// <summary>
    /// Last time yt-dlp update check was performed
    /// </summary>
    [ObservableProperty]
    private DateTime? _lastYtDlpUpdateCheck;

    /// <summary>
    /// Currently installed yt-dlp version
    /// </summary>
    [ObservableProperty]
    private string? _installedYtDlpVersion;

    /// <summary>
    /// Latest known available yt-dlp version
    /// </summary>
    [ObservableProperty]
    private string? _latestYtDlpVersion;

    /// <summary>
    /// Whether to automatically check for Jo3ba application updates on startup.
    /// Default: true
    /// </summary>
    [ObservableProperty]
    private bool _checkForAppUpdatesOnStartup = true;

    /// <summary>
    /// Whether to include prerelease (beta/alpha/rc) builds when checking for application updates.
    /// Default: true while Jo3ba is in beta.
    /// </summary>
    [ObservableProperty]
    private bool _includePrereleases = true;

    /// <summary>
    /// Last time an application update check was performed.
    /// </summary>
    [ObservableProperty]
    private DateTime? _lastAppUpdateCheck;

    /// <summary>
    /// Latest known available Jo3ba application version.
    /// </summary>
    [ObservableProperty]
    private string? _latestAppVersion;

    /// <summary>
    /// Optional version the user chose to skip for startup notifications.
    /// </summary>
    [ObservableProperty]
    private string? _skippedAppVersion;
}
