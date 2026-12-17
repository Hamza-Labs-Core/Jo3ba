using CommunityToolkit.Mvvm.ComponentModel;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// The tray icon, and whether minimising or closing the window keeps the app running there.
/// </summary>
public partial class WindowSettings : ObservableObject
{
    /// <summary>An icon in the system tray (menu bar on macOS) with a menu. On by default.</summary>
    [ObservableProperty]
    private bool _showTrayIcon = true;

    /// <summary>Minimising the window hides it to the tray.</summary>
    [ObservableProperty]
    private bool _minimizeToTray;

    /// <summary>Closing the window hides it to the tray instead of quitting; Quit is in the tray menu. On by default.</summary>
    [ObservableProperty]
    private bool _closeToTray = true;

    /// <summary>One-time migration flag so existing installs inherit the new CloseToTray default unless explicitly turned off.</summary>
    [ObservableProperty]
    private bool _closeToTrayDefaultApplied;

    /// <summary>The one-time notice that the app is still running in the tray has been shown.</summary>
    [ObservableProperty]
    private bool _trayNoticeShown;

    /// <summary>Launch Jo3ba automatically when signing in to the operating system.</summary>
    [ObservableProperty]
    private bool _startWithSystem;
}
