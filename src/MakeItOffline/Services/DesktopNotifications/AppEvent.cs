namespace MakeItOffline.Avalonia.Services.DesktopNotifications;

/// <summary>
/// Something the app tells the user about, which can also show as an operating-system notification. Each has its
/// own switch in Settings → Notifications. New events (e.g. a livestream starting) are added here and in
/// <see cref="DesktopNotificationGate.IsEnabled"/>.
/// </summary>
public enum AppEvent
{
    DownloadFinished,
    DownloadFailed,

    /// <summary>A channel or playlist check found new videos (one summary per check).</summary>
    NewVideos,

    BackupFailed,

    /// <summary>A watched upcoming stream went live.</summary>
    LivestreamStarted,

    /// <summary>A watched live stream ended.</summary>
    LivestreamEnded,

    /// <summary>Downloads paused because a drive is below the free-space limit.</summary>
    LowDiskSpace,

    /// <summary>Auto-delete removed old downloads by itself (the daily run).</summary>
    AutoDeleted,

    /// <summary>An operation ended, also a check that found nothing.</summary>
    OperationEnded
}

/// <summary>
/// An operating-system notification: its text, and what a click on it does: <paramref name="OnClick"/> when set, else the
/// window opens on <paramref name="Screen"/>.
/// </summary>
public sealed record DesktopNotification(AppEvent Event, string Title, string Body, string? Screen = null, System.Action? OnClick = null);
