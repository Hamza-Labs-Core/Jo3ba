using System;
using System.Linq;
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
            ? $"\"{LivestreamToQueue.Title}\" has not started ({LivestreamToQueue.LiveBadge}). A download now would fail. Record it when it starts instead?"
            : $"\"{LivestreamToQueue.Title}\" is live now. A download now would save it unfinished. Record it instead?";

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

    [RelayCommand]
    private Task EnableStreamAlarmAsync(Video video) => SetStreamAlarmAsync(video, true);

    [RelayCommand]
    private Task MuteStreamAlarmAsync(Video video) => SetStreamAlarmAsync(video, false);

    [RelayCommand]
    private Task ResetStreamAlarmAsync(Video video) => SetStreamAlarmAsync(video, null);

    private async Task SetStreamAlarmAsync(Video video, bool? enabled)
    {
        if (video == null)
            return;

        try
        {
            var saved = await _videoRepository.SetLivestreamAlarmAsync(video.Id, enabled);
            var current = await _videoRepository.GetByIdAsync(video.Id);
            var index = Videos.IndexOf(video);
            if (current != null && index >= 0)
                Videos[index] = current;

            if (!saved)
                ShowResult(Loc.T("Library.AlarmNoLongerUpcoming"), isError: true);
            else if (enabled == true && (video.DontCheck || CurrentSettings?.Livestreams.Watch == false))
                ShowResult(Loc.T("Library.AlarmNeedsChecks"));
            else
                ShowResult(Loc.T(enabled switch
                {
                    true => "Library.AlarmEnabled",
                    false => "Library.AlarmMuted",
                    null => "Library.AlarmReset"
                }));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not change the alarm for video {VideoId}", video.Id);
            ShowResult(Loc.T("Library.AlarmSaveFailed"), isError: true);
        }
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
            ShowResult($"\"{video.Title}\" is not an upcoming or live stream, so there is nothing to record.", isError: true);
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
                ? $"\"{video.Title}\" will be recorded when it starts. See Queue → Downloads."
                : Loc.F("Library.RecordingSeeQueueDownloads", video.Title));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not record {Url}", video.Url);
            ShowResult(Loc.F("Library.CouldNotRecord", video.Title, ex.Message), isError: true);
        }
    }

    /// <summary>Refresh metadata of one video (its menu) or of the selected videos (the toolbar).</summary>
    [RelayCommand]
    private async Task RefreshMetadataAsync(Video? video)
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

        IsRefreshingMetadata = true;
        ShowResult(ids.Count == 1 && video != null
            ? Loc.F("Library.RefreshingTheMetadataOf", video.Title)
            : Loc.F("Library.RefreshingTheMetadataOfVideos", ids.Count));
        try
        {
            var title = ids.Count == 1 && video != null ? video.Title : $"{ids.Count} videos";
            var result = await refresh.RefreshAsync(ids, title);
            if (video == null)
                SelectedVideos.Clear();
            ShowResult(result.Details, isError: result.Failed > 0);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Metadata refresh of {Count} videos failed", ids.Count);
            ShowResult(Loc.F("Library.CouldNotRefreshTheMetadata", ex.Message), isError: true);
        }
        finally
        {
            IsRefreshingMetadata = false;
        }

        await LoadPageAsync(CurrentPage);
    }
}
