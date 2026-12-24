using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Livestreams and metadata refresh in the Library: recording a stream, the question before queueing one, and
/// refreshing the metadata of videos.
/// </summary>
public partial class LibraryViewModel
{
    private ILivestreamRecorder? _recorder;
    private IMetadataRefreshService? _metadataRefresh;
    private bool _queueingAnyway;

    /// <summary>Starts recordings; the app's by default.</summary>
    internal ILivestreamRecorder? Recorder
    {
        get => _recorder ??= App.ServiceProvider?.GetService<ILivestreamRecorder>();
        set => _recorder = value;
    }

    /// <summary>Refreshes metadata; the app's by default.</summary>
    internal IMetadataRefreshService? MetadataRefresh
    {
        get => _metadataRefresh ??= App.ServiceProvider?.GetService<IMetadataRefreshService>();
        set => _metadataRefresh = value;
    }

    /// <summary>The stream that Add to queue asks about: it cannot be downloaded like a finished video yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLivestreamQueueConfirmOpen))]
    [NotifyPropertyChangedFor(nameof(LivestreamQueueQuestion))]
    [NotifyPropertyChangedFor(nameof(RecordChoiceLabel))]
    private Video? _livestreamToQueue;

    public bool IsLivestreamQueueConfirmOpen => LivestreamToQueue != null;

    public string LivestreamQueueQuestion => LivestreamToQueue == null
        ? string.Empty
        : LivestreamToQueue.LiveStatus == VideoLiveStatus.Upcoming
            ? Loc.F("Library.QueueUpcomingStream", LivestreamToQueue.Title, LivestreamToQueue.LiveBadge ?? string.Empty)
            : Loc.F("Library.QueueLiveStream", LivestreamToQueue.Title);

    /// <summary>"Record now" for a live stream, "Record when it starts" for an upcoming one.</summary>
    public string RecordChoiceLabel => LivestreamToQueue?.LiveStatus == VideoLiveStatus.Upcoming ? Loc.T("Library.RecordWhenItStarts") : Loc.T("Library.RecordNow");

    /// <summary>Whether a metadata refresh is running.</summary>
    [ObservableProperty]
    private bool _isRefreshingMetadata;

    /// <summary>Add to queue on an upcoming or live stream asks first.</summary>
    private bool AskBeforeQueueingLivestream(Video video)
    {
        if (!video.IsWaitingLivestream || _queueingAnyway)
            return false;

        _logger.LogInformation("Add to queue on a livestream ({LiveStatus}): asking first: {Url}", video.LiveStatus, video.Url);
        LivestreamToQueue = video;
        return true;
    }

    [RelayCommand]
    private async Task QueueLivestreamAnywayAsync()
    {
        var video = LivestreamToQueue;
        LivestreamToQueue = null;
        if (video == null)
            return;

        _logger.LogInformation("Queueing the livestream anyway: {Url}", video.Url);
        _queueingAnyway = true;
        try
        {
            await AddToQueueAsync(video);
        }
        finally
        {
            _queueingAnyway = false;
        }
    }

    [RelayCommand]
    private async Task RecordLivestreamToQueueAsync()
    {
        var video = LivestreamToQueue;
        LivestreamToQueue = null;
        if (video != null)
            await RecordLivestreamAsync(video);
    }

    [RelayCommand]
    private void CancelLivestreamQueue()
    {
        _logger.LogInformation("Queueing the livestream cancelled: {Url}", LivestreamToQueue?.Url ?? "(none)");
        LivestreamToQueue = null;
    }

    /// <summary>The choices of one stream, while their dialog is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStreamChoicesOpen))]
    private StreamChoicesViewModel? _streamChoices;

    public bool IsStreamChoicesOpen => StreamChoices != null;

    [RelayCommand]
    private void OpenStreamChoices(Video? video)
    {
        if (video != null)
            StreamChoices = new StreamChoicesViewModel(video);
    }

    [RelayCommand]
    private void CloseStreamChoices() => StreamChoices = null;

    [RelayCommand]
    private async Task SaveStreamChoicesAsync()
    {
        if (StreamChoices is not { } choices)
            return;

        var video = choices.Video;
        try
        {
            var actions = choices.ToActions();
            var saved = await _videoRepository.SetLivestreamActionsAsync(video.Id, actions);
            _logger.LogInformation("Livestream choices: VideoId={VideoId}, Saved={Saved}, Actions={Actions}", video.Id, saved, actions);
            StreamChoices = null;
            await ReplaceRowAsync(video);
            if (!saved)
                ShowResult(Loc.T("Library.StreamAlreadyEnded"), isError: true);
            else if (actions != LivestreamActions.Default && (video.DontCheck || CurrentSettings?.Livestreams.Watch == false))
                ShowResult(Loc.T("Library.StreamChoicesNeedChecks"));
            else
                ShowResult(Loc.T("Library.StreamChoicesSaved"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the livestream choices of video {VideoId}", video.Id);
            ShowResult(Loc.F("Library.StreamChoicesNotSaved", ex.Message), isError: true);
        }
    }

    /// <summary>Turns off the alerts, recordings and downloads of every stream watched now (Tartube's "Cancel all livestream alerts").</summary>
    [RelayCommand]
    private async Task CancelAllStreamAlertsAsync()
    {
        try
        {
            var count = await _videoRepository.CancelLivestreamActionsAsync();
            _logger.LogInformation("All livestream alerts cancelled: Streams={Count}", count);
            ShowResult(count == 0 ? Loc.T("Library.NoStreamAlerts") : Loc.F("Library.StreamAlertsCancelled", count));
            if (count > 0)
                await LoadPageAsync(CurrentPage);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not cancel the livestream alerts");
            ShowResult(Loc.F("Library.StreamChoicesNotSaved", ex.Message), isError: true);
        }
    }

    [RelayCommand]
    private Task MarkNotLivestreamAsync(Video? video) => CorrectLiveStatusAsync(video, isStream: false);

    [RelayCommand]
    private Task MarkLivestreamAsync(Video? video) => CorrectLiveStatusAsync(video, isStream: true);

    private async Task CorrectLiveStatusAsync(Video? video, bool isStream)
    {
        if (video == null)
        {
            await CorrectSelectedLiveStatusAsync(isStream);
            return;
        }

        try
        {
            await _videoRepository.CorrectLiveStatusAsync(video.Id, isStream);
            _logger.LogInformation("Live status corrected: VideoId={VideoId}, IsStream={IsStream}", video.Id, isStream);
            await ReplaceRowAsync(video);
            ShowResult(Loc.F(isStream ? "Library.NowAStream" : "Library.NowNotAStream", video.Title));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not correct the live status of video {VideoId}", video.Id);
            ShowResult(Loc.F("Library.StreamChoicesNotSaved", ex.Message), isError: true);
        }
    }

    /// <summary>Not a livestream, or a livestream after all, for the selected videos (the toolbar).</summary>
    private async Task CorrectSelectedLiveStatusAsync(bool isStream)
    {
        var ids = SelectedVideos.Select(v => v.Id).ToList();
        if (ids.Count == 0)
            return;

        try
        {
            foreach (var id in ids)
                await _videoRepository.CorrectLiveStatusAsync(id, isStream);
            _logger.LogInformation("Live status corrected for {Count} videos: IsStream={IsStream}", ids.Count, isStream);
            SelectedVideos.Clear();
            ShowResult(Loc.F(isStream ? "Library.SelectedNowStreams" : "Library.SelectedNotStreams", ids.Count));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not correct the live status of {Count} videos", ids.Count);
            ShowResult(Loc.F("Library.StreamChoicesNotSaved", ex.Message), isError: true);
        }

        await LoadPageAsync(CurrentPage);
    }

    /// <summary>Keeps what an interrupted recording left as the video's file.</summary>
    [RelayCommand]
    private async Task FinishRecordingAsync(Video? video)
    {
        if (Recorder is not { } recorder)
            return;
        if (video == null)
        {
            await FinishSelectedRecordingsAsync(recorder);
            return;
        }

        try
        {
            var file = await recorder.FinishAsync(video);
            await ReplaceRowAsync(video);
            if (file == null)
                ShowResult(Loc.F("Library.NothingToFinish", video.Title), isError: true);
            else
                ShowResult(Loc.F("Library.RecordingKept", file));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not finish the recording of {Url}", video.Url);
            ShowResult(Loc.F("Library.CouldNotFinishRecording", ex.Message), isError: true);
        }
    }

    /// <summary>Finish recording for the selected videos (the toolbar): those with nothing recorded are left as they are.</summary>
    private async Task FinishSelectedRecordingsAsync(ILivestreamRecorder recorder)
    {
        var videos = SelectedVideos.ToList();
        if (videos.Count == 0)
            return;

        var kept = 0;
        string? error = null;
        foreach (var video in videos)
        {
            try
            {
                if (await recorder.FinishAsync(video) != null)
                    kept++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not finish the recording of {Url}", video.Url);
                error ??= Loc.F("Library.CouldNotFinishRecording", ex.Message);
            }
        }

        _logger.LogInformation("Finished {Kept} of {Count} selected recordings", kept, videos.Count);
        SelectedVideos.Clear();
        ShowResult(error ?? Loc.F("Library.RecordingsKept", kept, videos.Count), isError: error != null || kept == 0);
        await LoadPageAsync(CurrentPage);
    }

    /// <summary>Shows the video as it is saved now in its row.</summary>
    private async Task ReplaceRowAsync(Video video)
    {
        var current = await _videoRepository.GetByIdAsync(video.Id);
        var index = Videos.IndexOf(video);
        if (current != null && index >= 0)
            Videos[index] = current;
    }

    /// <summary>Record (live) or Record when it starts (upcoming), from the video's menu.</summary>
    [RelayCommand]
    private async Task RecordLivestreamAsync(Video? video)
    {
        video ??= SelectedVideo;
        if (video == null)
            return;

        if (!video.IsWaitingLivestream)
        {
            ShowResult(Loc.F("Library.NothingToRecord", video.Title), isError: true);
            return;
        }

        var recorder = Recorder;
        if (recorder == null)
        {
            _logger.LogError("Recording is not available: no recorder");
            return;
        }

        try
        {
            if (!await recorder.RecordAsync(video))
            {
                ShowResult(Loc.F("Library.CouldNotRecord", video.Title, Loc.T("Library.ItIsBeingDownloaded")), isError: true);
                return;
            }

            ShowResult(video.LiveStatus == VideoLiveStatus.Upcoming
                ? Loc.F("Library.WillBeRecorded", video.Title)
                : Loc.F("Library.RecordingSeeQueueDownloads", video.Title));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not record {Url}", video.Url);
            ShowResult(Loc.F("Library.CouldNotRecord", video.Title, ex.Message), isError: true);
        }
    }

    private CancellationTokenSource? _metadataCancel;

    /// <summary>Stops the refresh or reload after the video it is at; the ones before it keep what they got.</summary>
    [RelayCommand]
    private void CancelMetadataRefresh()
    {
        _logger.LogInformation("Metadata refresh: cancel asked");
        _metadataCancel?.Cancel();
    }

    /// <summary>Refresh metadata of one video (its menu) or of the selected videos (the toolbar), from the site.</summary>
    [RelayCommand]
    private Task RefreshMetadataAsync(Video? video) => UpdateMetadataAsync(video, async (refresh, ids, title, token) =>
    {
        var result = await refresh.RefreshAsync(ids, title, token);
        return (result.Details, result.Failed > 0);
    });

    /// <summary>The same from the files saved with the videos, for when the site is out of reach or no longer has them.</summary>
    [RelayCommand]
    private Task ReloadMetadataAsync(Video? video) => UpdateMetadataAsync(video, async (refresh, ids, title, token) =>
    {
        var result = await refresh.ReloadFromFilesAsync(ids, title, token);
        return (result.Details, result.NotReloaded > 0);
    });

    private async Task UpdateMetadataAsync(Video? video,
        Func<IMetadataRefreshService, IReadOnlyList<int>, string, CancellationToken, Task<(string Details, bool IsError)>> update)
    {
        var ids = video != null ? [video.Id] : SelectedVideos.Select(v => v.Id).ToList();
        if (ids.Count == 0 || IsRefreshingMetadata)
            return;

        var refresh = MetadataRefresh;
        if (refresh == null)
        {
            _logger.LogError("Metadata refresh is not available");
            return;
        }

        using var cancel = _metadataCancel = new CancellationTokenSource();
        IsRefreshingMetadata = true;
        ShowResult(ids.Count == 1 && video != null
            ? Loc.F("Library.RefreshingTheMetadataOf", video.Title)
            : Loc.F("Library.RefreshingTheMetadataOfVideos", ids.Count));
        try
        {
            var title = ids.Count == 1 && video != null ? video.Title : Loc.F("Library.CountVideos", ids.Count);
            var (details, isError) = await Task.Run(() => update(refresh, ids, title, cancel.Token));
            if (video == null)
                SelectedVideos.Clear();
            ShowResult(details, isError: isError);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            ShowResult(Loc.T("Library.MetadataCancelled"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Metadata refresh of {Count} videos failed", ids.Count);
            ShowResult(Loc.F("Library.CouldNotRefreshTheMetadata", ex.Message), isError: true);
        }
        finally
        {
            _metadataCancel = null;
            IsRefreshingMetadata = false;
        }

        await LoadPageAsync(CurrentPage);
    }
}
