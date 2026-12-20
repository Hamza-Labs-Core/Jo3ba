using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Common;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// View modes for the video library
/// </summary>
public enum ViewMode
{
    List,
    Gallery
}

/// <summary>
/// ViewModel for the Video Library Browser
/// Supports 100k+ videos with virtualization and paged loading
/// </summary>
public partial class LibraryViewModel : ViewModelBase
{
    private readonly IVideoRepository _videoRepository;
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;

    // Pagination constants and defaults
    private const int DefaultPageSize = 25;
    public static readonly int[] PageSizeOptions = { 10, 25, 50, 100 };

    [ObservableProperty]
    private int _pageSize = DefaultPageSize;

    [ObservableProperty]
    private int _currentPage = 1;

    [ObservableProperty]
    private int _totalPages = 1;

    [ObservableProperty]
    private ObservableCollection<Video> _videos = new();

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    private bool _isChangingSort;

    private int? _pendingPage;

    /// <summary>
    /// The playlist whose videos are shown, if any.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilteredBySource))]
    [NotifyPropertyChangedFor(nameof(SourceName))]
    private Playlist? _playlistFilter;

    /// <summary>
    /// Whether only the videos of one channel, playlist or library folder are shown.
    /// </summary>
    public bool IsFilteredBySource => SelectedChannel != null || PlaylistFilter != null || SelectedLibraryFolder != null
                                      || SelectedCollection != null || SelectedTagFilter != null;

    /// <summary>The playlist, library folder or collection shown, and the tag filtered by, next to "All Videos".</summary>
    public string? SourceName
    {
        get
        {
            var parts = new[]
            {
                PlaylistFilter?.DisplayName ?? SelectedLibraryFolder?.Name ?? SelectedCollection?.Name,
                SelectedTagFilter is { } tag ? $"#{tag.Name}" : null
            }.Where(p => !string.IsNullOrEmpty(p)).ToList();
            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
    }

    /// <summary>
    /// The library folder whose videos are shown, if any. Library folders group videos inside the app;
    /// nothing on disk is moved.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilteredBySource))]
    [NotifyPropertyChangedFor(nameof(SourceName))]
    private FolderViewModel? _selectedLibraryFolder;

    /// <summary>Whether the Library folders organizer tab is open.</summary>
    [ObservableProperty]
    private bool _isLibraryFoldersSectionOpen;

    /// <summary>With a library folder chosen: also show the videos of its subfolders.</summary>
    [ObservableProperty]
    private bool _includeSubfolders = true;

    /// <summary>Watched, unwatched or started videos, as chosen in "Show".</summary>
    [ObservableProperty]
    private WatchStateFilter _watchFilter = WatchStateFilter.Any;

    /// <summary>
    /// Everything the list is filtered by. Channel, playlist and library folder exclude each other; the rest combine with them.
    /// </summary>
    public LibraryFilter CurrentFilter => Filters.ApplyTo(WithShowOnlyParts(new()
    {
        PlaylistId = PlaylistFilter?.Id,
        ChannelId = PlaylistFilter == null ? SelectedChannel?.Id : null,
        LibraryFolderId = SelectedLibraryFolder?.Id,
        IncludeSubfolders = IncludeSubfolders,
        TagId = SelectedTagFilter?.Id,
        CollectionId = SelectedCollection?.Id,
        FavoritesOnly = IsFavoritesFilter,
        LivestreamsOnly = IsLivestreamsFilter,
        ArchivedOnly = IsArchivedFilter,
        Downloaded = IsDownloadedFilter ? true : IsNotDownloadedFilter ? false : null,
        Status = StatusFilter,
        SearchText = string.IsNullOrWhiteSpace(SearchQuery) ? null : SearchQuery,
        SearchIn = SearchIn,
        WatchState = WatchFilter
    }));

    /// <summary>What the last action on videos did, or why it failed; shown above the list until dismissed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionResult))]
    private string? _actionResult;

    [ObservableProperty]
    private bool _isActionError;

    public bool HasActionResult => !string.IsNullOrEmpty(ActionResult);

    /// <summary>The videos being added to a library folder, while the folder picker is open.</summary>
    private IReadOnlyList<int> _videosToFile = [];

    [ObservableProperty]
    private bool _isLibraryFolderPickerOpen;

    /// <summary>The library folder chosen in the picker.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmAddToLibraryFolderCommand))]
    private FolderViewModel? _pickedLibraryFolder;

    /// <summary>"Add 2 videos to:" in the picker.</summary>
    [ObservableProperty]
    private string _libraryFolderPickerTitle = string.Empty;

    private bool _isChangingSource;

    [ObservableProperty]
    private VideoSortBy _selectedSort = VideoSortBy.DateDownloaded;

    [ObservableProperty]
    private bool _sortDescending = true;

    [ObservableProperty]
    private Models.Data.DownloadStatus? _statusFilter = null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVideos))]
    private int _totalCount;

    public bool HasVideos => TotalCount > 0;

    [ObservableProperty]
    private int _loadedCount;

    [ObservableProperty]
    private bool _isLoading;

    // Computed pagination properties
    public bool CanGoFirst => CurrentPage > 1 && !IsLoading;
    public bool CanGoPrevious => CurrentPage > 1 && !IsLoading;
    public bool CanGoNext => CurrentPage < TotalPages && !IsLoading;
    public bool CanGoLast => CurrentPage < TotalPages && !IsLoading;

    [ObservableProperty]
    private Video? _selectedVideo;

    // Sidebar properties
    [ObservableProperty]
    private bool _isSidebarVisible = true;

    [ObservableProperty]
    private string _tagSearchQuery = string.Empty;

    [ObservableProperty]
    private ObservableCollection<TagViewModel> _allTags = new();

    [ObservableProperty]
    private ObservableCollection<TagViewModel> _filteredTags = new();

    [ObservableProperty]
    private FolderTreeViewModel? _folderTreeViewModel;

    /// <summary>FFmpeg format conversion modal for a downloaded Library video.</summary>
    public ConvertVideoDialogViewModel ConvertDialog { get; }

    // Channel sidebar properties
    [ObservableProperty]
    private ObservableCollection<Channel> _channels = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilteredBySource))]
    private Channel? _selectedChannel;

    [ObservableProperty]
    private bool _isFavoritesFilter = false;

    [ObservableProperty]
    private bool _isDownloadedFilter = false;

    /// <summary>"Livestreams" in Show: only upcoming and live streams.</summary>
    [ObservableProperty]
    private bool _isLivestreamsFilter;

    [ObservableProperty]
    private bool _isNotDownloadedFilter = false;

    // View mode property
    [ObservableProperty]
    private ViewMode _currentViewMode = ViewMode.List;

    // Batch selection properties
    [ObservableProperty]
    private bool _isSelectionMode = false;

    [ObservableProperty]
    private ObservableCollection<Video> _selectedVideos = new();

    [ObservableProperty]
    private int _selectedCount;

    [ObservableProperty]
    private bool _isPerformingBatchOperation = false;

    [ObservableProperty]
    private string? _batchOperationStatus;

    [ObservableProperty]
    private double _batchOperationProgress;

    private CancellationTokenSource? _searchCts;
    private readonly IBatchOperationService? _batchOperationService;
    private readonly IVideoStateService _videoStateService;
    private readonly AppSettings? _settings;
    private readonly IHoverPreviewService? _hoverPreviewService;

    /// <summary>Service providing lightweight debounced video hover previews for downloaded local files.</summary>
    public IHoverPreviewService HoverPreviewService =>
        _hoverPreviewService
        ?? App.ServiceProvider?.GetService<IHoverPreviewService>()
        ?? (_fallbackHoverPreviewService ??= new HoverPreviewService(CurrentSettings ?? new AppSettings(), logger: _logger));

    private IHoverPreviewService? _fallbackHoverPreviewService;

    private readonly IMirrorService? _mirrorService;

    /// <summary>True when at least one valid enabled mirror is configured (for "Open via mirror" menu items).</summary>
    public bool HasConfiguredMirror => _mirrorService?.HasConfiguredMirror ?? false;

    public void NotifyMirrorSettingsChanged() => OnPropertyChanged(nameof(HasConfiguredMirror));

    public LibraryViewModel() : this(null, null, null, null)
    {
    }

    public LibraryViewModel(
        IVideoRepository? videoRepository = null,
        IDbContextFactory<MakeItOfflineDbContext>? contextFactory = null,
        IBatchOperationService? batchOperationService = null,
        AppSettings? settings = null,
        IFolderRepository? folderRepository = null,
        IVideoStateService? videoStateService = null,
        ITagRepository? tagRepository = null,
        ICollectionRepository? collectionRepository = null,
        IHoverPreviewService? hoverPreviewService = null,
        IMirrorService? mirrorService = null)
    {
        _logger = LoggerService.ForContext<LibraryViewModel>();
        _contextFactory = contextFactory ?? new SimpleDbContextFactory();
        _videoRepository = videoRepository ?? new VideoRepository(_contextFactory);
        _videoStateService = videoStateService ?? new VideoStateService(_contextFactory);
        _settings = settings;
        _hoverPreviewService = hoverPreviewService;
        _mirrorService = mirrorService
            ?? (settings != null ? new MirrorService(settings, _logger) : App.ServiceProvider?.GetService<IMirrorService>());
        InitializeContinuousScroll();

        // Library folders: the tree in the sidebar, which loads itself
        folderRepository ??= new FolderRepository(_contextFactory);
        _folderRepository = folderRepository;
        _tagRepository = tagRepository ?? new TagRepository(_contextFactory);
        _collectionRepository = collectionRepository ?? new CollectionRepository(_contextFactory);
        FolderTreeViewModel = new FolderTreeViewModel(folderRepository);
        ConvertDialog = new ConvertVideoDialogViewModel(() =>
            App.ServiceProvider?.GetService<IConversionService>()
            ?? new ConversionService(_settings ?? new AppSettings(), _videoRepository, _logger));
        FolderTreeViewModel.SelectedFolderChanged += OnLibraryFolderChosen;
        FolderTreeViewModel.SourceChosen += OnLibraryFolderSourceChosen;
        FolderTreeViewModel.ContentChanged += (_, _) => _ = LoadPageAsync(CurrentPage);
        FolderTreeViewModel.ExportRequested += (_, folder) => _ = ExportLibraryFolderAsync(folder);
        FolderTreeViewModel.ExportSourceRequested += (_, source) => _ = ExportLibraryFolderSourceAsync(source);
        FolderTreeViewModel.DetailsRequested += (_, folder) => _ = ShowLibraryFolderDetailsAsync(folder);
        FolderTreeViewModel.ScheduleRequested += (_, folder) => _ = ScheduleLibraryFolderAsync(folder);
        FolderTreeViewModel.HistoryRequested += (_, folder) => _ = ShowLibraryFolderHistoryAsync(folder);

        // Initialize batch operation service if not provided
        if (batchOperationService == null)
        {
            _batchOperationService = new BatchOperationService(
                _videoRepository,
                _tagRepository,
                _collectionRepository,
                folderRepository,
                _logger);
        }
        else
        {
            _batchOperationService = batchOperationService;
        }

        MarkSelectedSystemView();

        // Subscribe to SelectedVideos collection changes
        SelectedVideos.CollectionChanged += (s, e) =>
        {
            SelectedCount = SelectedVideos.Count;
            UpdateBatchCommandStates();
        };

        Videos.CollectionChanged += (_, _) => NotifyUiRedesignStateChanged();

        InitialLoad = InitializeAsync();
    }

    internal Task InitialLoad { get; }

    private int _busyCount;

    /// <summary>
    /// True while the first load runs, a page loads, or a typed search waits out its pause: what the list shows can
    /// still change. Tests wait for it to turn false instead of sleeping.
    /// </summary>
    internal bool IsBusy => Volatile.Read(ref _busyCount) > 0 || InitialLoad is { IsCompleted: false };

    internal async Task ReloadDatabaseAsync()
    {
        IsRepairSplitTabOpen = false;
        SplitDownloadRepair = null;
        SelectedVideos.Clear();
        SelectedVideo = null;
        ChangeSource(() =>
        {
            PlaylistFilter = null;
            SelectedChannel = null;
            ClearLibraryFolder();
            SelectedTagFilter = null;
            SelectedCollection = null;
        });
        await InitializeAsync();
        if (FolderTreeViewModel != null)
            await FolderTreeViewModel.LoadFoldersCommand.ExecuteAsync(null);
        await RefreshSystemViewCountsAsync();
    }

    private async Task InitializeAsync()
    {
        // Load channels for sidebar
        await LoadChannelsAsync();

        await LoadInitialDataAsync();
        await LoadSavedSearchesAsync();

        // Tags and collections: their sections start closed
        await LoadTagsAsync();
        await LoadCollectionsAsync();
    }

    private async Task LoadChannelsAsync()
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            var channels = await context.Channels
                .AsNoTracking()
                .OrderBy(c => c.Name)
                .ToListAsync();

            var standalonePlaylists = await context.Playlists
                .AsNoTracking()
                .Where(p => p.ChannelId == null)
                .OrderBy(p => p.Name)
                .ToListAsync();

            if (standalonePlaylists.Count > 0)
            {
                var playlistIds = standalonePlaylists.Select(p => p.Id).ToList();
                var counts = await context.PlaylistVideos
                    .AsNoTracking()
                    .Where(pv => playlistIds.Contains(pv.PlaylistId))
                    .GroupBy(pv => pv.PlaylistId)
                    .Select(g => new { PlaylistId = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.PlaylistId, x => x.Count);

                foreach (var playlist in standalonePlaylists)
                {
                    if (counts.TryGetValue(playlist.Id, out var count))
                        playlist.VideoCount = count;
                }
            }

            Channels.Clear();
            foreach (var channel in channels)
            {
                Channels.Add(channel);
            }

            StandalonePlaylists.Clear();
            foreach (var playlist in standalonePlaylists)
            {
                StandalonePlaylists.Add(playlist);
            }

            RebuildAllLibraries();
            _logger.LogInformation("Loaded {ChannelCount} channels and {PlaylistCount} standalone playlists for sidebar",
                Channels.Count, StandalonePlaylists.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading channels");
        }
    }

    partial void OnSelectedChannelChanged(Channel? value)
    {
        if (_isChangingSource)
            return;

        if (value != null)
        {
            // A channel replaces the playlist or library folder shown; "Show" and the search stay
            ChangeSource(() =>
            {
                PlaylistFilter = null;
                ClearLibraryFolder();
            });
        }

        SyncSelectedLibraryEntry();
        _logger.LogInformation("Library channel chosen: {ChannelId} {Name}", value?.Id.ToString() ?? "none", value?.Name ?? "(all)");

        // Refresh the video list when channel selection changes
        _ = LoadPageAsync(1);
    }

    partial void OnPlaylistFilterChanged(Playlist? value)
    {
        SyncSelectedLibraryEntry();
    }

    /// <summary>Changes channel, playlist or library folder without each change reloading.</summary>
    private void ChangeSource(Action change)
    {
        var was = _isChangingSource;
        _isChangingSource = true;
        try
        {
            change();
        }
        finally
        {
            _isChangingSource = was;
            if (!was)
                SyncSelectedLibraryEntry();
        }
    }

    /// <summary>Clears the library folder and collection shown: a channel or playlist replaces them.</summary>
    private void ClearLibraryFolder()
    {
        SelectedLibraryFolder = null;
        SelectedCollection = null;
        if (FolderTreeViewModel != null)
        {
            FolderTreeViewModel.SelectedFolder = null;
            if (!_keepTreeNode && FolderTreeViewModel.SelectedNode is LibraryFolderSourceViewModel)
                FolderTreeViewModel.SelectedNode = null;
        }
    }

    private void OnLibraryFolderChosen(object? sender, FolderViewModel? folder)
    {
        if (_isChangingSource)
            return;

        ChangeSource(() =>
        {
            SelectedLibraryFolder = folder;
            if (folder != null)
            {
                PlaylistFilter = null;
                SelectedChannel = null;
                SelectedCollection = null;
            }
        });

        _logger.LogInformation("Showing library folder {FolderId} {Name}", folder?.Id.ToString() ?? "none", folder?.Name ?? "(none)");
        _ = LoadPageAsync(1);
    }

    partial void OnIncludeSubfoldersChanged(bool value)
    {
        _logger.LogInformation("Library folder subfolders {State}", value ? "included" : "left out");
        if (SelectedLibraryFolder != null)
            _ = LoadPageAsync(1);
    }


    /// <summary>
    /// Sets the channel filter by channel ID. Used when navigating from subscriptions.
    /// </summary>
    public async Task SetChannelFilterAsync(int channelId)
    {
        try
        {
            IsRepairSplitTabOpen = false;
            ClearStatusAndSearch();

            // Make sure channels are loaded
            if (!Channels.Any())
            {
                await LoadChannelsAsync();
            }

            // Find the channel by ID
            var channel = Channels.FirstOrDefault(c => c.Id == channelId);
            if (channel != null)
            {
                SelectedChannel = channel;
                _logger.LogInformation("Channel filter set to {ChannelName} (ID: {ChannelId})", channel.Name, channelId);
            }
            else
            {
                // Channel not in sidebar list - load it from database
                await using var context = await _contextFactory.CreateDbContextAsync();
                channel = await context.Channels.AsNoTracking().FirstOrDefaultAsync(c => c.Id == channelId);
                if (channel != null)
                {
                    Channels.Add(channel);
                    RebuildAllLibraries();
                    SelectedChannel = channel;
                    _logger.LogInformation("Loaded and set channel filter to {ChannelName} (ID: {ChannelId})", channel.Name, channelId);
                }
                else
                {
                    _logger.LogWarning("Channel with ID {ChannelId} not found", channelId);
                }
            }

            // Choosing the channel that was chosen already does not load by itself
            await LoadInitialDataAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting channel filter for ID {ChannelId}", channelId);
        }
    }

    /// <summary>
    /// Sets the playlist filter by playlist ID. Used when navigating from subscriptions.
    /// </summary>
    public async Task SetPlaylistFilterAsync(int playlistId)
    {
        try
        {
            IsRepairSplitTabOpen = false;
            ClearStatusAndSearch();

            await using var context = await _contextFactory.CreateDbContextAsync();
            var playlist = await context.Playlists.AsNoTracking().FirstOrDefaultAsync(p => p.Id == playlistId);
            if (playlist == null)
            {
                _logger.LogWarning("Playlist with ID {PlaylistId} not found", playlistId);
                return;
            }

            ChangeSource(() =>
            {
                SelectedChannel = null;
                PlaylistFilter = playlist;
            });
            _logger.LogInformation("Showing playlist {PlaylistName} (ID: {PlaylistId})", playlist.Name, playlistId);
            await LoadInitialDataAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting playlist filter for ID {PlaylistId}", playlistId);
        }
    }

    /// <summary>
    /// "View videos" shows all of them, whatever was searched for before.
    /// </summary>
    private void ClearStatusAndSearch()
    {
        ChangeSource(() =>
        {
            ClearLibraryFolder();
            Show = LibraryShow.All;
            SelectedTagFilter = null;
        });
        WatchFilter = WatchStateFilter.Any;
        IsFavoritesFilter = false;
        IsArchivedFilter = false;
        IsDownloadedFilter = false;
        IsNotDownloadedFilter = false;
        IsLivestreamsFilter = false;
        StatusFilter = null;
        SearchQuery = string.Empty;
        Filters.Load(new LibraryFilter());
    }

    /// <summary>"All Videos": shows every channel, playlist and library folder again; "Show" and the search stay.</summary>
    [RelayCommand]
    private void ClearChannelFilter()
    {
        IsRepairSplitTabOpen = false;
        ChangeSource(() =>
        {
            PlaylistFilter = null;
            SelectedChannel = null;
            ClearLibraryFolder();
            SelectedTagFilter = null;
        });

        _logger.LogInformation("Library shows all videos");
        _ = LoadInitialDataAsync();
    }

    private async Task LoadInitialDataAsync()
    {
        CurrentPage = 1;
        await LoadPageAsync(1);
    }

    private async Task LoadPageAsync(int page)
    {
        Interlocked.Increment(ref _busyCount);
        try
        {
            await LoadPageCoreAsync(page);
        }
        finally
        {
            Interlocked.Decrement(ref _busyCount);
        }
    }

    private async Task LoadPageCoreAsync(int page)
    {
        var effectivePage = ContinuousScrollMode ? 1 : page;
        if (IsLoading)
        {
            // Load again with the newest filters when the current load is done
            _pendingPage = effectivePage;
            return;
        }

        IsLoading = true;
        ResetContinuousScrollFeed();

        try
        {
            Videos.Clear();
            var skip = (effectivePage - 1) * PageSize;

            var filter = CurrentFilter;
            var sort = SelectedSort;
            var descending = SortDescending;
            var pageSize = PageSize;
            var (count, pageVideos) = await UiThread.QueryAsync("library page", async () => (
                await _videoRepository.CountAsync(filter),
                await _videoRepository.GetPageAsync(filter, sort, descending, skip, pageSize)), IsOnUiThread);
            // A source switch can request another page while this query is still running.
            if (_pendingPage == null)
            {
                TotalCount = count;
                foreach (var video in pageVideos)
                    Videos.Add(video);

                if (SelectedVideo is { } selected)
                    SelectedVideo = pageVideos.FirstOrDefault(video => video.Id == selected.Id);

                CurrentPage = effectivePage;
                TotalPages = Math.Max(1, (int)Math.Ceiling((double)TotalCount / PageSize));
                LoadedCount = Videos.Count;
                RecordInitialChunkState(pageVideos.Count);

                UpdatePaginationCommands();

                _logger.LogInformation("Loaded page {Page}/{TotalPages}, {Count} of {Total} videos (ContinuousScroll={ContinuousScroll}, {Filter})",
                    effectivePage, TotalPages, Videos.Count, TotalCount, ContinuousScrollMode, filter);

                // Marks may have changed: count the system views again
                await RefreshSystemViewCountsAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading page {Page}", effectivePage);
        }
        finally
        {
            IsLoading = false;
            NotifyContinuousScrollStateChanged();
            if (_pendingPage == null)
                NotifyPageLoaded();
        }

        if (_pendingPage is { } pending)
        {
            _pendingPage = null;
            await LoadPageAsync(pending);
        }
    }

    private void UpdatePaginationCommands()
    {
        OnPropertyChanged(nameof(CanGoFirst));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(CanGoLast));
        GoToFirstPageCommand.NotifyCanExecuteChanged();
        GoToPreviousPageCommand.NotifyCanExecuteChanged();
        GoToNextPageCommand.NotifyCanExecuteChanged();
        GoToLastPageCommand.NotifyCanExecuteChanged();
    }

    // Pagination commands
    [RelayCommand(CanExecute = nameof(CanGoFirst))]
    private async Task GoToFirstPageAsync()
    {
        await LoadPageAsync(1);
    }

    [RelayCommand(CanExecute = nameof(CanGoPrevious))]
    private async Task GoToPreviousPageAsync()
    {
        if (CurrentPage > 1)
            await LoadPageAsync(CurrentPage - 1);
    }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task GoToNextPageAsync()
    {
        if (CurrentPage < TotalPages)
            await LoadPageAsync(CurrentPage + 1);
    }

    [RelayCommand(CanExecute = nameof(CanGoLast))]
    private async Task GoToLastPageAsync()
    {
        await LoadPageAsync(TotalPages);
    }

    [RelayCommand]
    private async Task GoToPageAsync(int page)
    {
        if (page >= 1 && page <= TotalPages)
            await LoadPageAsync(page);
    }

    partial void OnPageSizeChanged(int value)
    {
        // Recalculate total pages and reload
        TotalPages = Math.Max(1, (int)Math.Ceiling((double)TotalCount / value));
        if (ContinuousScrollMode)
        {
            _ = LoadPageAsync(1);
            return;
        }

        // Adjust current page if it exceeds new total
        if (CurrentPage > TotalPages)
            CurrentPage = TotalPages;
        _ = LoadPageAsync(CurrentPage);
    }

    partial void OnSortDescendingChanged(bool value)
    {
        if (_isChangingSort)
            return;

        // Reload data with new sort direction
        _ = LoadPageAsync(ContinuousScrollMode ? 1 : CurrentPage);
    }

    partial void OnSelectedSortChanged(VideoSortBy value)
    {
        if (_isChangingSort)
            return;

        _logger.LogInformation("Library sort changed to {SortBy}", value);
        CurrentPage = 1;
        _ = LoadPageAsync(1);
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        Interlocked.Increment(ref _busyCount);
        try
        {
            await DebouncedSearchAsync();
        }
        finally
        {
            Interlocked.Decrement(ref _busyCount);
        }
    }

    private async Task DebouncedSearchAsync()
    {
        // Cancel any ongoing search
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;

        // Debounce: wait a bit before searching
        try
        {
            await Task.Delay(300, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested)
            return;

        // Reset to first page and load
        CurrentPage = 1;
        await LoadPageAsync(1);
    }

    [RelayCommand]
    private async Task ApplyFilterAsync()
    {
        await LoadInitialDataAsync();
    }

    [RelayCommand]
    private async Task ChangeSortAsync(VideoSortBy sortBy)
    {
        // Field and direction change together, so reload once for both
        _isChangingSort = true;
        try
        {
            if (SelectedSort == sortBy)
            {
                // Toggle sort direction if same sort option selected
                SortDescending = !SortDescending;
            }
            else
            {
                SelectedSort = sortBy;
                SortDescending = true; // Default to descending for new sort
            }
        }
        finally
        {
            _isChangingSort = false;
        }

        await LoadInitialDataAsync();
    }

    /// <summary>
    /// Builds the ordered list of downloaded videos for the active Library view (respecting playlist order,
    /// active filters, and sort order) so the built-in player can play continuously or shuffled.
    /// </summary>
    public async Task<(IReadOnlyList<Video> Videos, int StartIndex)> BuildPlaybackQueueAsync(Video? startingVideo = null, int maxItems = 500)
    {
        var baseFilter = CurrentFilter;
        var playableFilter = baseFilter with { Downloaded = true };

        IReadOnlyList<Video> queue;
        try
        {
            queue = await _videoRepository.GetPageAsync(playableFilter, SelectedSort, SortDescending, skip: 0, take: maxItems);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not build full playback queue from repository ({Error}); falling back to current page", ex.Message);
            queue = Videos.Where(v => !string.IsNullOrWhiteSpace(v.FilePath)).ToList();
        }

        if (startingVideo == null)
        {
            _logger.LogInformation("Built playback queue: Count={Count}, Starting=First", queue.Count);
            return (queue, 0);
        }

        var list = queue.ToList();
        var index = list.FindIndex(v => v.Id == startingVideo.Id);
        if (index < 0)
        {
            list.Insert(0, startingVideo);
            index = 0;
        }

        _logger.LogInformation("Built playback queue: Count={Count}, StartIndex={StartIndex}, Starting={Title}",
            list.Count, index, startingVideo.Title);
        return (list, index);
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await LoadChannelsAsync();
        await LoadInitialDataAsync();
        await LoadTagsAsync();
        await LoadCollectionsAsync();
    }

    [RelayCommand]
    private void ScanFiles()
    {
        var fileScannerWindow = new FileScannerView();

        // Subscribe to scan completed event to refresh library
        fileScannerWindow.ScanCompleted += async (sender, args) =>
        {
            _logger.LogInformation("File scan completed from Library view - refreshing...");
            await RefreshAsync();
        };

        fileScannerWindow.Show();
        _logger.LogInformation("Opened file scanner from Library view");
    }

    /// <summary>Shows the Find duplicates window; replaced in tests.</summary>
    internal Func<DuplicatesViewModel, Task>? ShowDuplicatesOverride { get; set; }

    /// <summary>Library → Find duplicates: the same video more than once, by video ID or file contents.</summary>
    [RelayCommand]
    private async Task FindDuplicatesAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick, new { Action = "OpenFindDuplicates" });
        var finder = App.ServiceProvider?.GetService<LibraryDuplicateFinder>()
                     ?? new LibraryDuplicateFinder(_contextFactory, new HashService(_logger), _logger);
        var dialog = new DuplicatesViewModel(finder);
        dialog.LibraryChanged += () => _ = RefreshAsync();
        if (ShowDuplicatesOverride != null)
        {
            await ShowDuplicatesOverride(dialog);
            return;
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            var window = new DuplicatesView(dialog);
            window.Show(owner);
            await dialog.FindCommand.ExecuteAsync(null);
        }
    }

    /// <summary>Shows the Tidy files window; replaced in tests.</summary>
    internal Func<TidyViewModel, Task>? ShowTidyOverride { get; set; }

    /// <summary>Library → Tools → Tidy files (LI24): check the downloaded files, and delete or move the files saved with them.</summary>
    [RelayCommand]
    private async Task TidyFilesAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick, new { Action = "OpenTidyFiles" });
        var settings = CurrentSettings ?? new AppSettings();
        var dialog = new TidyViewModel(App.ServiceProvider?.GetService<LibraryTidyService>()
                                       ?? new LibraryTidyService(_contextFactory, settings));
        dialog.LibraryChanged += () => _ = RefreshAsync();
        dialog.OpenFFmpegSettingsRequested += OpenFFmpegSettings;
        if (ShowTidyOverride != null)
        {
            await ShowTidyOverride(dialog);
            return;
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            new TidyView(dialog).Show(owner);
    }

    /// <summary>Settings → Tools & updates in the main window, where FFmpeg can be installed or located.</summary>
    private void OpenFFmpegSettings()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime
            {
                MainWindow: { DataContext: MainWindowViewModel main } window
            })
        {
            _logger.LogWarning("Tidy files: the main window is not there, so Settings cannot be opened for FFmpeg");
            return;
        }

        _logger.LogInformation("Tidy files: opening Settings → Tools & updates for FFmpeg");
        main.OpenSettingsAt(SettingsSection.Tools);
        window.Activate();
    }

    /// <summary>Inline Repair Split Downloads tab ViewModel (replaces the old popup window).</summary>
    [ObservableProperty]
    private SplitDownloadRepairViewModel? _splitDownloadRepair;

    /// <summary>True while the inline Repair Split Downloads tab is active inside Library.</summary>
    [ObservableProperty]
    private bool _isRepairSplitTabOpen;

    /// <summary>Shows the Repair split downloads tab; replaced in unit tests.</summary>
    internal Func<SplitDownloadRepairViewModel, Task>? ShowRepairSplitOverride { get; set; }

    /// <summary>Library → Repair split downloads: opens the inline Repair Split tab without auto-scanning,
    /// pre-selecting the active channel or playlist folder when a library is selected.</summary>
    [RelayCommand]
    private async Task RepairSplitDownloadsAsync()
    {
        var (folder, label) = await ResolveActiveLibraryRepairFolderAsync();
        await OpenRepairSplitTabForFolderAsync(folder, label);
    }

    /// <summary>Sidebar context menu: open Repair Split pre-targeted to a specific channel or standalone playlist.</summary>
    [RelayCommand]
    private async Task RepairSplitForSidebarItemAsync(LibrarySidebarItem? item)
    {
        if (item == null)
            return;

        var (folder, label) = await ResolveSidebarItemRepairFolderAsync(item);
        await OpenRepairSplitTabForFolderAsync(folder, label);
    }

    private async Task OpenRepairSplitTabForFolderAsync(string? folder, string? sourceLabel)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick,
            new { Action = "OpenRepairSplitDownloads", Folder = folder, Source = sourceLabel });
        if (SplitDownloadRepair == null)
        {
            var settings = _settings ?? App.ServiceProvider?.GetService<AppSettings>() ?? new AppSettings();
            var service = App.ServiceProvider?.GetService<SplitDownloadRepairService>()
                          ?? new SplitDownloadRepairService(_contextFactory, settings, _logger);
            var tabVm = new SplitDownloadRepairViewModel(service, _logger);
            tabVm.LibraryChanged += () => _ = RefreshAsync();
            tabVm.CloseRequested += () => IsRepairSplitTabOpen = false;
            SplitDownloadRepair = tabVm;
        }

        SplitDownloadRepair.ConfigureTargetFolder(folder, sourceLabel);

        if (ShowRepairSplitOverride != null)
        {
            await ShowRepairSplitOverride(SplitDownloadRepair);
            return;
        }

        // Open inline as a tab inside the main window — never auto-scan until the user clicks "Scan Folders"
        IsRepairSplitTabOpen = true;
    }

    internal async Task<(string? Folder, string? SourceLabel)> ResolveActiveLibraryRepairFolderAsync(string? tartubeFolderOverride = null)
    {
        var settings = _settings ?? App.ServiceProvider?.GetService<AppSettings>();
        var appFolder = DownloadService.AppDownloadFolder(settings);
        var tartubeFolder = tartubeFolderOverride ?? Services.Import.TartubeLocator.FindDataDirectory();

        if (SelectedChannel is { } channel)
        {
            var folder = channel.DownloadFolder;
            if (string.IsNullOrWhiteSpace(folder))
            {
                folder = await new VideoRepository(_contextFactory).GetChannelFolderAsync(channel.Id, appFolder, tartubeFolder);
                if (!string.IsNullOrWhiteSpace(folder))
                    channel.DownloadFolder = folder;
            }
            return (folder, channel.Name);
        }

        if (PlaylistFilter is { } playlist)
        {
            var folder = playlist.DownloadFolder;
            if (string.IsNullOrWhiteSpace(folder) && playlist.ChannelId is int channelId)
            {
                folder = await new VideoRepository(_contextFactory).GetChannelFolderAsync(channelId, appFolder, tartubeFolder);
            }
            return (folder, playlist.Name);
        }

        return (null, null);
    }

    private async Task<(string? Folder, string? SourceLabel)> ResolveSidebarItemRepairFolderAsync(LibrarySidebarItem item)
    {
        var settings = _settings ?? App.ServiceProvider?.GetService<AppSettings>();
        var appFolder = DownloadService.AppDownloadFolder(settings);
        var tartubeFolder = Services.Import.TartubeLocator.FindDataDirectory();

        if (item.Channel is { } channel)
        {
            var folder = channel.DownloadFolder;
            if (string.IsNullOrWhiteSpace(folder))
            {
                folder = await new VideoRepository(_contextFactory).GetChannelFolderAsync(channel.Id, appFolder, tartubeFolder);
                if (!string.IsNullOrWhiteSpace(folder))
                    channel.DownloadFolder = folder;
            }
            return (folder, channel.Name);
        }

        if (item.Playlist is { } playlist)
        {
            var folder = playlist.DownloadFolder;
            if (string.IsNullOrWhiteSpace(folder) && playlist.ChannelId is int channelId)
            {
                folder = await new VideoRepository(_contextFactory).GetChannelFolderAsync(channelId, appFolder, tartubeFolder);
            }
            return (folder, playlist.Name);
        }

        return (null, null);
    }

    // Video action commands

    [RelayCommand(CanExecute = nameof(CanExecuteVideoAction))]
    private async Task DeleteVideoAsync(Video? video)
    {
        video ??= SelectedVideo;
        if (video == null)
            return;

        try
        {
            await _videoRepository.DeleteAsync(video.Id);
            Videos.Remove(video);
            _loadedVideoIds.Remove(video.Id);
            _nextChunkOffset = Math.Max(0, _nextChunkOffset - 1);
            TotalCount--;
            LoadedCount = Videos.Count;
            NotifyContinuousScrollStateChanged();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting video: {VideoId}", video.Id);
        }
    }

    private string? GetDownloadFolder()
        => (_settings ?? App.ServiceProvider?.GetService<AppSettings>())?.DownloadFolder;

    [RelayCommand]
    private void OpenVideoFile(Video? video)
    {
        video ??= SelectedVideo;
        var resolvedPath = VideoPlayerService.ResolveVideoFilePath(video?.FilePath, GetDownloadFolder());
        if (resolvedPath == null)
        {
            _logger.LogDebug("OpenVideoFile: No video or file path");
            return;
        }

        // Check if file exists before trying to open it
        if (!System.IO.File.Exists(resolvedPath))
        {
            _logger.LogWarning("Video file not found at: {FilePath} (raw: {RawPath})", resolvedPath, video?.FilePath);
            return;
        }

        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = resolvedPath,
                UseShellExecute = true
            };
            SystemShell.Start(psi);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error opening video file: {FilePath}", resolvedPath);
        }
    }

    [RelayCommand]
    private void OpenVideoFolder(Video? video)
    {
        video ??= SelectedVideo;
        var resolvedPath = VideoPlayerService.ResolveVideoFilePath(video?.FilePath, GetDownloadFolder());
        if (resolvedPath == null)
            return;

        try
        {
            var directory = System.IO.Path.GetDirectoryName(resolvedPath);
            if (directory == null)
                return;

            // Check if directory exists before trying to open it
            if (!System.IO.Directory.Exists(directory))
            {
                _logger.LogWarning("Directory not found at: {Directory}", directory);
                return;
            }

            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = directory,
                UseShellExecute = true
            };
            SystemShell.Start(psi);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error opening folder for video: {VideoId}", video!.Id);
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecuteVideoAction))]
    private async Task ReDownloadVideoAsync(Video? video)
    {
        video ??= SelectedVideo;
        if (video == null)
            return;

        try
        {
            // Update status to queued for re-download
            video.Status = Models.Data.DownloadStatus.Queued;
            video.FilePath = null;
            video.FileSizeBytes = null;
            await _videoRepository.UpdateAsync(video);

            _logger.LogInformation("Video {Title} queued for re-download", video.Title);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error queuing video for re-download: {VideoId}", video.Id);
        }
    }

    [RelayCommand]
    private async Task AddToQueueAsync(Video? video)
    {
        video ??= SelectedVideo;
        if (video == null)
        {
            _logger.LogWarning("AddToQueue called with null video");
            return;
        }

        if (string.IsNullOrEmpty(video.Url))
        {
            _logger.LogWarning("Cannot add video to queue - URL is null or empty: {Title}", video.Title);
            return;
        }

        // An upcoming or live stream would fail or download unfinished: ask whether to record it instead
        if (AskBeforeQueueingLivestream(video))
            return;

        try
        {
            var queueManager = App.ServiceProvider?.GetService<IDownloadQueueManager>();
            if (queueManager != null)
            {
                await queueManager.AddToQueueAsync(video.Url, Models.DownloadPriority.Normal);
                _logger.LogInformation("Video added to queue: {Title}", video.Title);
            }
            else
            {
                _logger.LogError("DownloadQueueManager not available");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding video to queue: {VideoId}", video.Id);
        }
    }

    [RelayCommand]
    private void OpenInBrowser(Video? video)
    {
        video ??= SelectedVideo;
        if (video == null || string.IsNullOrWhiteSpace(video.Url))
            return;

        var targetUrl = _mirrorService?.ResolveBrowserUrl(video.Url) ?? video.Url;
        if (!Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            _logger.LogWarning("Refused to open unsafe or invalid video URL: {Url}", targetUrl);
            return;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            };
            SystemShell.Start(psi);
            _logger.LogInformation("Opened video in browser: {Url} (Original: {OriginalUrl})", uri.AbsoluteUri, video.Url);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error opening video in browser: {VideoId}", video.Id);
        }
    }

    [RelayCommand]
    private void OpenInMirror(Video? video)
    {
        video ??= SelectedVideo;
        if (video == null || string.IsNullOrWhiteSpace(video.Url))
            return;

        var mirrorUrl = _mirrorService?.TryGetMirrorUrl(video.Url);
        if (string.IsNullOrWhiteSpace(mirrorUrl) || !Uri.TryCreate(mirrorUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            _logger.LogWarning("Cannot open video via mirror (no active mirror or non-YouTube URL): {Url}", video.Url);
            return;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            };
            SystemShell.Start(psi);
            _logger.LogInformation("Opened video via mirror: {MirrorUrl} (Original: {OriginalUrl})", uri.AbsoluteUri, video.Url);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error opening video via mirror: {VideoId}", video.Id);
        }
    }

    [RelayCommand]
    private async Task ShowVideoDetailsAsync(Video? video)
    {
        video ??= SelectedVideo;
        if (video == null)
            return;

        try
        {
            var tags = new TagSelectionViewModel(_tagRepository, _videoRepository) { SaveImmediately = true };
            await tags.InitializeForVideoAsync(video.Id);
            var tagsChanged = false;
            tags.TagsChanged += (_, _) => tagsChanged = true;
            var viewModel = new VideoInfoDialogViewModel(video, _mirrorService)
            {
                Tags = tags,
                Properties = new VideoPropertiesService(_contextFactory)
            };
            var dialog = new VideoInfoDialog(viewModel);

            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                await dialog.ShowDialog(desktop.MainWindow!);
            }

            if (tagsChanged || viewModel.Changed)
            {
                await LoadTagsAsync();
                await LoadPageAsync(CurrentPage);
            }

            _logger.LogDebug("Showed details dialog for video: {Title}", video.Title);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error showing video details: {VideoId}", video.Id);
        }
    }

    [RelayCommand]
    private async Task ToggleFavoriteAsync(Video video)
    {
        if (video == null)
            return;

        try
        {
            await _videoRepository.ToggleFavoriteAsync(video.Id);

            var updatedVideo = await _videoRepository.GetByIdAsync(video.Id);
            if (updatedVideo != null)
            {
                // Replace video in collection to trigger UI update (Video doesn't implement INotifyPropertyChanged)
                var index = Videos.IndexOf(video);
                if (index >= 0)
                {
                    Videos[index] = updatedVideo;
                }

                _logger.LogInformation("Toggled favorite for video {Title}: {IsFavorite}",
                    updatedVideo.Title, updatedVideo.IsFavorite);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling favorite for video: {VideoId}", video.Id);
        }
    }

    private bool CanExecuteVideoAction(Video? video) => (video ?? SelectedVideo) != null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRemoveChannelConfirmOpen))]
    private Channel? _channelPendingRemoval;

    public bool IsRemoveChannelConfirmOpen => ChannelPendingRemoval != null;

    /// <summary>Ask before removing a channel from the library unless confirmation prompts are disabled in Settings.</summary>
    [RelayCommand]
    private async Task RequestRemoveChannelAsync(Channel? channel)
    {
        if (channel == null)
            return;

        if (_settings?.ConfirmBeforeRemoveChannel != false)
        {
            ChannelPendingRemoval = channel;
            return;
        }

        _logger.LogInformation("Removing channel from library (confirmation skipped): {ChannelId} {Name}", channel.Id, channel.Name);
        await RemoveChannelCoreAsync(channel);
    }

    /// <summary>
    /// Marks or unmarks a channel as a favourite so new videos from it are automatically marked as favourites.
    /// </summary>
    [RelayCommand]
    private async Task ToggleChannelFavoriteAsync(Channel? channel)
    {
        if (channel == null)
            return;

        var next = !channel.IsFavorite;
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            await context.Channels
                .Where(c => c.Id == channel.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.IsFavorite, next));

            channel.IsFavorite = next;
            _logger.LogInformation("Channel favourite toggled from Library: ChannelId={ChannelId}, Name={Name}, IsFavorite={IsFavorite}",
                channel.Id, channel.Name, next);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to toggle favourite state for channel {ChannelId}", channel.Id);
        }
    }

    [RelayCommand]
    private void CancelRemoveChannel()
    {
        ChannelPendingRemoval = null;
    }

    /// <summary>
    /// Removes the channel and its video entries from the library. Files on disk are kept.
    /// </summary>
    [RelayCommand]
    private async Task ConfirmRemoveChannelAsync()
    {
        var channel = ChannelPendingRemoval;
        ChannelPendingRemoval = null;
        if (channel == null)
            return;

        _logger.LogInformation("Removing channel from library: {ChannelId} {Name}", channel.Id, channel.Name);
        await RemoveChannelCoreAsync(channel);
    }

    private async Task RemoveChannelCoreAsync(Channel channel)
    {
        try
        {
            await new LibraryRemoval(_contextFactory, _logger).RemoveChannelAsync(channel.Id);
            if (SelectedChannel?.Id == channel.Id)
                SelectedChannel = null;
            Channels.Remove(channel);
            RebuildAllLibraries();
            await LoadPageAsync(1);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove channel {ChannelId} from library", channel.Id);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRemovePlaylistConfirmOpen))]
    private Playlist? _playlistPendingRemoval;

    public bool IsRemovePlaylistConfirmOpen => PlaylistPendingRemoval != null;

    /// <summary>Ask before removing a playlist from the library unless confirmation prompts are disabled in Settings.</summary>
    [RelayCommand]
    private async Task RequestRemovePlaylistAsync(Playlist? playlist)
    {
        if (playlist == null)
            return;

        if (_settings?.ConfirmBeforeRemoveChannel != false)
        {
            PlaylistPendingRemoval = playlist;
            return;
        }

        _logger.LogInformation("Removing playlist from library (confirmation skipped): {PlaylistId} {Name}", playlist.Id, playlist.Name);
        await RemovePlaylistCoreAsync(playlist);
    }

    [RelayCommand]
    private void CancelRemovePlaylist() => PlaylistPendingRemoval = null;

    /// <summary>Removes the playlist and its video entries from the library. Files on disk are kept.</summary>
    [RelayCommand]
    private async Task ConfirmRemovePlaylistAsync()
    {
        var playlist = PlaylistPendingRemoval;
        PlaylistPendingRemoval = null;
        if (playlist == null)
            return;

        _logger.LogInformation("Removing playlist from library: {PlaylistId} {Name}", playlist.Id, playlist.Name);
        await RemovePlaylistCoreAsync(playlist);
    }

    private async Task RemovePlaylistCoreAsync(Playlist playlist)
    {
        try
        {
            await new LibraryRemoval(_contextFactory, _logger).RemovePlaylistAsync(playlist.Id);
            if (PlaylistFilter?.Id == playlist.Id)
                PlaylistFilter = null;
            var row = StandalonePlaylists.FirstOrDefault(p => p.Id == playlist.Id);
            if (row != null)
                StandalonePlaylists.Remove(row);
            RebuildAllLibraries();
            await LoadPageAsync(1);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove playlist {PlaylistId} from library", playlist.Id);
        }
    }

    partial void OnSelectedVideoChanged(Video? value)
    {
        // Update command states when selection changes
        DeleteVideoCommand.NotifyCanExecuteChanged();
        OpenVideoFileCommand.NotifyCanExecuteChanged();
        OpenVideoFolderCommand.NotifyCanExecuteChanged();
        ReDownloadVideoCommand.NotifyCanExecuteChanged();
        NotifyUiRedesignStateChanged();
    }

    partial void OnSearchQueryChanged(string value)
    {
        // Trigger search when query changes; a search is ordered by relevance
        UpdateSortForSearch(value);
        UpdateSearchError(value);
        NotifyUiRedesignStateChanged();
        _ = SearchAsync();
    }

    // Sidebar commands and methods
    [RelayCommand]
    private void ToggleSidebar()
    {
        IsSidebarVisible = !IsSidebarVisible;
    }

    partial void OnAllTagsChanged(ObservableCollection<TagViewModel> value)
    {
        FilterTags();
    }

    partial void OnTagSearchQueryChanged(string value)
    {
        if (value == null)
        {
            TagSearchQuery = string.Empty;
            return;
        }
        FilterTags();
    }

    private void FilterTags()
    {
        OnPropertyChanged(nameof(HasMoreTags));
        if (string.IsNullOrWhiteSpace(TagSearchQuery))
        {
            // The most used ones first; all of them on request
            FilteredTags = new ObservableCollection<TagViewModel>(ShowAllTags ? AllTags : AllTags.Take(TopTagCount));
        }
        else
        {
            var query = TagSearchQuery.Trim();
            var filtered = AllTags.Where(t =>
                t.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
            FilteredTags = new ObservableCollection<TagViewModel>(filtered);
        }
    }

    // View mode commands
    [RelayCommand]
    private void ToggleViewMode()
    {
        CurrentViewMode = CurrentViewMode == ViewMode.List ? ViewMode.Gallery : ViewMode.List;
        _logger.LogInformation("View mode toggled to: {ViewMode}", CurrentViewMode);
    }

    // Batch selection commands
    [RelayCommand]
    private void ToggleSelectionMode()
    {
        IsSelectionMode = !IsSelectionMode;
        if (!IsSelectionMode)
        {
            // Clear selection when exiting selection mode
            SelectedVideos.Clear();
        }
        _logger.LogInformation("Selection mode: {IsSelectionMode}", IsSelectionMode);
    }

    [RelayCommand]
    private void SelectAll()
    {
        SelectedVideos.Clear();
        foreach (var video in Videos)
        {
            SelectedVideos.Add(video);
        }
        _logger.LogInformation("Selected all {Count} videos", SelectedVideos.Count);
    }

    [RelayCommand]
    private void ClearSelection()
    {
        SelectedVideos.Clear();
        _logger.LogInformation("Cleared selection");
    }

    [RelayCommand]
    private void ToggleVideoSelection(Video video)
    {
        if (SelectedVideos.Contains(video))
        {
            SelectedVideos.Remove(video);
        }
        else
        {
            SelectedVideos.Add(video);
        }
    }

    // Batch operation commands (Remove: see LibraryViewModel.Remove.cs)
    [RelayCommand(CanExecute = nameof(CanExecuteBatchOperation))]
    private async Task AddToCollectionAsync(int collectionId)
    {
        if (_batchOperationService == null || SelectedVideos.Count == 0)
            return;

        IsPerformingBatchOperation = true;
        BatchOperationStatus = Loc.F("Library.AddingVideosToCollection", SelectedVideos.Count);

        try
        {
            using var progress = new OperationProgress<BatchOperationProgress>(p =>
            {
                BatchOperationProgress = p.PercentageComplete;
                BatchOperationStatus = $"{p.Status} ({p.CompletedItems}/{p.TotalItems})";
            });

            var videoIds = SelectedVideos.Select(v => v.Id).ToList();
            var addedCount = await _batchOperationService.AddToCollectionAsync(videoIds, collectionId, progress);

            _logger.LogInformation("Batch add to collection completed: {AddedCount} videos added", addedCount);
            SelectedVideos.Clear();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding videos to collection");
            BatchOperationStatus = Loc.T("Library.AddToCollectionFailed");
        }
        finally
        {
            IsPerformingBatchOperation = false;
            BatchOperationStatus = null;
            BatchOperationProgress = 0;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecuteBatchOperation))]
    private async Task AddTagsAsync(IEnumerable<int> tagIds)
    {
        if (_batchOperationService == null || SelectedVideos.Count == 0)
            return;

        IsPerformingBatchOperation = true;
        BatchOperationStatus = Loc.F("Library.AddingTagsToVideos", SelectedVideos.Count);

        try
        {
            using var progress = new OperationProgress<BatchOperationProgress>(p =>
            {
                BatchOperationProgress = p.PercentageComplete;
                BatchOperationStatus = $"{p.Status} ({p.CompletedItems}/{p.TotalItems})";
            });

            var videoIds = SelectedVideos.Select(v => v.Id).ToList();
            var taggedCount = await _batchOperationService.AddTagsAsync(videoIds, tagIds, progress);

            _logger.LogInformation("Batch add tags completed: {TaggedCount} videos tagged", taggedCount);
            SelectedVideos.Clear();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding tags to videos");
            BatchOperationStatus = Loc.T("Library.AddTagsFailed");
        }
        finally
        {
            IsPerformingBatchOperation = false;
            BatchOperationStatus = null;
            BatchOperationProgress = 0;
        }
    }

    /// <summary>
    /// Puts the selected videos in a library folder (none for null). Only the library changes: files stay where they are.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExecuteBatchOperation))]
    private async Task MoveToFolderAsync(int? folderId)
    {
        if (SelectedVideos.Count == 0)
            return;

        var name = folderId is { } id ? FolderTreeViewModel?.FindFolder(id)?.Name : null;
        await FileInLibraryFolderAsync(SelectedVideos.Select(v => v.Id).ToList(), folderId, name);
        SelectedVideos.Clear();
    }

    /// <summary>
    /// Opens the library folder picker for one video (from its menu), or for the selected videos (from the toolbar).
    /// </summary>
    [RelayCommand]
    private void RequestAddToLibraryFolder(Video? video)
    {
        var ids = video != null ? [video.Id] : SelectedVideos.Select(v => v.Id).ToList();
        if (ids.Count == 0)
        {
            _logger.LogInformation("Add to library folder: no video chosen");
            return;
        }

        _videosToFile = ids;
        _channelToFile = null;
        PickedLibraryFolder = null;
        LibraryFolderPickerTitle = ids.Count == 1 ? $"Add \"{video?.Title ?? SelectedVideos[0].Title}\" to:" : Loc.F("Library.AddVideosTo", ids.Count);
        IsLibraryFolderPickerOpen = true;
        _logger.LogInformation("Choosing a library folder for {Count} videos", ids.Count);
    }

    [RelayCommand(CanExecute = nameof(CanConfirmAddToLibraryFolder))]
    private async Task ConfirmAddToLibraryFolderAsync()
    {
        var folder = PickedLibraryFolder;
        if (folder == null)
            return;

        IsLibraryFolderPickerOpen = false;
        if (_channelToFile is { } channel)
        {
            _channelToFile = null;
            await FileChannelAsync(channel, folder.Id, folder.Name);
            return;
        }

        var fromSelection = _videosToFile.Count > 1 || SelectedVideos.Any(v => _videosToFile.Contains(v.Id));
        await FileInLibraryFolderAsync(_videosToFile, folder.Id, folder.Name);
        _videosToFile = [];
        if (fromSelection)
            SelectedVideos.Clear();
    }

    private bool CanConfirmAddToLibraryFolder() => PickedLibraryFolder != null;

    [RelayCommand]
    private void CancelAddToLibraryFolder()
    {
        IsLibraryFolderPickerOpen = false;
        _videosToFile = [];
        _channelToFile = null;
        _logger.LogInformation("Add to library folder cancelled");
    }

    /// <summary>Takes a video out of its library folder. The file stays where it is.</summary>
    [RelayCommand]
    private async Task RemoveFromLibraryFolderAsync(Video? video)
    {
        video ??= SelectedVideo;
        if (video == null)
            return;

        await FileInLibraryFolderAsync([video.Id], null, null);
    }

    /// <summary>
    /// Sets the library folder of the videos through the batch service, then shows what happened and recounts the folders.
    /// </summary>
    private async Task FileInLibraryFolderAsync(IReadOnlyList<int> videoIds, int? folderId, string? folderName)
    {
        if (_batchOperationService == null || videoIds.Count == 0)
            return;

        IsPerformingBatchOperation = true;
        BatchOperationStatus = folderId == null
            ? Loc.F("Library.RemovingVideosFromTheirLibrary", videoIds.Count)
            : Loc.F("Library.AddingVideosToLibraryFolder", videoIds.Count, folderName);
        _logger.LogInformation("Library folder of {Count} videos set to {FolderId} {Name}", videoIds.Count, folderId?.ToString() ?? "none", folderName ?? "(none)");

        try
        {
            using var progress = new OperationProgress<BatchOperationProgress>(p =>
            {
                BatchOperationProgress = p.PercentageComplete;
                BatchOperationStatus = $"{p.Status} ({p.CompletedItems}/{p.TotalItems})";
            });

            var count = await _batchOperationService.MoveToFolderAsync(videoIds, folderId, progress);
            var videos = count == 1 ? Loc.T("Library.T1Video") : $"{count} videos";
            ShowResult(folderId == null
                ? Loc.F("Library.RemovedFromTheirLibraryFolder", videos)
                : Loc.F("Library.AddedToLibraryFolderFiles", videos, folderName));
            _logger.LogInformation("Library folder of {Count} of {Total} videos set to {FolderId}", count, videoIds.Count, folderId?.ToString() ?? "none");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting the library folder of {Count} videos to {FolderId}", videoIds.Count, folderId?.ToString() ?? "none");
            ShowResult(Loc.F("Library.CouldNotChangeTheLibrary", ex.Message), isError: true);
        }
        finally
        {
            IsPerformingBatchOperation = false;
            BatchOperationStatus = null;
            BatchOperationProgress = 0;
        }

        if (FolderTreeViewModel != null)
            await FolderTreeViewModel.RefreshCountsAsync();
        await LoadPageAsync(CurrentPage);
    }

    /// <summary>"Show: Archived": only archived (kept) videos.</summary>
    [ObservableProperty]
    private bool _isArchivedFilter;

    /// <summary>Archives (keeps) one video (from its menu) or the selected videos (from the toolbar). Files do not move.</summary>
    [RelayCommand]
    private Task ArchiveAsync(Video? video) => SetArchivedAsync(video, true);

    /// <summary>Unarchives one video (from its menu) or the selected videos (from the toolbar).</summary>
    [RelayCommand]
    private Task UnarchiveAsync(Video? video) => SetArchivedAsync(video, false);

    private async Task SetArchivedAsync(Video? video, bool archived)
    {
        var ids = video != null ? [video.Id] : SelectedVideos.Select(v => v.Id).ToList();
        if (ids.Count == 0)
            return;

        var state = archived ? "archived" : "unarchived";
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = archived ? "Archive" : "Unarchive", Count = ids.Count, FromMenu = video != null });
        try
        {
            var changed = await _videoRepository.SetArchivedAsync(ids, archived);
            if (video == null)
                SelectedVideos.Clear();
            ShowResult(ids.Count == 1 && video != null
                ? archived
                    ? Loc.F("Library.ArchivedItIsKeptAnd", video.Title)
                    : Loc.F("Library.Unarchived2", video.Title)
                : $"{(archived ? "Archived" : Loc.T("Library.Unarchived"))} {ids.Count} videos ({changed} changed). Files did not move.");
            _logger.LogInformation("{State} {Changed} of {Count} videos", state, changed, ids.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting {Count} videos {State}", ids.Count, state);
            ShowResult(Loc.F("Library.CouldNotChangeTheArchive", ex.Message), isError: true);
        }

        await LoadPageAsync(CurrentPage);
    }

    /// <summary>Marks one video (from its menu) or the selected videos (from the toolbar) as watched.</summary>
    [RelayCommand]
    private Task MarkWatchedAsync(Video? video) => SetWatchedAsync(video, true);

    /// <summary>Marks one video (from its menu) or the selected videos (from the toolbar) as not watched.</summary>
    [RelayCommand]
    private Task MarkUnwatchedAsync(Video? video) => SetWatchedAsync(video, false);

    /// <summary>Marks one video (from its menu) or the selected videos (from the toolbar) as downloaded without modifying files.</summary>
    [RelayCommand]
    private Task MarkDownloadedAsync(Video? video) => SetDownloadedAsync(video, true);

    /// <summary>Marks one video (from its menu) or the selected videos (from the toolbar) as not downloaded without modifying files.</summary>
    [RelayCommand]
    private Task MarkNotDownloadedAsync(Video? video) => SetDownloadedAsync(video, false);

    /// <summary>Marks every undownloaded video in a channel as downloaded without modifying files.</summary>
    [RelayCommand]
    private async Task MarkChannelDownloadedAsync(Channel? channel)
    {
        if (channel == null)
            return;

        try
        {
            var changed = await _videoStateService.MarkChannelDownloadedAsync(channel.Id);
            ShowResult(changed == 0
                ? Loc.F("Library.AllVideosInAreAlready", channel.DisplayName)
                : changed == 1
                    ? Loc.F("Library.MarkedOneVideoDownloadedIn", channel.DisplayName)
                    : Loc.F("Library.MarkedVideosDownloadedIn", changed, channel.DisplayName));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error marking channel {ChannelId} videos as downloaded", channel.Id);
            ShowResult(Loc.F("Library.CouldNotMarkChannelVideos", ex.Message), isError: true);
        }

        await LoadPageAsync(CurrentPage);
    }

    /// <summary>Marks every downloaded video in a channel as not downloaded, without touching files.</summary>
    [RelayCommand]
    private Task MarkChannelNotDownloadedAsync(Channel? channel) =>
        channel == null ? Task.CompletedTask : SetAllDownloadedAsync(channel.Id, null, channel.DisplayName, false);

    /// <summary>Marks every video in a playlist as downloaded, without touching files.</summary>
    [RelayCommand]
    private Task MarkPlaylistDownloadedAsync(Playlist? playlist) =>
        playlist == null ? Task.CompletedTask : SetAllDownloadedAsync(null, playlist.Id, playlist.DisplayName, true);

    /// <summary>Marks every downloaded video in a playlist as not downloaded, without touching files.</summary>
    [RelayCommand]
    private Task MarkPlaylistNotDownloadedAsync(Playlist? playlist) =>
        playlist == null ? Task.CompletedTask : SetAllDownloadedAsync(null, playlist.Id, playlist.DisplayName, false);

    private async Task SetAllDownloadedAsync(int? channelId, int? playlistId, string name, bool downloaded)
    {
        try
        {
            var changed = await _videoStateService.SetAllDownloadedAsync(channelId, playlistId, downloaded);
            ShowResult(downloaded
                ? changed == 0 ? Loc.F("Library.AllVideosInAreAlready", name)
                    : changed == 1 ? Loc.F("Library.MarkedOneVideoDownloadedIn", name)
                    : Loc.F("Library.MarkedVideosDownloadedIn", changed, name)
                : changed == 0 ? Loc.F("Library.NoVideosInAreDownloaded", name)
                    : Loc.F("Library.MarkedVideosNotDownloadedIn", changed, name));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error marking the videos of channel {ChannelId} / playlist {PlaylistId} as downloaded={Downloaded}",
                channelId, playlistId, downloaded);
            ShowResult(Loc.F("Library.CouldNotMarkVideos", ex.Message), isError: true);
        }

        await LoadPageAsync(CurrentPage);
    }

    /// <summary>Makes a playlist a favourite, or not: new videos a check finds in it are marked as favourites.</summary>
    [RelayCommand]
    private async Task TogglePlaylistFavoriteAsync(Playlist? playlist)
    {
        if (playlist == null)
            return;
        var next = !playlist.IsFavorite;
        if (await new FavoriteContainers(_contextFactory).SetAsync(FavoriteContainerKind.Playlist, playlist.Id, next))
            playlist.IsFavorite = next;
    }

    private async Task SetDownloadedAsync(Video? video, bool downloaded)
    {
        var ids = video != null ? [video.Id] : SelectedVideos.Select(v => v.Id).ToList();
        if (ids.Count == 0)
            return;

        var state = downloaded ? "downloaded" : "not downloaded";
        try
        {
            var changed = await _videoStateService.SetDownloadedAsync(ids, downloaded);
            if (video == null)
                SelectedVideos.Clear();
            ShowResult(ids.Count == 1 && video != null
                ? Loc.F("Library.MarkedAs", video.Title, state)
                : Loc.F("Library.MarkedVideosAsChanged", ids.Count, state, changed));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error marking {Count} videos as {State}", ids.Count, state);
            ShowResult(Loc.F("Library.CouldNotMarkTheVideos", state, ex.Message), isError: true);
        }

        await LoadPageAsync(CurrentPage);
    }

    private async Task SetWatchedAsync(Video? video, bool watched)
    {
        var ids = video != null ? [video.Id] : SelectedVideos.Select(v => v.Id).ToList();
        if (ids.Count == 0)
            return;

        var state = watched ? "watched" : "unwatched";
        try
        {
            var changed = await _videoStateService.SetWatchedAsync(ids, watched);
            if (video == null)
                SelectedVideos.Clear();
            ShowResult(ids.Count == 1 && video != null
                ? Loc.F("Library.MarkedAs", video.Title, state)
                : Loc.F("Library.MarkedVideosAsChanged", ids.Count, state, changed));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error marking {Count} videos as {State}", ids.Count, state);
            ShowResult(Loc.F("Library.CouldNotMarkTheVideos", state, ex.Message), isError: true);
        }

        await LoadPageAsync(CurrentPage);
    }

    /// <summary>Loads the shown page again, e.g. after the player closed, so that watched marks are current.</summary>
    public Task RefreshCurrentPageAsync() => LoadPageAsync(CurrentPage);

    private void ShowResult(string message, bool isError = false)
    {
        IsActionError = isError;
        ActionResult = message;
        if (isError)
            _logger.LogWarning("Library action failed: {Message}", message);
        else
            _logger.LogInformation("Library action done: {Message}", message);
    }

    [RelayCommand]
    private void DismissActionResult()
    {
        ActionResult = null;
        IsActionError = false;
    }

    /// <summary>Opens the FFmpeg format conversion dialog for a downloaded video.</summary>
    [RelayCommand]
    private void OpenConvertVideo(Video? video)
    {
        ConvertDialog.Open(video);
    }

    [RelayCommand(CanExecute = nameof(CanExecuteBatchOperation))]
    private async Task ExportSelectedAsync(string exportPath)
    {
        if (_batchOperationService == null || SelectedVideos.Count == 0)
            return;

        IsPerformingBatchOperation = true;
        BatchOperationStatus = Loc.F("Library.ExportingVideos", SelectedVideos.Count);

        try
        {
            using var progress = new OperationProgress<BatchOperationProgress>(p =>
            {
                BatchOperationProgress = p.PercentageComplete;
                BatchOperationStatus = $"{p.Status} ({p.CompletedItems}/{p.TotalItems})";
            });

            var videoIds = SelectedVideos.Select(v => v.Id).ToList();
            var exportedCount = await _batchOperationService.ExportMetadataAsync(videoIds, exportPath, progress);

            _logger.LogInformation("Batch export completed: {ExportedCount} videos exported to {ExportPath}", exportedCount, exportPath);
            SelectedVideos.Clear();
            IsActionError = false;
            ActionResult = $"Exported {exportedCount} video{(exportedCount == 1 ? "" : "s")} to {System.IO.Path.GetFileName(exportPath)}.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error exporting videos");
            BatchOperationStatus = Loc.T("Library.ExportFailed2");
            IsActionError = true;
            ActionResult = Loc.F("Library.ExportFailed", ex.Message);
        }
        finally
        {
            IsPerformingBatchOperation = false;
            BatchOperationStatus = null;
            BatchOperationProgress = 0;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecuteBatchOperation))]
    private async Task ReDownloadSelectedAsync()
    {
        if (_batchOperationService == null || SelectedVideos.Count == 0)
            return;

        IsPerformingBatchOperation = true;
        BatchOperationStatus = Loc.F("Library.QueueingVideosForReDownload", SelectedVideos.Count);

        try
        {
            using var progress = new OperationProgress<BatchOperationProgress>(p =>
            {
                BatchOperationProgress = p.PercentageComplete;
                BatchOperationStatus = $"{p.Status} ({p.CompletedItems}/{p.TotalItems})";
            });

            var videoIds = SelectedVideos.Select(v => v.Id).ToList();
            var queuedCount = await _batchOperationService.ReDownloadVideosAsync(videoIds, progress);

            _logger.LogInformation("Batch re-download queued: {QueuedCount} videos queued", queuedCount);
            SelectedVideos.Clear();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error queueing videos for re-download");
            BatchOperationStatus = Loc.T("Library.ReDownloadQueueFailed");
        }
        finally
        {
            IsPerformingBatchOperation = false;
            BatchOperationStatus = null;
            BatchOperationProgress = 0;
        }
    }

    private bool CanExecuteBatchOperation() => SelectedVideos.Count > 0 && !IsPerformingBatchOperation;

    private void UpdateBatchCommandStates()
    {
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        AddToCollectionCommand.NotifyCanExecuteChanged();
        AddTagsCommand.NotifyCanExecuteChanged();
        MoveToFolderCommand.NotifyCanExecuteChanged();
        ExportSelectedCommand.NotifyCanExecuteChanged();
        ReDownloadSelectedCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsSelectionModeChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowFeaturedBanner));
        _logger.LogInformation("Selection mode changed to: {IsSelectionMode}", value);
    }

    partial void OnIsLoadingChanged(bool value)
    {
        UpdatePaginationCommands();
        NotifyContinuousScrollStateChanged();
    }

    partial void OnCurrentPageChanged(int value)
    {
        UpdatePaginationCommands();
    }

    partial void OnTotalPagesChanged(int value)
    {
        UpdatePaginationCommands();
    }
}
