using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Represents an entry in the operations history (downloads, checks, etc.)
/// </summary>
public partial class OperationHistoryEntry : ObservableObject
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
    /// Detailed tool output (e.g., yt-dlp stdout/stderr)
    /// </summary>
    [ObservableProperty]
    private string _toolOutput = string.Empty;

    /// <summary>
    /// Individual output lines for display
    /// </summary>
    public System.Collections.Generic.List<string> OutputLines { get; } = new();

    /// <summary>How long lines are gathered before <see cref="ToolOutput"/> shows them at once.</summary>
    internal static readonly TimeSpan PublishInterval = TimeSpan.FromMilliseconds(100);

    private int _publishScheduled;

    /// <summary>
    /// Appends a line to the tool output (thread-safe). <see cref="ToolOutput"/> is updated at most once per
    /// <see cref="PublishInterval"/> on the UI thread, so a busy operation does not post for every line.
    /// </summary>
    public void AppendOutput(string line)
    {
        lock (OutputLines)
        {
            OutputLines.Add(line);
            if (OutputLines.Count > MaxOutputLines)
                OutputLines.RemoveRange(0, OutputLines.Count - MaxOutputLines);
        }

        if (global::Avalonia.Application.Current == null)
        {
            PublishOutput();
            return;
        }
        if (Interlocked.CompareExchange(ref _publishScheduled, 1, 0) != 0)
            return;
        _ = Task.Delay(PublishInterval).ContinueWith(_ => Dispatcher.UIThread.Post(PublishOutput), TaskScheduler.Default);
    }

    /// <summary>All output kept so far, including lines <see cref="ToolOutput"/> does not show yet.</summary>
    public string GetOutput()
    {
        lock (OutputLines)
            return string.Join(Environment.NewLine, OutputLines);
    }

    private void PublishOutput()
    {
        Volatile.Write(ref _publishScheduled, 0);
        ToolOutput = GetOutput();
        OnPropertyChanged(nameof(HasToolOutput));
    }

    /// <summary>
    /// Whether there is any tool output to display
    /// </summary>
    public bool HasToolOutput => !string.IsNullOrWhiteSpace(ToolOutput);

    /// <summary>
    /// Videos found during a check operation that can be downloaded
    /// </summary>
    public ObservableCollection<Video> FoundVideos { get; } = new();

    /// <summary>
    /// Whether there are found videos that can be downloaded
    /// </summary>
    public bool HasFoundVideos => FoundVideos.Count > 0;

    /// <summary>
    /// Adds found videos and notifies UI
    /// </summary>
    public void AddFoundVideos(System.Collections.Generic.IEnumerable<Video> videos)
    {
        foreach (var video in videos)
        {
            FoundVideos.Add(video);
        }
        OnPropertyChanged(nameof(HasFoundVideos));
        OnPropertyChanged(nameof(FoundVideos));
    }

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
