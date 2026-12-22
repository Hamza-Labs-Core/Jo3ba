using CommunityToolkit.Mvvm.ComponentModel;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Settings → Downloads: the waits yt-dlp makes (Tartube's sleep_requests, min_sleep_interval, max_sleep_interval and sleep_subtitles)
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

    /// <summary>The most automatic retries of one failed download.</summary>
    public const int MaxRetriesLimit = 10;

    /// <summary>The longest wait before a retry after the site limited downloads (HTTP 429), in minutes.</summary>
    public const int MaxRateLimitWaitMinutes = 240;

    /// <summary>Seconds yt-dlp waits between the requests it makes to read a video's page (<c>--sleep-requests</c>).</summary>
    [ObservableProperty]
    private int? _sleepRequestsSeconds;

    /// <summary>Seconds yt-dlp waits before each download (<c>--sleep-interval</c>), or the shortest wait of a random one.</summary>
    [ObservableProperty]
    private int? _sleepIntervalSeconds;

    /// <summary>The longest wait before each download (<c>--max-sleep-interval</c>): each wait is random between the two.</summary>
    [ObservableProperty]
    private int? _maxSleepIntervalSeconds;

    /// <summary>Seconds yt-dlp waits before each subtitle file (<c>--sleep-subtitles</c>).</summary>
    [ObservableProperty]
    private int? _sleepSubtitlesSeconds;

    /// <summary>Stop and restart a download that makes no progress for <see cref="StallMinutes"/>. On by default.</summary>
    [ObservableProperty]
    private bool _restartStalledDownloads = true;

    /// <summary>Minutes without progress after which a download counts as stalled.</summary>
    [ObservableProperty]
    private int _stallMinutes = 5;

    /// <summary>How often a stalled download is restarted before it fails.</summary>
    [ObservableProperty]
    private int _maxStallRestarts = 3;

    /// <summary>
    /// How often a failed download is tried again by itself before it counts as failed (Tartube issue 735). Errors
    /// that a retry cannot fix (a login, a removed video, a full drive) are never retried. Default: 2.
    /// </summary>
    [ObservableProperty]
    private int _maxRetries = 2;

    /// <summary>Seconds before the first automatic retry; the wait doubles for each next one. Default: 5.</summary>
    [ObservableProperty]
    private int _retryWaitSeconds = 5;

    /// <summary>
    /// Minutes before a retry when the site limited downloads (HTTP 429, "Too many requests"); doubles for each next
    /// one, and no other download from that site starts meanwhile. 0 waits as for other errors. Default: 0.
    /// </summary>
    [ObservableProperty]
    private int _rateLimitWaitMinutes;

    /// <summary>
    /// Seconds no new download starts after a download failed (Tartube issue 795: the pause between downloads also
    /// after a failure, or longer). 0 starts the next one as usual. Default: 0.
    /// </summary>
    [ObservableProperty]
    private int _waitAfterFailedSeconds;
}
