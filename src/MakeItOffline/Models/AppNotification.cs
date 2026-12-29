using System;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Represents a notification to be displayed to the user
/// </summary>
public partial class AppNotification : ShownObject
{
    /// <summary>
    /// Unique identifier for this notification
    /// </summary>
    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>
    /// Type of notification (affects styling and icon)
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLogActions))]
    private NotificationType _type;

    /// <summary>
    /// Notification title, in the interface language
    /// </summary>
    public string Title
    {
        get => _title;
        set
        {
            if (SetProperty(ref _title, value))
                OnPropertyChanged(nameof(LogText));
        }
    }

    private string _title = string.Empty;

    /// <summary>
    /// Notification message body, in the interface language; it can be the title of a video
    /// </summary>
    public string Message
    {
        get => _message;
        set
        {
            if (SetProperty(ref _message, value))
                OnPropertyChanged(nameof(LogText));
        }
    }

    private string _message = string.Empty;

    /// <summary>
    /// What "Copy" puts on the clipboard for an error or warning, e.g. the exception message and when it happened.
    /// The message is copied when this is empty.
    /// </summary>
    public string? Details
    {
        get => _details;
        set
        {
            if (SetProperty(ref _details, Loc.Shown(value)))
                OnPropertyChanged(nameof(LogText));
        }
    }

    private string? _details;

    /// <summary>What the toast's Copy button copies.</summary>
    public string LogText => string.IsNullOrWhiteSpace(Details) ? $"{Title}: {Message}" : $"{Title}: {Message}\n{Details}";

    /// <summary>Errors and warnings show Copy / Copy log / Open log folder.</summary>
    public bool HasLogActions => Type is NotificationType.Error or NotificationType.Warning;

    /// <summary>
    /// Optional text for the action button
    /// </summary>
    [ObservableProperty]
    private string? _actionText;

    /// <summary>
    /// Action to execute when the action button is clicked
    /// </summary>
    public Action? OnAction { get; set; }

    /// <summary>
    /// What a click on the operating-system notification does; null shows the app's window
    /// </summary>
    public Action? OnDesktopClick { get; set; }

    /// <summary>
    /// Seconds before auto-dismiss (0 = no auto-dismiss)
    /// </summary>
    [ObservableProperty]
    private int _autoDismissSeconds;

    /// <summary>
    /// When this notification was created
    /// </summary>
    public DateTime CreatedAt { get; } = DateTime.Now;

    /// <summary>
    /// Whether this notification has an action button
    /// </summary>
    public bool HasAction => !string.IsNullOrEmpty(ActionText) && OnAction != null;

    /// <summary>
    /// Optional text for a second action button, e.g. "Record" next to "Open in browser"
    /// </summary>
    [ObservableProperty]
    private string? _secondaryActionText;

    /// <summary>
    /// Action to execute when the second action button is clicked
    /// </summary>
    public Action? OnSecondaryAction { get; set; }

    /// <summary>
    /// Whether this notification has a second action button
    /// </summary>
    public bool HasSecondaryAction => !string.IsNullOrEmpty(SecondaryActionText) && OnSecondaryAction != null;

    /// <summary>
    /// Gets the icon path data for this notification type
    /// </summary>
    public string IconPath => Type switch
    {
        NotificationType.Info => "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm1 15h-2v-6h2v6zm0-8h-2V7h2v2z",
        NotificationType.Success => "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-2 15l-5-5 1.41-1.41L10 14.17l7.59-7.59L19 8l-9 9z",
        NotificationType.Warning => "M1 21h22L12 2 1 21zm12-3h-2v-2h2v2zm0-4h-2v-4h2v4z",
        NotificationType.Error => "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm1 15h-2v-2h2v2zm0-4h-2V7h2v6z",
        NotificationType.Update => "M21 10.12h-6.78l2.74-2.82c-2.73-2.7-7.15-2.8-9.88-.1-2.73 2.71-2.73 7.08 0 9.79 2.73 2.71 7.15 2.71 9.88 0C18.32 15.65 19 14.08 19 12.1h2c0 1.98-.88 4.55-2.64 6.29-3.51 3.48-9.21 3.48-12.72 0-3.5-3.47-3.53-9.11-.02-12.58 3.51-3.47 9.14-3.47 12.65 0L21 3v7.12z",
        _ => "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm1 15h-2v-6h2v6zm0-8h-2V7h2v2z"
    };

    /// <summary>
    /// Gets the dynamic resource key for the background brush
    /// </summary>
    public string BackgroundBrushKey => Type switch
    {
        NotificationType.Info => "InfoBrush",
        NotificationType.Success => "SuccessBrush",
        NotificationType.Warning => "WarningBrush",
        NotificationType.Error => "ErrorBrush",
        NotificationType.Update => "AccentBrush",
        _ => "InfoBrush"
    };

    /// <summary>
    /// Gets the dynamic resource key for the icon foreground brush
    /// </summary>
    public string IconForegroundBrushKey => Type switch
    {
        NotificationType.Info => "InfoBrush",
        NotificationType.Success => "SuccessBrush",
        NotificationType.Warning => "WarningBrush",
        NotificationType.Error => "ErrorBrush",
        NotificationType.Update => "AccentBrush",
        _ => "InfoBrush"
    };
}
