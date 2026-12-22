using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Livestreams in the Queue: Stop recording, the question when Add URL gets an upcoming or live stream, and a check
/// of the watched streams on demand.
/// </summary>
public partial class QueueViewModel
{
    private IVideoRepository? _videos;
    private ILivestreamRecorder? _recorder;
    private ILivestreamMonitorService? _livestreamMonitor;

    internal IVideoRepository? Videos
    {
        get => _videos ??= App.ServiceProvider?.GetService<IVideoRepository>();
        set => _videos = value;
    }

    internal ILivestreamRecorder? Recorder
    {
        get => _recorder ??= App.ServiceProvider?.GetService<ILivestreamRecorder>();
        set => _recorder = value;
    }

    internal ILivestreamMonitorService? LivestreamMonitor
    {
        get => _livestreamMonitor ??= App.ServiceProvider?.GetService<ILivestreamMonitorService>();
        set => _livestreamMonitor = value;
    }

    /// <summary>The stream that Add URL asks about, with the route and profile chosen in the dialog.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLivestreamWarningVisible))]
    [NotifyPropertyChangedFor(nameof(LivestreamWarning))]
    [NotifyPropertyChangedFor(nameof(RecordPendingLabel))]
    private Video? _pendingLivestream;

    private (string? Route, int? ProfileId) _pendingChoice;

    public bool IsLivestreamWarningVisible => PendingLivestream != null;

    public string LivestreamWarning => PendingLivestream == null
        ? string.Empty
        : PendingLivestream.LiveStatus == VideoLiveStatus.Upcoming
            ? Loc.F("Queue.ThisLivestreamHasNotStarted", PendingLivestream.LiveBadge)
            : Loc.T("Queue.ThisLivestreamIsLiveNow");

    public string RecordPendingLabel => PendingLivestream?.LiveStatus == VideoLiveStatus.Upcoming ? Loc.T("Library.RecordWhenItStarts") : Loc.T("Library.RecordNow");



    /// <summary>
    /// Add URL on a video the library knows as an upcoming or live stream asks first. Returns true when it asks.
    /// </summary>
    private async Task<bool> AskBeforeQueueingLivestreamAsync(string url, string? route, int? profileId)
    {
        var videos = Videos;
        if (videos == null)
            return false;

        Video? video;
        try
        {
            video = await videos.GetByUrlAsync(url);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not look up {Url} for its live status: {Error}", url, ex.Message);
            return false;
        }

        if (video is not { IsWaitingLivestream: true })
            return false;

        _logger.LogInformation("Add URL on a livestream ({LiveStatus}): asking first: {Url}", video.LiveStatus, url);
        _pendingChoice = (route, profileId);
        PendingLivestream = video;
        return true;
    }

    [RelayCommand]
    private async Task QueuePendingLivestreamAsync()
    {
        var video = PendingLivestream;
        if (video == null)
            return;

        _logger.LogInformation("Queueing the livestream anyway: {Url}", video.Url);
        PendingLivestream = null;
        await QueueOnRouteAsync(video.Url, _pendingChoice.Route, _pendingChoice.ProfileId);
        CloseAddUrl();
    }

    [RelayCommand]
    private async Task RecordPendingLivestreamAsync()
    {
        var video = PendingLivestream;
        if (video == null)
            return;

        PendingLivestream = null;
        if (Recorder is not { } recorder)
            _logger.LogError("Recording is not available: no recorder");
        else if (!await recorder.RecordAsync(video))
        {
            HasDuplicateWarning = true;
            DuplicateWarningMessage = Loc.F("Library.CouldNotRecord", video.Title, Loc.T("Library.ItIsBeingDownloaded"));
            return;
        }

        CloseAddUrl();
    }

    private void CloseAddUrl()
    {
        IsAddUrlDialogOpen = false;
        NewUrl = string.Empty;
        IsPlaylistMode = false;
        HasDuplicateWarning = false;
    }

    /// <summary>Ends a recording and keeps what was recorded.</summary>
    [RelayCommand]
    private async Task StopRecordingAsync(Guid queueId)
    {
        _logger.LogInformation("Stop recording pressed: {QueueId}", queueId);
        await _queueManager.StopRecordingAsync(queueId);
    }

    /// <summary>Looks at the watched livestreams now (no control: run by name, e.g. by the tests).</summary>
    [RelayCommand]
    private async Task CheckLivestreamsNowAsync()
    {
        if (LivestreamMonitor is not { } monitor)
        {
            _logger.LogError("The livestream watcher is not available");
            return;
        }

        var result = await monitor.CheckNowAsync();
        _logger.LogInformation("Livestream check on demand: {Summary}", result.Summary);
    }
}
