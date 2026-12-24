using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Continuous virtualized scroll mode (L4) for 100k+ video libraries:
/// incremental chunk loading with cancellation, deduplication, and bounded in-memory windowing.
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>Default maximum number of Video items kept in memory simultaneously during continuous scroll.</summary>
    public const int DefaultMaxInMemoryVideos = 5_000;

    private readonly HashSet<int> _loadedVideoIds = new();
    private CancellationTokenSource? _chunkLoadCts;
    private AppSettings? _observedSettings;
    private long _feedGeneration;
    private int _windowStartOffset;
    private int _nextChunkOffset;
    private bool _reachedEndOfFeed;
    private bool _isSyncingContinuousScrollSetting;
    private bool _isInitializingContinuousScroll;

    /// <summary>True when older items were trimmed from the head of the continuous scroll window.</summary>
    public bool HasTrimmedHead => ContinuousScrollMode && _windowStartOffset > 0;

    /// <summary>
    /// Upper bound on in-memory Video items during continuous scroll. When exceeded, oldest items are trimmed from the head.
    /// </summary>
    public int MaxInMemoryVideos { get; set; } = DefaultMaxInMemoryVideos;

    /// <summary>
    /// When true, replaces paged Prev/Next navigation with continuous virtualized incremental chunk loading.
    /// Defaults to false so existing paged behavior remains unchanged.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPagedMode))]
    [NotifyPropertyChangedFor(nameof(HasMoreChunks))]
    [NotifyPropertyChangedFor(nameof(CanLoadMoreChunks))]
    [NotifyPropertyChangedFor(nameof(ContinuousScrollStatusText))]
    [NotifyPropertyChangedFor(nameof(PageSizeLabel))]
    private bool _continuousScrollMode;

    /// <summary>True while an incremental chunk is being fetched and appended in continuous scroll mode.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMoreChunks))]
    private bool _isLoadingMore;

    /// <summary>True when standard Prev/Next paged navigation is active.</summary>
    public bool IsPagedMode => !ContinuousScrollMode;

    /// <summary>True when continuous scroll mode has additional items available in the database.</summary>
    public bool HasMoreChunks => ContinuousScrollMode && !_reachedEndOfFeed && _nextChunkOffset < TotalCount;

    /// <summary>True when a new chunk can be requested right now.</summary>
    public bool CanLoadMoreChunks => ContinuousScrollMode && !IsLoading && !IsLoadingMore && HasMoreChunks;

    /// <summary>Footer summary shown while in continuous scroll mode (e.g. "Showing 150 of 179,485 videos").</summary>
    public string ContinuousScrollStatusText =>
        TotalCount == 0
            ? Loc.T("Library.Showing0Videos")
            : Loc.F("Library.ShowingOfVideos", LoadedCount, TotalCount);

    /// <summary>Label for the footer batch/page size dropdown.</summary>
    public string PageSizeLabel => ContinuousScrollMode ? Loc.T("Library.ChunkSize") : Loc.T("Library.PerPage2");

    private void InitializeContinuousScroll()
    {
        var settings = CurrentSettings;
        if (settings != null)
        {
            _isInitializingContinuousScroll = true;
            _isSyncingContinuousScrollSetting = true;
            try
            {
                ContinuousScrollMode = settings.ContinuousScrollMode;
            }
            finally
            {
                _isSyncingContinuousScrollSetting = false;
                _isInitializingContinuousScroll = false;
            }

            _observedSettings = settings;
            _observedSettings.PropertyChanged += OnObservedSettingsPropertyChanged;
            foreach (var view in SystemViews.Where(v => v.Show == LibraryShow.Recent))
                view.Tip = LibraryShowFilter.RecentTip(settings.RecentViewDays);
        }
    }

    private void OnObservedSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A download session starts on the queue's thread; what the window shows changes on its own thread
        switch (e.PropertyName)
        {
            case nameof(AppSettings.LibraryCardSize):
                _ = UiThread.RunAsync(OnCardSizeChanged);
                return;
            case nameof(AppSettings.ShowNicknames):
                _ = UiThread.RunAsync(OnShowNicknamesChanged);
                return;
            case nameof(AppSettings.LibraryShowFrames):
                _ = UiThread.RunAsync(OnShowFramesChanged);
                return;
            case nameof(AppSettings.LibraryShowMarks):
                _ = UiThread.RunAsync(OnShowMarksChanged);
                return;
            case nameof(AppSettings.RecentViewDays):
            case nameof(AppSettings.LastDownloadSessionStartedAt):
                _ = UiThread.RunAsync(OnRecentRuleChanged);
                return;
            case nameof(AppSettings.SearchInTitles):
            case nameof(AppSettings.SearchInDescriptions):
            case nameof(AppSettings.SearchInUploaders):
            case nameof(AppSettings.SearchInComments):
                _ = UiThread.RunAsync(OnSearchFieldsChanged);
                return;
        }

        if (e.PropertyName != nameof(AppSettings.ContinuousScrollMode) || _observedSettings == null)
            return;

        if (ContinuousScrollMode == _observedSettings.ContinuousScrollMode)
            return;

        _isSyncingContinuousScrollSetting = true;
        try
        {
            ContinuousScrollMode = _observedSettings.ContinuousScrollMode;
        }
        finally
        {
            _isSyncingContinuousScrollSetting = false;
        }
    }

    partial void OnContinuousScrollModeChanged(bool value)
    {
        if (_isInitializingContinuousScroll)
            return;

        _logger.LogInformation("Library browse mode changed: ContinuousScrollMode={ContinuousScrollMode}", value);

        if (!_isSyncingContinuousScrollSetting && CurrentSettings is { } settings)
        {
            if (settings.ContinuousScrollMode != value)
            {
                _isSyncingContinuousScrollSetting = true;
                try
                {
                    settings.ContinuousScrollMode = value;
                }
                finally
                {
                    _isSyncingContinuousScrollSetting = false;
                }
                _ = SaveSettingsAsync(settings);
            }
        }

        CancelInFlightChunkLoad();
        NotifyContinuousScrollStateChanged();
        _ = LoadInitialDataAsync();
    }

    [RelayCommand]
    private void ToggleContinuousScrollMode()
    {
        ContinuousScrollMode = !ContinuousScrollMode;
    }

    /// <summary>
    /// Appends the next chunk of videos in continuous scroll mode with cancellation, deduplication,
    /// and bounded in-memory windowing.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanLoadMoreChunks))]
    public async Task LoadNextChunkAsync(CancellationToken cancellationToken = default)
    {
        if (!ContinuousScrollMode || IsLoading || IsLoadingMore || _reachedEndOfFeed || _nextChunkOffset >= TotalCount)
            return;

        if (cancellationToken.IsCancellationRequested)
            return;

        var generation = _feedGeneration;
        var offset = _nextChunkOffset;
        var chunkSize = Math.Max(1, PageSize);
        var filter = CurrentFilter;

        CancelInFlightChunkLoad();
        var localCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _chunkLoadCts = localCts;
        var token = localCts.Token;

        IsLoadingMore = true;
        NotifyContinuousScrollStateChanged();

        var sw = Stopwatch.StartNew();
        try
        {
            token.ThrowIfCancellationRequested();

            var chunk = await _videoRepository.GetPageAsync(filter, SelectedSort, SortDescending, offset, chunkSize, token);

            if (token.IsCancellationRequested || generation != _feedGeneration || !ContinuousScrollMode)
            {
                _logger.LogDebug("Discarded stale continuous scroll chunk (Offset={Offset}, Gen={Gen}/{CurrentGen})",
                    offset, generation, _feedGeneration);
                return;
            }

            UpdateSearchStopped(filter.SearchText);
            if (chunk.Count == 0)
            {
                _reachedEndOfFeed = true;
                return;
            }

            var added = 0;
            foreach (var video in chunk)
            {
                if (_loadedVideoIds.Add(video.Id))
                {
                    Videos.Add(video);
                    added++;
                }
            }

            _nextChunkOffset = offset + chunk.Count;
            if (chunk.Count < chunkSize || _nextChunkOffset >= TotalCount)
            {
                _reachedEndOfFeed = true;
            }

            // Enforce bounded in-memory window when scrolling deep into 100k+ libraries
            if (MaxInMemoryVideos > 0 && Videos.Count > MaxInMemoryVideos)
            {
                var excess = Videos.Count - MaxInMemoryVideos;
                for (int i = 0; i < excess; i++)
                {
                    var removed = Videos[0];
                    Videos.RemoveAt(0);
                    _loadedVideoIds.Remove(removed.Id);
                }

                _windowStartOffset += excess;
                _logger.LogDebug("Trimmed {TrimmedCount} oldest videos from continuous scroll window (Cap={Cap}, WindowStart={WindowStart})",
                    excess, MaxInMemoryVideos, _windowStartOffset);
            }

            LoadedCount = Videos.Count;
            sw.Stop();
            _logger.LogInformation(
                "Continuous scroll loaded chunk: Offset={Offset}, ChunkCount={ChunkCount}, Added={Added}, Loaded={Loaded}, Total={Total}, ElapsedMs={ElapsedMs}",
                offset, chunk.Count, added, LoadedCount, TotalCount, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Continuous scroll chunk load cancelled at offset {Offset}", offset);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading next continuous scroll chunk at offset {Offset}", offset);
        }
        finally
        {
            if (ReferenceEquals(_chunkLoadCts, localCts))
            {
                _chunkLoadCts = null;
                IsLoadingMore = false;
                NotifyContinuousScrollStateChanged();
            }
            localCts.Dispose();
        }
    }

    /// <summary>
    /// Prepends the previous chunk when scrolling back up into items that were trimmed from the head of the window.
    /// </summary>
    public async Task LoadPreviousChunkAsync(CancellationToken cancellationToken = default)
    {
        if (!ContinuousScrollMode || IsLoading || IsLoadingMore || _windowStartOffset <= 0)
            return;

        if (cancellationToken.IsCancellationRequested)
            return;

        var generation = _feedGeneration;
        var chunkSize = Math.Max(1, PageSize);
        var fetchStart = Math.Max(0, _windowStartOffset - chunkSize);
        var fetchCount = _windowStartOffset - fetchStart;
        var filter = CurrentFilter;

        CancelInFlightChunkLoad();
        var localCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _chunkLoadCts = localCts;
        var token = localCts.Token;

        IsLoadingMore = true;
        NotifyContinuousScrollStateChanged();

        try
        {
            token.ThrowIfCancellationRequested();
            var chunk = await _videoRepository.GetPageAsync(filter, SelectedSort, SortDescending, fetchStart, fetchCount, token);

            if (token.IsCancellationRequested || generation != _feedGeneration || !ContinuousScrollMode)
                return;

            var insertAt = 0;
            foreach (var video in chunk)
            {
                if (_loadedVideoIds.Add(video.Id))
                {
                    Videos.Insert(insertAt++, video);
                }
            }

            _windowStartOffset = fetchStart;

            if (MaxInMemoryVideos > 0 && Videos.Count > MaxInMemoryVideos)
            {
                var excess = Videos.Count - MaxInMemoryVideos;
                for (int i = 0; i < excess; i++)
                {
                    var lastIndex = Videos.Count - 1;
                    var removed = Videos[lastIndex];
                    Videos.RemoveAt(lastIndex);
                    _loadedVideoIds.Remove(removed.Id);
                }

                _nextChunkOffset = Math.Max(_windowStartOffset + Videos.Count, _nextChunkOffset - excess);
                _reachedEndOfFeed = _nextChunkOffset >= TotalCount;
            }

            LoadedCount = Videos.Count;
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Continuous scroll previous chunk load cancelled at offset {Offset}", fetchStart);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading previous continuous scroll chunk at offset {Offset}", fetchStart);
        }
        finally
        {
            if (ReferenceEquals(_chunkLoadCts, localCts))
            {
                _chunkLoadCts = null;
                IsLoadingMore = false;
                NotifyContinuousScrollStateChanged();
            }
            localCts.Dispose();
        }
    }

    private void ResetContinuousScrollFeed()
    {
        _feedGeneration++;
        CancelInFlightChunkLoad();
        IsLoadingMore = false;
        _loadedVideoIds.Clear();
        _windowStartOffset = 0;
        _nextChunkOffset = 0;
        _reachedEndOfFeed = false;
    }

    private void RecordDeletedFromContinuousScroll(IEnumerable<int> deletedVideoIds)
    {
        var removedCount = 0;
        foreach (var id in deletedVideoIds)
        {
            if (_loadedVideoIds.Remove(id))
                removedCount++;
        }

        if (removedCount > 0)
        {
            _nextChunkOffset = Math.Max(_windowStartOffset + Videos.Count, _nextChunkOffset - removedCount);
            _reachedEndOfFeed = _nextChunkOffset >= TotalCount;
            NotifyContinuousScrollStateChanged();
        }
    }

    private void RecordInitialChunkState(int fetchedCount)
    {
        _loadedVideoIds.Clear();
        foreach (var video in Videos)
        {
            _loadedVideoIds.Add(video.Id);
        }

        _nextChunkOffset = fetchedCount;
        _reachedEndOfFeed = fetchedCount < PageSize || _nextChunkOffset >= TotalCount;
        NotifyContinuousScrollStateChanged();
    }

    private void CancelInFlightChunkLoad()
    {
        var cts = Interlocked.Exchange(ref _chunkLoadCts, null);
        if (cts != null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed by completing task
            }
        }
    }

    private void NotifyContinuousScrollStateChanged()
    {
        OnPropertyChanged(nameof(IsPagedMode));
        OnPropertyChanged(nameof(HasMoreChunks));
        OnPropertyChanged(nameof(HasTrimmedHead));
        OnPropertyChanged(nameof(CanLoadMoreChunks));
        OnPropertyChanged(nameof(ContinuousScrollStatusText));
        OnPropertyChanged(nameof(PageSizeLabel));
        LoadNextChunkCommand.NotifyCanExecuteChanged();
    }

    partial void OnLoadedCountChanged(int value)
    {
        OnPropertyChanged(nameof(ContinuousScrollStatusText));
        OnPropertyChanged(nameof(HasMoreChunks));
        OnPropertyChanged(nameof(CanLoadMoreChunks));
        LoadNextChunkCommand.NotifyCanExecuteChanged();
    }
}
