using System;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Represents an entry in the operations history (downloads, checks, etc.)
/// </summary>
public partial class OperationHistoryEntry : ShownObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string? VpnRoute { get; set; }

    /// <summary>
    /// The <see cref="Services.TerminalInstance.RunId"/> of the terminal showing its output, or null when it has none.
    /// </summary>
    public string? TerminalRunId { get; set; }

    /// <summary>The lines of tool output kept; the oldest are dropped past it, so memory stays bounded.</summary>
    internal const int MaxOutputLines = 2000;

    /// <summary>The batch its found videos were queued as, when batch limits applied.</summary>
    public Guid? BatchId { get; set; }

    [ObservableProperty]
    private OperationType _operationType;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private OperationStatus _status = OperationStatus.InProgress;

    [ObservableProperty]
    private double _progress = 0;

    [ObservableProperty]
    private int _progressCurrent = 0;

    [ObservableProperty]
    private int _progressTotal = 0;

    [ObservableProperty]
    private DateTime _startTime = DateTime.Now;

    [ObservableProperty]
    private DateTime? _endTime;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    /// <summary>
    /// The lines of tool output (e.g. yt-dlp stdout/stderr), which its terminal and Copy show
    /// </summary>
    public System.Collections.Generic.List<string> OutputLines { get; } = new();

    /// <summary>Appends a line to the tool output (thread-safe).</summary>
    public void AppendOutput(string line)
    {
        lock (OutputLines)
        {
            OutputLines.Add(line);
            if (OutputLines.Count > MaxOutputLines)
                OutputLines.RemoveRange(0, OutputLines.Count - MaxOutputLines);
        }
    }

    /// <summary>All output kept so far.</summary>
    public string GetOutput()
    {
        lock (OutputLines)
            return string.Join(Environment.NewLine, OutputLines);
    }

    /// <summary>
    /// Videos found during a check operation that can be downloaded
    /// </summary>
    public ObservableCollection<Video> FoundVideos { get; } = new();

    /// <summary>
    /// Whether there are found videos that can be downloaded
    /// </summary>
    public bool HasFoundVideos => FoundVideos.Count > 0;

    /// <summary>
    /// Adds found videos and notifies UI. Keeps only what queuing them needs: the operation stays in the list until the
    /// app closes, and the descriptions of thousands of videos would stay in memory with it.
    /// </summary>
    public void AddFoundVideos(System.Collections.Generic.IEnumerable<Video> videos)
    {
        foreach (var video in videos)
        {
            FoundVideos.Add(ToDownload(video));
        }
        OnPropertyChanged(nameof(HasFoundVideos));
        OnPropertyChanged(nameof(FoundVideos));
    }

    private static Video ToDownload(Video video) => new()
    {
        Id = video.Id,
        Url = video.Url,
        Title = video.Title,
        Status = video.Status,
        LiveStatus = video.LiveStatus,
        LiveStartsAt = video.LiveStartsAt,
        ChannelId = video.ChannelId,
        DownloadProfileId = video.DownloadProfileId,
        DontDownload = video.DontDownload,
        FolderBlocksDownload = video.FolderBlocksDownload,
        IsHeldOlderVideo = video.IsHeldOlderVideo,
        CreatedAt = video.CreatedAt,
        Unlisted = video.Unlisted
    };

    /// <summary>
    /// Clears found videos and notifies UI
    /// </summary>
    public void ClearFoundVideos()
    {
        FoundVideos.Clear();
        OnPropertyChanged(nameof(HasFoundVideos));
        OnPropertyChanged(nameof(FoundVideos));
    }

    public TimeSpan Duration => EndTime.HasValue
        ? EndTime.Value - StartTime
        : DateTime.Now - StartTime;

    public string DurationFormatted
    {
        get
        {
            var duration = Duration;
            if (duration.TotalHours >= 1)
                return $"{(int)duration.TotalHours}h {duration.Minutes}m";
            if (duration.TotalMinutes >= 1)
                return $"{(int)duration.TotalMinutes}m {duration.Seconds}s";
            return $"{duration.Seconds}s";
        }
    }
}

public enum OperationType
{
    Download,
    Check,
    Import,
    Export,
    Conversion,
    /// <summary>Auto-delete of old downloads</summary>
    Cleanup
}

public enum OperationStatus
{
    InProgress,
    Completed,
    Failed,
    Cancelled
}
