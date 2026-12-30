using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for video player with watch history tracking
/// </summary>
public partial class VideoPlayerViewModel : ViewModelBase, IDisposable
{
    private readonly IVideoPlayerService _playerService;
    private readonly IWatchHistoryRepository _watchHistoryRepository;
    private readonly ILogger<VideoPlayerViewModel> _logger;
    private readonly AppSettings? _settings;
    private readonly DispatcherTimer _watchHistoryUpdateTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly SemaphoreSlim _watchHistoryLock = new(1, 1);
    private readonly SemaphoreSlim _transport = new(1, 1);
    private PlaybackQueue _queue = new([]);
    private Video? _currentVideo;
    private double _resumePosition;
    private bool _isClosing;
    private bool _isDisposed;
    private readonly SemaphoreSlim _switchVideo = new(1, 1);
    private int _selectionVersion;
    private int _stopVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlaying))]
    [NotifyPropertyChangedFor(nameof(IsPaused))]
    [NotifyPropertyChangedFor(nameof(IsVideoSurfaceVisible))]
    private PlayerState _playerState = PlayerState.Idle;

    [ObservableProperty]
    private double _position;

    [ObservableProperty]
    private double _duration;

    [ObservableProperty]
    private double _percentComplete;

    [ObservableProperty]
    private double _volume = 1.0;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeedTip))]
    private double _playbackSpeed = 1.0;

    [ObservableProperty]
    private bool _isFullscreen;

    [ObservableProperty]
    private string _videoTitle = Loc.T("VideoPlayer.NoVideoLoaded");

    [ObservableProperty]
    private string _positionText = "00:00";

    [ObservableProperty]
    private string _durationText = "00:00";

    [ObservableProperty]
    private bool _showControls = true;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private string? _streamErrorDetails;

    [ObservableProperty]
    private string _copyDetailsLabel = Loc.T("Queue.CopyDetails");

    [RelayCommand]
    private async Task CopyStreamErrorAsync()
    {
        CopyDetailsLabel = await AppLog.CopyAsync(StreamErrorDetails)
            ? Loc.T("Subscriptions.Copied") : Loc.T("LogActions.NothingToCopy");
        await Task.Delay(1500);
        CopyDetailsLabel = Loc.T("Queue.CopyDetails");
    }

    partial void OnHasErrorChanged(bool value)
    {
        if (!value)
            StreamErrorDetails = null;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVideoSurfaceVisible))]
    private bool _hasError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVideoSurfaceVisible))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AudioTip))]
    private List<ShownLabel> _availableAudioTracks = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CaptionsTip))]
    private List<ShownLabel> _availableSubtitleTracks = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AudioTip))]
    private int _selectedAudioTrack = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CaptionsEnabled), nameof(CaptionsTip))]
    private int _selectedSubtitleTrack = -1;

    [ObservableProperty]
    private bool _autoPlayNext;

    [ObservableProperty]
    private bool _isShuffled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RepeatModeLabel))]
    private RepeatMode _repeatMode = RepeatMode.Off;

    [ObservableProperty]
    private bool _hasQueue;

    [ObservableProperty]
    private string _queuePositionText = string.Empty;

    [ObservableProperty]
    private string _upNextTitle = string.Empty;

    public string RepeatModeLabel => RepeatMode switch
    {
        RepeatMode.All => Loc.T("VideoPlayer.RepeatAll"),
        RepeatMode.One => Loc.T("VideoPlayer.RepeatOne"),
        _ => Loc.T("VideoPlayer.RepeatOff")
    };

    public bool CanPlayNext => _queue.CanGoNext;

    public bool CanPlayPrevious => _queue.CanGoPrevious;

    public bool IsPlaying => PlayerState == PlayerState.Playing;
    public bool IsPaused => PlayerState == PlayerState.Paused;
    public bool IsVideoSurfaceVisible => !HasError && !IsLoading;

    public event EventHandler? CloseRequested;

    public IVideoPlayerService PlayerService => _playerService;

    public VideoPlayerViewModel(
        IVideoPlayerService playerService,
        IWatchHistoryRepository watchHistoryRepository,
        ILogger<VideoPlayerViewModel> logger,
        AppSettings? settings = null)
    {
        _playerService = playerService;
        _watchHistoryRepository = watchHistoryRepository;
        _logger = logger;
        _settings = settings;
        SetAutoPlayQuietly(false);

        AttachPlayerEvents();
        _watchHistoryUpdateTimer.Tick += async (_, _) => await UpdateWatchHistoryAsync();
    }

    private AppSettings? CurrentSettings => _settings ?? App.ServiceProvider?.GetService<AppSettings>();

    private bool _isSettingAutoPlay;

    /// <summary>Play All and Shuffle go on through the list; otherwise the last choice in the player counts.</summary>
    private void SetAutoPlayQuietly(bool playAll)
    {
        _isSettingAutoPlay = true;
        try
        {
            AutoPlayNext = playAll || CurrentSettings?.AutoPlayNext == true;
        }
        finally
        {
            _isSettingAutoPlay = false;
        }
    }

    partial void OnAutoPlayNextChanged(bool value)
    {
        if (_isSettingAutoPlay || CurrentSettings is not { } settings || settings.AutoPlayNext == value)
            return;

        settings.AutoPlayNext = value;
        _logger.LogInformation("Auto-play next changed: {AutoPlayNext}", value);
        _ = SaveSettingsAsync(settings);
    }

    private async Task SaveSettingsAsync(AppSettings settings)
    {
        try
        {
            if (App.ServiceProvider?.GetService<ISettingsService>() is { } settingsService)
                await settingsService.SaveSettingsAsync(settings);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not remember the auto-play choice");
        }
    }

    partial void OnPlayerStateChanged(PlayerState value)
    {
        IsLoading = value == PlayerState.Loading;
    }

    private void AttachPlayerEvents()
    {
        _playerService.StateChanged += OnPlayerStateChanged;
        _playerService.PositionChanged += OnPositionChanged;
        _playerService.ErrorOccurred += OnErrorOccurred;
        _playerService.MediaLoaded += OnMediaLoaded;
        _playerService.EndReached += OnEndReached;
        _playerService.TracksChanged += OnTracksChanged;
    }

    /// <summary>Raised when the window should enter or leave fullscreen.</summary>
    public event EventHandler<bool>? FullscreenRequested;

    /// <summary>File checks on a disconnected drive can hang for a long time; give up after this.</summary>
    internal static TimeSpan FileCheckTimeout { get; set; } = TimeSpan.FromSeconds(8);

    private double _lastKnownPosition;

    /// <summary>
    /// Checks the video file off the UI thread. Returns null when it can be played, otherwise the message
    /// to show: a missing drive is told apart from a missing file.
    /// </summary>
    internal static async Task<string?> CheckVideoFileAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Loc.T("VideoPlayer.ThisVideoHasNoDownloaded");
        var check = Task.Run(() =>
        {
            if (File.Exists(path))
                return null;
            var root = Path.GetPathRoot(path);
            return !string.IsNullOrEmpty(root) && !Directory.Exists(root)
                ? Loc.F("VideoPlayer.TheDriveThatHoldsThis", root, path)
                : Loc.F("VideoPlayer.TheVideoFileWasNot", path);
        });
        var finished = await Task.WhenAny(check, Task.Delay(FileCheckTimeout));
        return finished == check
            ? await check
            : Loc.F("VideoPlayer.TheDriveHoldingThisVideo", path);
    }

    /// <summary>
    /// The file to play, see <see cref="VideoPlayerService.FindPlayableFile"/>; the recorded path when there is none or the
    /// drive does not answer, so that <see cref="CheckVideoFileAsync"/> says what is wrong with it.
    /// </summary>
    private static async Task<string?> FindFileToPlayAsync(Video video, string? downloadFolder)
    {
        var find = Task.Run(() => VideoPlayerService.FindPlayableFile(video.FilePath, downloadFolder));
        return (await Task.WhenAny(find, Task.Delay(FileCheckTimeout)) == find ? await find : null)
               ?? VideoPlayerService.ResolveVideoFilePath(video.FilePath, downloadFolder);
    }

    /// <summary>Serialize library selections with Next, Previous and automatic advancement. The latest selection wins.</summary>
    internal async Task SelectVideoAsync(Func<VideoPlayerViewModel, Task> load)
    {
        var selection = ++_selectionVersion;
        _stopVersion++;
        _streamLookup?.Cancel();
        CancelPendingVideoClick();
        await _switchVideo.WaitAsync();
        try
        {
            if (_isClosing || _isDisposed || selection != _selectionVersion)
                return;

            if (_currentVideo != null)
            {
                _watchHistoryUpdateTimer.Stop();
                await StopAsync();
                _currentVideo = null;
                _playingStream = null;
                Position = Duration = PercentComplete = _lastKnownPosition = 0;
                PositionText = DurationText = FormatTime(0);
            }

            if (!_isClosing && !_isDisposed && selection == _selectionVersion)
                await load(this);
        }
        finally
        {
            _switchVideo.Release();
        }
    }

    /// <summary>
    /// Loads an ordered playback queue and starts playing at <paramref name="startIndex"/>. With
    /// <paramref name="playAll"/> or <paramref name="shuffle"/> it plays on through the queue.
    /// </summary>
    public async Task LoadQueueAsync(
        IReadOnlyList<Video> videos,
        int startIndex = 0,
        bool shuffle = false,
        bool autoplay = false,
        bool playAll = false)
    {
        SetAutoPlayQuietly(playAll || shuffle);
        var previousRepeat = RepeatMode;
        _queue = new PlaybackQueue(videos, startIndex, shuffle)
        {
            RepeatMode = previousRepeat
        };
        SyncQueueState();

        if (_queue.Current is not { } current)
        {
            HasError = true;
            ErrorMessage = Loc.T("VideoPlayer.NoPlayableVideosInQueue");
            return;
        }

        _logger.LogInformation("Loaded playback queue: Count={Count}, StartIndex={StartIndex}, Shuffle={Shuffle}, Starting={Title}",
            _queue.Count, _queue.CurrentIndex, _queue.IsShuffled, current.Title);

        await LoadVideoInternalAsync(current, autoplay, ignoreSavedPosition: false);
    }

    /// <summary>The last video ended and nothing followed: one that joins the list now plays at once.</summary>
    private bool _endedAtListEnd;

    /// <summary>
    /// Plays the videos that are ready and adds each of <paramref name="later"/> when it comes ("Download and watch" of
    /// several videos). It stops adding when something else is played or the player closes.
    /// </summary>
    public async Task LoadGrowingQueueAsync(IReadOnlyList<Video> ready, ChannelReader<Video> later)
    {
        await LoadQueueAsync(ready, autoplay: true, playAll: true);
        _ = AddWhenReadyAsync(_queue, later);
    }

    private async Task AddWhenReadyAsync(PlaybackQueue queue, ChannelReader<Video> later)
    {
        try
        {
            await foreach (var video in later.ReadAllAsync())
            {
                if (_isClosing || _isDisposed || !ReferenceEquals(queue, _queue))
                    return;
                queue.Append(video);
                SyncQueueState();
                _logger.LogInformation("Added to the playback queue: {Title} ({Position})", video.Title, QueuePositionText);
                if (_endedAtListEnd && AutoPlayNext)
                    await AdvanceAfterEndAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not add a downloaded video to the playback queue");
        }
    }

    public Task LoadVideoAsync(Video video, bool autoplay = false)
    {
        var previousRepeat = RepeatMode;
        _queue = new PlaybackQueue([video], startIndex: 0)
        {
            RepeatMode = previousRepeat
        };
        SyncQueueState();
        return LoadVideoInternalAsync(video, autoplay, ignoreSavedPosition: false);
    }

    private CancellationTokenSource? _streamLookup;
    private Uri? _playingStream;
    private DownloadAndWatch? _startupRetry;

    /// <summary>Resolve the web stream after opening the player so closing it cancels the lookup.</summary>
    internal async Task LoadOnlineAsync(Video video, DownloadAndWatch? resolver = null, bool retry = false)
    {
        if (_isClosing || _isDisposed)
            return;

        using var lookup = new CancellationTokenSource();
        _streamLookup?.Cancel();
        _streamLookup = lookup;
        _queue = new PlaybackQueue([]) { RepeatMode = RepeatMode };
        SyncQueueState();
        VideoTitle = video.Title;
        IsLoading = true;
        HasError = false;
        try
        {
            resolver ??= DownloadAndWatch.For(_settings);
            var result = video is { PlayOnline: true, CanPlay: true }
                ? await resolver.LookupStreamAsync(video.Url, lookup.Token)
                : null;
            if (lookup.IsCancellationRequested || _isClosing || _isDisposed)
                return;
            if (result?.Stream == null)
            {
                ErrorMessage = Loc.T("VideoPlayer.OnlineUnavailable");
                StreamErrorDetails = result?.Details;
                HasError = true;
                return;
            }
            IsLoading = false;
            _startupRetry = retry ? null : resolver;
            await LoadStreamAsync(video, result.Stream);
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_streamLookup, lookup))
            {
                _streamLookup = null;
                IsLoading = false;
            }
        }
    }

    /// <summary>Plays a web stream in LibVLC and keeps watch history on the library video.</summary>
    public async Task LoadStreamAsync(Video video, Uri stream, bool autoplay = true)
    {
        _endedAtListEnd = false;
        CancelPendingVideoClick();
        var stopVersion = _stopVersion;
        _queue = new PlaybackQueue([video], startIndex: 0) { RepeatMode = RepeatMode };
        SyncQueueState();
        if (_isClosing || _isDisposed)
            return;

        try
        {
            _logger.LogInformation("Loading the stream of {Title}", video.Title);
            _playingStream = stream;
            _currentVideo = video;
            VideoTitle = video.Title;
            HasError = false;
            ErrorMessage = string.Empty;
            _resumePosition = 0;
            _lastKnownPosition = 0;
            Position = 0;
            _lastCaptionTrack = 1;
            await RunTransportAsync(() => _playerService.LoadStream(stream));
            if (_isClosing || _isDisposed)
                return;
            _playerService.Volume = Volume;
            _playerService.PlaybackSpeed = PlaybackSpeed;
            IsMuted = _playerService.IsMuted;
            _watchHistoryUpdateTimer.Start();
            if (autoplay && stopVersion == _stopVersion)
                await PlayAsync();
        }
        catch (Exception ex)
        {
            _startupRetry = null;
            StreamErrorDetails = StreamDetails(video, stream, ex.Message);
            _logger.LogError("Could not load stream. {Details}", StreamErrorDetails);
            HasError = true;
            ErrorMessage = Loc.T("VideoPlayer.StreamFailed");
        }
    }

    private async Task LoadVideoInternalAsync(Video video, bool autoplay, bool ignoreSavedPosition)
    {
        _endedAtListEnd = false;
        // A click on the previous video must not pause or play this one
        CancelPendingVideoClick();
        var stopVersion = _stopVersion;
        var downloadFolder = CurrentSettings?.DownloadFolder;
        var resolvedPath = await FindFileToPlayAsync(video, downloadFolder);

        VideoTitle = video.Title;
        var problem = await CheckVideoFileAsync(resolvedPath);
        if (problem != null)
        {
            _logger.LogError("Cannot load video: {Problem} - RawPath={RawPath}, ResolvedPath={ResolvedPath}",
                problem, video.FilePath, resolvedPath);
            HasError = true;
            ErrorMessage = problem;
            return;
        }
        if (_isClosing || _isDisposed)
            return;

        try
        {
            _playingStream = null;
            _logger.LogInformation("Loading video: {Title} ({FilePath})", video.Title, resolvedPath);

            _currentVideo = video;
            VideoTitle = video.Title;
            HasError = false;
            ErrorMessage = string.Empty;

            if (ignoreSavedPosition || video.Id == 0)
            {
                _resumePosition = 0;
            }
            else
            {
                var watchHistory = await _watchHistoryRepository.GetByVideoIdAsync(video.Id);
                if (_isClosing || _isDisposed)
                    return;

                // Resume unless the video was nearly finished or barely started
                _resumePosition = watchHistory is { PercentComplete: < 95 } && watchHistory.LastPositionSeconds >= 5
                    ? watchHistory.LastPositionSeconds
                    : 0;
            }

            _lastKnownPosition = 0;
            Position = 0;
            _lastCaptionTrack = 1;
            // Opening the file touches the disk (and subtitle/dub scans); keep it off the UI thread
            var separateFiles = Data.SeparateFiles.Read(video.SeparateFiles);
            await RunTransportAsync(() =>
            {
                _playerService.SeparateFiles = separateFiles;
                _playerService.LoadMedia(resolvedPath!);
            });
            if (_isClosing || _isDisposed)
                return;
            _playerService.Volume = Volume;
            _playerService.PlaybackSpeed = PlaybackSpeed;
            IsMuted = _playerService.IsMuted;
            _watchHistoryUpdateTimer.Start();
            if (autoplay && stopVersion == _stopVersion)
                await PlayAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load video: {Title}", video.Title);
            HasError = true;
            ErrorMessage = Loc.F("VideoPlayer.FailedToLoadVideo", ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanPlayPrevious))]
    private async Task PlayPreviousAsync()
    {
        if (_isClosing || _isDisposed || !_queue.CanGoPrevious || !_switchVideo.Wait(0))
            return;

        try
        {
            await UpdateWatchHistoryAsync();
            var prev = _queue.MovePrevious();
            SyncQueueState();
            if (prev != null)
            {
                _logger.LogInformation("Switching to previous queued video: {Title} ({Position})", prev.Title, QueuePositionText);
                await LoadVideoInternalAsync(prev, autoplay: true, ignoreSavedPosition: false);
            }
        }
        finally
        {
            _switchVideo.Release();
        }
    }

    [RelayCommand(CanExecute = nameof(CanPlayNext))]
    private async Task PlayNextAsync()
    {
        if (_isClosing || _isDisposed || !_queue.CanGoNext || !_switchVideo.Wait(0))
            return;

        try
        {
            await UpdateWatchHistoryAsync();
            var next = _queue.MoveNext(fromAutoAdvance: false);
            SyncQueueState();
            if (next != null)
            {
                _logger.LogInformation("Switching to next queued video: {Title} ({Position})", next.Title, QueuePositionText);
                await LoadVideoInternalAsync(next, autoplay: true, ignoreSavedPosition: false);
            }
        }
        finally
        {
            _switchVideo.Release();
        }
    }

    [RelayCommand]
    private void ToggleShuffle()
    {
        if (!_queue.HasQueue)
            return;

        _queue.SetShuffle(!_queue.IsShuffled);
        SyncQueueState();
        _logger.LogInformation("Playback shuffle toggled: IsShuffled={IsShuffled}, Position={Position}", IsShuffled, QueuePositionText);
    }

    [RelayCommand]
    private void CycleRepeatMode()
    {
        var next = RepeatMode switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off
        };
        _queue.RepeatMode = next;
        RepeatMode = next;
        SyncQueueState();
        _logger.LogInformation("Playback repeat mode changed: {RepeatMode}", next);
    }

    private void SyncQueueState()
    {
        HasQueue = _queue.HasQueue;
        IsShuffled = _queue.IsShuffled;
        RepeatMode = _queue.RepeatMode;
        QueuePositionText = _queue.PositionLabel;
        UpNextTitle = _queue.UpNext is { } upNext && HasQueue
            ? Loc.F("VideoPlayer.UpNext", upNext.Title)
            : string.Empty;
        OnPropertyChanged(nameof(CanPlayNext));
        OnPropertyChanged(nameof(CanPlayPrevious));
        PlayNextCommand.NotifyCanExecuteChanged();
        PlayPreviousCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Close()
    {
        _logger.LogDebug("Close command requested");
        CancelPendingVideoClick();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    // LibVLC can still be closing streams after Stop was clicked. Keep the native
    // operations ordered without making the UI thread wait on the player lock.
    private async Task RunTransportAsync(Action action, bool stopping = false)
    {
        await _transport.WaitAsync();
        try
        {
            if (!_isDisposed && (!_isClosing || stopping))
                await Task.Run(action);
        }
        finally
        {
            _transport.Release();
        }
    }

    [RelayCommand]
    private Task PlayAsync() => RunTransportAsync(_playerService.Play);

    [RelayCommand]
    private Task PauseAsync() => RunTransportAsync(_playerService.Pause);

    [RelayCommand]
    private async Task StopAsync()
    {
        _logger.LogDebug("Stop command");
        CancelPendingVideoClick();
        _stopVersion++;
        _startupRetry = null;
        _streamLookup?.Cancel();
        var save = UpdateWatchHistoryAsync();
        _resumePosition = 0;
        await Task.WhenAll(save, RunTransportAsync(_playerService.Stop, stopping: true));
    }

    public async Task StopAndSaveAsync()
    {
        _isClosing = true;
        CancelPendingVideoClick();
        _watchHistoryUpdateTimer.Stop();
        await StopAsync();
        // A pending switch can still be reading the file or the previous playback position.
        await _switchVideo.WaitAsync();
        _switchVideo.Release();
        // A history write may already be in progress when the window closes.
        await _watchHistoryLock.WaitAsync();
        _watchHistoryLock.Release();
    }

    [RelayCommand]
    private Task TogglePlayPauseAsync() => RunTransportAsync(_playerService.TogglePlayPause);

    [RelayCommand]
    private void ToggleMute()
    {
        _playerService.ToggleMute();
        IsMuted = _playerService.IsMuted;
    }

    [RelayCommand]
    private void ToggleFullscreen()
    {
        IsFullscreen = !IsFullscreen;
        _playerService.IsFullscreen = IsFullscreen;
        FullscreenRequested?.Invoke(this, IsFullscreen);
    }

    /// <summary>
    /// The longest time between the two clicks of a double click on the video, the platform's double-click time
    /// (the view sets it). A single click waits this long for a second one before it plays or pauses, so a double
    /// click only toggles fullscreen and the video does not stutter between pause and play under it.
    /// </summary>
    public TimeSpan DoubleClickTime { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>The clock clicks on the video are timed with; tests replace it.</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    private CancellationTokenSource? _pendingVideoClick;
    private long _pendingVideoClickAt;
    private TimeSpan? _pendingVideoClickTime;

    /// <summary>
    /// A click on the video. One click plays or pauses once the double-click time has passed without a second one;
    /// two clicks within it toggle fullscreen. Clicks pair up on their own: a third click starts a new pair, so a
    /// triple click does not go fullscreen and straight back.
    /// </summary>
    /// <param name="clickedAt">
    /// When the click happened, from the pointer event. Clicks are paired by these times when both have one, so a
    /// double click stays one when the app was busy and handled its second click late.
    /// </param>
    public Task VideoAreaClickedAsync(TimeSpan? clickedAt = null)
    {
        var now = Clock.GetTimestamp();
        if (_pendingVideoClick != null && IsSecondClick(now, clickedAt))
        {
            CancelPendingVideoClick();
            _logger.LogDebug("Video double-clicked: toggling fullscreen");
            ToggleFullscreen();
            return Task.CompletedTask;
        }

        CancelPendingVideoClick();
        return PlayOrPauseUnlessClickedAgainAsync(now, clickedAt);
    }

    private bool IsSecondClick(long now, TimeSpan? clickedAt) =>
        clickedAt is { } at && _pendingVideoClickTime is { } first
            ? (at - first).Duration() <= DoubleClickTime
            : Clock.GetElapsedTime(_pendingVideoClickAt, now) <= DoubleClickTime;

    private async Task PlayOrPauseUnlessClickedAgainAsync(long handledAt, TimeSpan? clickedAt)
    {
        var pending = _pendingVideoClick = new CancellationTokenSource();
        _pendingVideoClickAt = handledAt;
        _pendingVideoClickTime = clickedAt;
        try
        {
            await Task.Delay(DoubleClickTime, Clock, pending.Token);
        }
        catch (OperationCanceledException)
        {
            // A second click made it a double click, or the player stopped, changed video or closed
            return;
        }

        if (!ReferenceEquals(_pendingVideoClick, pending) || _isDisposed || _isClosing)
            return;
        _pendingVideoClick = null;
        pending.Dispose();
        _logger.LogDebug("Video clicked: toggling play and pause");
        await TogglePlayPauseAsync();
    }

    /// <summary>A click on the video still waiting for a second one does nothing any more.</summary>
    private void CancelPendingVideoClick()
    {
        var pending = _pendingVideoClick;
        _pendingVideoClick = null;
        if (pending == null)
            return;
        pending.Cancel();
        pending.Dispose();
    }

    [RelayCommand]
    private void SeekForward10()
    {
        _logger.LogDebug("Seek forward 10 seconds");
        _playerService.SeekRelative(10);
    }

    [RelayCommand]
    private void SeekBackward10()
    {
        _logger.LogDebug("Seek backward 10 seconds");
        _playerService.SeekRelative(-10);
    }

    [RelayCommand]
    private void SeekToPosition(double position)
    {
        _logger.LogDebug("Seek to position: {Position:F2}", position);
        _resumePosition = 0; // the user chose where to be
        _playerService.Seek(position);
    }

    public static IReadOnlyList<double> Speeds { get; } = [0.5, 0.75, 1, 1.25, 1.5, 2];
    public static string FormatSpeed(double speed) => FormattableString.Invariant($"{speed:0.##}×");
    public string SpeedTip => Loc.F("VideoPlayer.PlaybackSpeed2", FormatSpeed(PlaybackSpeed));
    public string AudioTip => $"{Loc.T("VideoPlayer.Audio")} · {AvailableAudioTracks.ElementAtOrDefault(SelectedAudioTrack)?.Text ?? Loc.T("VideoPlayer.NoAudio")}";
    public string CaptionsTip => HasSubtitleChoice
        ? $"{Loc.T("VideoPlayer.ClosedCaptions")} (C) · {AvailableSubtitleTracks.ElementAtOrDefault(SelectedSubtitleTrack)?.Text ?? Loc.T("Common.Off")}"
        : Loc.T("VideoPlayer.NoCaptionsAvailable");

    [RelayCommand]
    private void SetSpeed(double speed)
    {
        _logger.LogDebug("Set playback speed: {Speed}x", speed);
        PlaybackSpeed = speed;
        _playerService.PlaybackSpeed = speed;
    }

    [RelayCommand]
    private async Task MarkAsWatchedAsync()
    {
        if (_currentVideo == null) return;

        _logger.LogInformation("Marking video as watched: {Title}", _currentVideo.Title);
        await WriteWatchHistoryAsync(_currentVideo.Id, id => _watchHistoryRepository.SetWatchedAsync(id, true));
    }

    [RelayCommand]
    private async Task MarkAsUnwatchedAsync()
    {
        if (_currentVideo == null) return;

        _logger.LogInformation("Marking video as unwatched: {Title}", _currentVideo.Title);
        await WriteWatchHistoryAsync(_currentVideo.Id, id => _watchHistoryRepository.SetWatchedAsync(id, false));
    }

    partial void OnVolumeChanged(double value)
    {
        _playerService.Volume = value;
    }

    partial void OnSelectedAudioTrackChanged(int value)
    {
        if (!_suppressTrackChange && value >= 0)
            _playerService.SelectedAudioTrack = value;
    }

    partial void OnSelectedSubtitleTrackChanged(int value)
    {
        if (value > 0)
            _lastCaptionTrack = value;
        if (!_suppressTrackChange && value >= 0)
            _playerService.SelectedSubtitleTrack = value;
    }

    private int _lastCaptionTrack = 1;

    public bool CaptionsEnabled
    {
        get => SelectedSubtitleTrack > 0;
        set
        {
            if (_suppressTrackChange || !HasSubtitleChoice || value == CaptionsEnabled)
                return;
            SelectedSubtitleTrack = value ? (_lastCaptionTrack < AvailableSubtitleTracks.Count ? _lastCaptionTrack : 1) : 0;
        }
    }

    partial void OnAvailableAudioTracksChanged(List<ShownLabel> value) => OnPropertyChanged(nameof(HasAudioTrackChoice));

    partial void OnAvailableSubtitleTracksChanged(List<ShownLabel> value) => OnPropertyChanged(nameof(HasSubtitleChoice));

    private void OnPlayerStateChanged(object? sender, PlayerStateChangedEventArgs e)
        => DispatchPlayerEvent(() =>
    {
        PlayerState = e.NewState;
        if (e.NewState == PlayerState.Playing)
        {
            // Also when the last video is played again
            _endedAtListEnd = false;
            RefreshTracks();
            TryResume();
        }
    });

    /// <summary>
    /// Jumps to the saved position once playback runs. Kept until the player is there, because a seek sent
    /// before the video is seekable is applied later or not at all.
    /// </summary>
    private void TryResume()
    {
        if (_resumePosition <= 0)
            return;
        var duration = _playerService.Duration;
        if (duration > 0 && _resumePosition >= duration - 1)
        {
            _resumePosition = 0;
            return;
        }
        _playerService.Seek(_resumePosition);
    }

    /// <summary>
    /// True while the user drags the progress bar; playback updates then leave the bar alone so it does not
    /// jump back under the pointer.
    /// </summary>
    public bool IsScrubbing { get; set; }

    private void OnPositionChanged(object? sender, PositionChangedEventArgs e)
        => DispatchPlayerEvent(() =>
    {
        if (e.PositionSeconds > 0)
            _startupRetry = null;
        if (_resumePosition > 0)
        {
            if (Math.Abs(e.PositionSeconds - _resumePosition) <= 2)
                _resumePosition = 0;
            else if (_playerService.State == PlayerState.Playing)
                TryResume();
        }

        _lastKnownPosition = e.PositionSeconds;
        if (!IsScrubbing)
            Position = e.PositionSeconds;
        Duration = e.DurationSeconds;
        PercentComplete = e.PercentComplete;

        PositionText = FormatTime(Position);
        DurationText = FormatTime(Duration);
    });

    private static string StreamDetails(Video video, Uri stream, string reason)
    {
        var id = DuplicateDetectionService.ExtractId(video.Url) ?? video.Id.ToString();
        return $"LibVLC ({id}) {stream.Host}{Environment.NewLine}{DownloadAndWatch.SafeError(reason)}";
    }

    private void OnErrorOccurred(object? sender, PlayerErrorEventArgs e)
    {
        var version = _stopVersion;
        var stream = _playingStream;
        DispatchPlayerEvent(async () =>
        {
            if (version != _stopVersion || !ReferenceEquals(stream, _playingStream))
                return;

            if (stream != null && _currentVideo is { } video)
            {
                var details = StreamDetails(video, stream, e.Message);
                // A signed URL can pass yt-dlp's check and then fail on the player's next range request.
                // Only retry before playback advances. Never restart a video mid-way through.
                if (_startupRetry is { } resolver && _lastKnownPosition <= 0)
                {
                    _startupRetry = null;
                    _logger.LogWarning("Stream failed to start. Requesting a fresh address once. {Details}", details);
                    try
                    {
                        await SelectVideoAsync(p => p.LoadOnlineAsync(video, resolver, retry: true));
                        return;
                    }
                    catch (Exception ex)
                    {
                        if (_isClosing || _isDisposed)
                            return;
                        details = StreamDetails(video, stream, ex.Message);
                    }
                }
                _logger.LogError("Stream playback failed. {Details}", details);
                StreamErrorDetails = details;
                ErrorMessage = Loc.T("VideoPlayer.StreamFailed");
            }
            else
            {
                _logger.LogError(e.Exception, "Player error: {Message}", e.Message);
                ErrorMessage = Loc.Shown(e.Message);
            }
            HasError = true;
        });
    }

    private void OnMediaLoaded(object? sender, MediaLoadedEventArgs e)
        => DispatchPlayerEvent(() =>
    {
        _logger.LogInformation("Media loaded - Duration: {Duration:F2}s", e.DurationSeconds);

        Duration = e.DurationSeconds;
        DurationText = FormatTime(Duration);

        RefreshTracks();
        if (_playerService.State == PlayerState.Playing)
            TryResume();
    });

    private void OnTracksChanged(object? sender, EventArgs e) => DispatchPlayerEvent(RefreshTracks);

    /// <summary>Refreshes the audio and subtitle track lists, keeping the current choices selected.</summary>
    private void RefreshTracks()
    {
        if (_playerService.State is PlayerState.Stopped or PlayerState.Loading)
            return;
        var audio = _playerService.AudioTracks.Select(track => new ShownLabel(track)).ToList();
        var subtitles = _playerService.SubtitleTracks.Select(track => new ShownLabel(track)).ToList();
        // Replacing ItemsSource can also change SelectedIndex through the two-way binding.
        _suppressTrackChange = true;
        try
        {
            if (!audio.SequenceEqual(AvailableAudioTracks))
                AvailableAudioTracks = audio;
            if (!subtitles.SequenceEqual(AvailableSubtitleTracks))
                AvailableSubtitleTracks = subtitles;
            SelectedAudioTrack = _playerService.SelectedAudioTrack;
            SelectedSubtitleTrack = _playerService.SelectedSubtitleTrack;
        }
        finally
        {
            _suppressTrackChange = false;
        }
    }

    private bool _suppressTrackChange;

    public bool HasAudioTrackChoice => AvailableAudioTracks.Count > 1;

    public bool HasSubtitleChoice => AvailableSubtitleTracks.Count > 1;

    private void OnEndReached(object? sender, EventArgs e)
        => DispatchPlayerEvent(async () =>
    {
        var selection = _selectionVersion;
        _logger.LogInformation("Playback ended for video: {Title}", _currentVideo?.Title);

        // Only a video that really played to its end counts as watched
        var duration = Duration > 0 ? Duration : _playerService.Duration;
        if (_currentVideo != null && duration > 0 && _lastKnownPosition >= duration * 0.9)
        {
            await WriteWatchHistoryAsync(_currentVideo.Id, id => _watchHistoryRepository.SetWatchedAsync(id, true));
        }

        if (_isClosing || _isDisposed || selection != _selectionVersion)
            return;

        if (RepeatMode == RepeatMode.One || ((AutoPlayNext || RepeatMode == RepeatMode.All) && _queue.HasQueue))
        {
            await AdvanceAfterEndAsync();
        }
        else
        {
            _endedAtListEnd = true;
        }
    });

    private async Task AdvanceAfterEndAsync()
    {
        if (_isClosing || _isDisposed || !_switchVideo.Wait(0))
            return;

        try
        {
            if (RepeatMode == RepeatMode.One)
            {
                var same = _queue.MoveNext(fromAutoAdvance: true);
                SyncQueueState();
                if (same != null)
                {
                    _logger.LogInformation("Repeat One: replaying {Title} from start", same.Title);
                    if (_playingStream is { } stream)
                        await LoadStreamAsync(same, stream);
                    else
                        await LoadVideoInternalAsync(same, autoplay: true, ignoreSavedPosition: true);
                }
                return;
            }

            var downloadFolder = CurrentSettings?.DownloadFolder;
            var attempts = Math.Max(1, _queue.Count);
            for (var i = 0; i < attempts; i++)
            {
                var next = _queue.MoveNext(fromAutoAdvance: true);
                SyncQueueState();
                if (next == null)
                {
                    _endedAtListEnd = true;
                    return;
                }

                var resolvedPath = await FindFileToPlayAsync(next, downloadFolder);
                var problem = await CheckVideoFileAsync(resolvedPath);
                if (problem != null && _queue.CanGoNext && i + 1 < attempts)
                {
                    _logger.LogWarning("Auto-advance skipping unplayable queued video {Title}: {Problem}", next.Title, problem);
                    continue;
                }

                _logger.LogInformation("Auto-advancing to queued video: {Title} ({Position})", next.Title, QueuePositionText);
                await LoadVideoInternalAsync(next, autoplay: true, ignoreSavedPosition: false);
                return;
            }
        }
        finally
        {
            _switchVideo.Release();
        }
    }

    private void DispatchPlayerEvent(Action action)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isDisposed && !_isClosing)
                action();
        });
    }

    private Task UpdateWatchHistoryAsync()
    {
        if (_currentVideo == null || _resumePosition > 0 ||
            _playerService.State is not (PlayerState.Playing or PlayerState.Paused))
            return Task.CompletedTask;

        var position = _playerService.Position;
        var duration = _playerService.Duration;
        var speed = PlaybackSpeed;
        if (position <= 0 || duration <= 0)
            return Task.CompletedTask;

        return WriteWatchHistoryAsync(_currentVideo.Id,
            id => _watchHistoryRepository.UpdatePositionAsync(id, position, duration, speed));
    }

    private async Task WriteWatchHistoryAsync(int videoId, Func<int, Task> write)
    {
        if (videoId == 0) return; // A Classic download has no library record.
        await _watchHistoryLock.WaitAsync();
        try
        {
            await write(videoId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update watch history for video {VideoId}", videoId);
        }
        finally
        {
            _watchHistoryLock.Release();
        }
    }

    private static string FormatTime(double seconds)
    {
        var timeSpan = TimeSpan.FromSeconds(seconds);
        return timeSpan.Hours > 0
            ? $"{(int)timeSpan.TotalHours:D2}:{timeSpan.Minutes:D2}:{timeSpan.Seconds:D2}"
            : $"{timeSpan.Minutes:D2}:{timeSpan.Seconds:D2}";
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _logger.LogDebug("Disposing VideoPlayerViewModel");
        _streamLookup?.Cancel();

        CancelPendingVideoClick();
        _watchHistoryUpdateTimer.Stop();

        _playerService.StateChanged -= OnPlayerStateChanged;
        _playerService.PositionChanged -= OnPositionChanged;
        _playerService.ErrorOccurred -= OnErrorOccurred;
        _playerService.MediaLoaded -= OnMediaLoaded;
        _playerService.EndReached -= OnEndReached;
        _playerService.TracksChanged -= OnTracksChanged;

        _isDisposed = true;
    }
}
