using System;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Represents a background job tracked in the status bar
/// </summary>
public partial class BackgroundJob : ShownObject
{
    [ObservableProperty]
    private Guid _id = Guid.NewGuid();

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private BackgroundJobType _jobType = BackgroundJobType.Download;

    [ObservableProperty]
    private BackgroundJobStatus _status = BackgroundJobStatus.Queued;

    [ObservableProperty]
    private double _progress = 0.0;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private DateTime _startedAt = DateTime.Now;

    [ObservableProperty]
    private DateTime? _completedAt;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _isCancellable = true;

    [ObservableProperty]
    private bool _isPausable = false;

    [ObservableProperty]
    private int _itemsTotal = 0;

    [ObservableProperty]
    private int _itemsCompleted = 0;

    [ObservableProperty]
    private int _itemsFailed = 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedSpeed))]
    private long _downloadSpeedBytesPerSecond = 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedETA))]
    private TimeSpan? _estimatedTimeRemaining = null;

    /// <summary>
    /// Formatted download speed (e.g., "5.2 MB/s")
    /// </summary>
    public string FormattedSpeed
    {
        get
        {
            if (DownloadSpeedBytesPerSecond <= 0)
                return string.Empty;

            double bytes = DownloadSpeedBytesPerSecond;
            string[] units = { "B/s", "KB/s", "MB/s", "GB/s" };
            int unitIndex = 0;

            while (bytes >= 1024 && unitIndex < units.Length - 1)
            {
                bytes /= 1024;
                unitIndex++;
            }

            return $"{bytes.ToString("0.##", Loc.Culture)} {units[unitIndex]}";
        }
    }

    /// <summary>
    /// Formatted estimated time remaining (e.g., "2m 30s")
    /// </summary>
    public string FormattedETA
    {
        get
        {
            if (EstimatedTimeRemaining == null || EstimatedTimeRemaining.Value.TotalSeconds <= 0)
                return string.Empty;

            var eta = EstimatedTimeRemaining.Value;

            if (eta.TotalHours >= 1)
                return $"{eta.Hours}h {eta.Minutes}m";
            else if (eta.TotalMinutes >= 1)
                return $"{eta.Minutes}m {eta.Seconds}s";
            else
                return $"{eta.Seconds}s";
        }
    }

    /// <summary>
    /// Icon path data for the job type
    /// </summary>
    public string IconPath => JobType switch
    {
        BackgroundJobType.Download => "M19 12v7H5v-7H3v7c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2v-7h-2zm-6 .67l2.59-2.58L17 11.5l-5 5-5-5 1.41-1.41L11 12.67V3h2z",
        BackgroundJobType.SubscriptionCheck => "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-2 15l-5-5 1.41-1.41L10 14.17l7.59-7.59L19 8l-9 9z",
        BackgroundJobType.AutoDownload => "M12 4V1L8 5l4 4V6c3.31 0 6 2.69 6 6 0 1.01-.25 1.97-.7 2.8l1.46 1.46C19.54 15.03 20 13.57 20 12c0-4.42-3.58-8-8-8zm0 14c-3.31 0-6-2.69-6-6 0-1.01.25-1.97.7-2.8L5.24 7.74C4.46 8.97 4 10.43 4 12c0 4.42 3.58 8 8 8v3l4-4-4-4v3z",
        BackgroundJobType.Import => "M9 3L5 6.99h3V14h2V6.99h3L9 3zm7 14.01V10h-2v7.01h-3L15 21l4-3.99h-3z",
        BackgroundJobType.Export => "M9 3L5 6.99h3V14h2V6.99h3L9 3zm7 14.01V10h-2v7.01h-3L15 21l4-3.99h-3z",
        BackgroundJobType.DatabaseOperation => "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-2 15l-5-5 1.41-1.41L10 14.17l7.59-7.59L19 8l-9 9z",
        BackgroundJobType.MediaConversion => "M12 3v9.28c-.47-.17-.97-.28-1.5-.28C8.01 12 6 14.01 6 16.5S8.01 21 10.5 21c2.31 0 4.2-1.75 4.45-4H15V6h4V3h-7z",
        _ => "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-2 15l-5-5 1.41-1.41L10 14.17l7.59-7.59L19 8l-9 9z"
    };

    /// <summary>
    /// Status color based on current status
    /// </summary>
    public string StatusColor => Status switch
    {
        BackgroundJobStatus.Running => "#0078D4",
        BackgroundJobStatus.Complete => "#107C10",
        BackgroundJobStatus.Failed => "#E81123",
        BackgroundJobStatus.Cancelled => "#909090",
        BackgroundJobStatus.Paused => "#F7630C",
        _ => "#909090"
    };

    /// <summary>
    /// Formatted items count (e.g., "5/10 items")
    /// </summary>
    public string ItemsCountText => ItemsTotal > 0
        ? Loc.F("BackgroundJob.Items", ItemsCompleted, ItemsTotal)
        : string.Empty;

    /// <summary>
    /// Short summary for status bar
    /// </summary>
    public string Summary => Status switch
    {
        BackgroundJobStatus.Running when ItemsTotal > 0 => $"{Title} ({ItemsCompleted}/{ItemsTotal})",
        BackgroundJobStatus.Running => $"{Title}...",
        BackgroundJobStatus.Complete => Loc.F("BackgroundJob.Complete", Title),
        BackgroundJobStatus.Failed => Loc.F("BackgroundJob.Failed", Title),
        BackgroundJobStatus.Cancelled => Loc.F("BackgroundJob.Cancelled", Title),
        _ => Title
    };
}

/// <summary>
/// Background job types
/// </summary>
public enum BackgroundJobType
{
    Download,
    SubscriptionCheck,
    AutoDownload,
    Import,
    Export,
    DatabaseOperation,
    MediaConversion
}

/// <summary>
/// Background job status
/// </summary>
public enum BackgroundJobStatus
{
    Queued,
    Running,
    Complete,
    Failed,
    Cancelled,
    Paused
}
