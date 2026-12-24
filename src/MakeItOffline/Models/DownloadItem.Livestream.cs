using System;
using System.ComponentModel;
using MakeItOffline.Avalonia.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// A download that records a livestream: it has no size or end to show a percentage of, only how long it has
/// recorded and how much.
/// </summary>
public partial class DownloadItem
{
    /// <summary>Records a livestream instead of downloading a finished video.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecordingText))]
    [NotifyPropertyChangedFor(nameof(CanStopRecording))]
    private bool _isLiveRecording;

    /// <summary>The stream has not started; yt-dlp waits for it (<c>--wait-for-video</c>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecordingText))]
    private bool _isWaitingForStream;

    /// <summary>When the stream is scheduled to start (UTC), for a recording that waits.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecordingText))]
    private DateTime? _liveStartsAt;

    /// <summary>How much of the stream has been recorded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecordingText))]
    private TimeSpan _recordedDuration;

    /// <summary>Stop recording was pressed: the recording ends and what was recorded is kept.</summary>
    public bool StopRecordingRequested { get; set; }

    /// <summary>Whether Stop recording can be pressed.</summary>
    public bool CanStopRecording => IsLiveRecording && Status == DownloadStatus.Downloading;

    /// <summary>"● Recording 00:42:10 · 1.2 GB", or "Waiting for stream (starts 18:00)"; null for other downloads.</summary>
    public string? RecordingText
    {
        get
        {
            if (!IsLiveRecording)
                return null;
            if (IsWaitingForStream && RecordedDuration == TimeSpan.Zero && DownloadedBytes == 0)
            {
                return LiveStartsAt is { } start
                    ? Loc.F("Queue.WaitingForStreamStarts", DateTime.SpecifyKind(start, DateTimeKind.Utc).ToLocalTime().ToString("HH:mm", Loc.Culture))
                    : Loc.T("Queue.WaitingForStream");
            }

            var duration = $"{(int)RecordedDuration.TotalHours:00}:{RecordedDuration.Minutes:00}:{RecordedDuration.Seconds:00}";
            return Status == DownloadStatus.Downloading
                ? Loc.F("Queue.Recording", duration, FormatBytes(DownloadedBytes))
                : Loc.F("Queue.Recorded", duration, FormatBytes(DownloadedBytes));
        }
    }

    /// <summary>The recording line and Stop recording follow the status and the bytes recorded.</summary>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (IsLiveRecording && e.PropertyName is nameof(Status) or nameof(DownloadedBytes))
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(RecordingText)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(CanStopRecording)));
        }
    }
}
