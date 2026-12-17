using CommunityToolkit.Mvvm.ComponentModel;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Settings → Downloads: the waits yt-dlp makes (Tartube's sleep_requests, min_sleep_interval and max_sleep_interval)
/// and restarting stalled downloads (Tartube's operation_auto_restart). Empty waits keep yt-dlp's defaults (none).
/// A download profile's extra arguments win over the waits (see <see cref="Services.PacingArguments"/>).
/// </summary>
public partial class DownloadPacing : ObservableObject
{
    /// <summary>The longest wait allowed, in seconds.</summary>
    public const int MaxWaitSeconds = 3600;

    /// <summary>Lowest and highest time without progress before a download counts as stalled, in minutes.</summary>
    public const int MinStallMinutes = 1;
    public const int MaxStallMinutes = 120;

    /// <summary>The most restarts of one stalled download.</summary>
    public const int MaxRestartsLimit = 20;

    /// <summary>Seconds yt-dlp waits between the requests it makes to read a video's page (<c>--sleep-requests</c>).</summary>
    [ObservableProperty]
    private int? _sleepRequestsSeconds;

    /// <summary>Seconds yt-dlp waits before each download (<c>--sleep-interval</c>), or the shortest wait of a random one.</summary>
    [ObservableProperty]
    private int? _sleepIntervalSeconds;

    /// <summary>The longest wait before each download (<c>--max-sleep-interval</c>): each wait is random between the two.</summary>
    [ObservableProperty]
    private int? _maxSleepIntervalSeconds;

    /// <summary>Stop and restart a download that makes no progress for <see cref="StallMinutes"/>. On by default.</summary>
    [ObservableProperty]
    private bool _restartStalledDownloads = true;

    /// <summary>Minutes without progress after which a download counts as stalled.</summary>
    [ObservableProperty]
    private int _stallMinutes = 5;

    /// <summary>How often a stalled download is restarted before it fails.</summary>
    [ObservableProperty]
    private int _maxStallRestarts = 3;
}
