using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The Library's "Show" choice, its system views in the sidebar (New, Watch later, Bookmarks…) and the
/// new / watch later / bookmark marks on videos.
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>
    /// What "Show" and the system views choose. One source of truth: the combo and the sidebar both set it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMarkAllNotNew))]
    [NotifyPropertyChangedFor(nameof(IsMissingView))]
    private LibraryShow _show = LibraryShow.All;

    [ObservableProperty]
    private bool _isCheckingMissingFiles;

    /// <summary>The system views of the sidebar's Library section, with their counts.</summary>
    public ObservableCollection<SystemViewItem> SystemViews { get; } = new(SystemViewItem.CreateAll());

    /// <summary>The counts of the system views, from one query.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMarkAllNotNew))]
    private SystemViewCounts _systemViewCounts = SystemViewCounts.Empty;

    /// <summary>How many new videos each channel has, for the channel rows of the sidebar.</summary>
    [ObservableProperty]
    private IReadOnlyDictionary<int, int> _newCountsByChannel = new Dictionary<int, int>();

    /// <summary>"Mark all as not new" is offered while the New view shows videos.</summary>
    public bool CanMarkAllNotNew => Show == LibraryShow.New && SystemViewCounts.New > 0;

    /// <summary>True when the Missing system view is active.</summary>
    public bool IsMissingView => Show == LibraryShow.Missing;

    private bool _systemViewsOpen = true;

    /// <summary>Whether the Library section of the sidebar is open. Remembered in the settings.</summary>
    public bool IsSystemViewsSectionOpen
    {
        get => CurrentSettings?.LibrarySystemViewsOpen ?? _systemViewsOpen;
        set
        {
            if (IsSystemViewsSectionOpen == value)
                return;

            _systemViewsOpen = value;
            if (CurrentSettings is { } settings)
            {
                settings.LibrarySystemViewsOpen = value;
                _ = SaveSettingsAsync(settings);
            }

            _logger.LogInformation("Library section of the sidebar {State}", value ? "opened" : "closed");
            OnPropertyChanged();
        }
    }

    private AppSettings? CurrentSettings => _settings ?? App.ServiceProvider?.GetService<AppSettings>();

    /// <summary>The start of the Recent view now, from its days in Settings (LI5).</summary>
    internal DateTime RecentSince() => CurrentSettings is { } settings
        ? LibraryShowFilter.RecentSince(DateTime.UtcNow, settings.RecentViewDays, settings.LastDownloadSessionStartedAt)
        : LibraryShowFilter.RecentSince(DateTime.UtcNow);

    /// <summary>The Recent view's days or its download session changed: its tip, count and videos follow.</summary>
    private void OnRecentRuleChanged()
    {
        var days = CurrentSettings?.RecentViewDays ?? LibraryShowFilter.DefaultRecentDays;
        foreach (var view in SystemViews.Where(v => v.Show == LibraryShow.Recent))
            view.Tip = LibraryShowFilter.RecentTip(days);

        _logger.LogInformation("Recent view: {Days} days (0 = since the latest download session)", days);
        _ = RefreshSystemViewCountsAsync();
        if (Show == LibraryShow.Recent)
            ChooseShow(LibraryShow.Recent);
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
            _logger.LogError(ex, "Could not remember whether the Library section is open");
        }
    }

    partial void OnShowChanged(LibraryShow value)
    {
        ApplyShowFlags(value);
        MarkSelectedSystemView();
        _logger.LogInformation("Library shows {Show}", value);
        if (!_isChangingSource)
            _ = LoadInitialDataAsync();
    }

    /// <summary>
    /// Chooses what "Show" shows, from the combo or a system view. Choosing the same again applies it again, so
    /// filters set another way are cleared.
    /// </summary>
    public void ChooseShow(LibraryShow show)
    {
        if (Show != show)
        {
            Show = show;
            return;
        }

        ApplyShowFlags(show);
        _ = LoadInitialDataAsync();
    }

    /// <summary>Sets the filters that "Show" choices had before the system views, so they stay in step.</summary>
    private void ApplyShowFlags(LibraryShow show)
    {
        var filter = LibraryShowFilter.Apply(new LibraryFilter(), show, DateTime.UtcNow, RecentSince());
        IsFavoritesFilter = filter.FavoritesOnly;
        IsLivestreamsFilter = filter.LivestreamsOnly;
        IsArchivedFilter = filter.ArchivedOnly;
        IsDownloadedFilter = filter.Downloaded == true;
        IsNotDownloadedFilter = filter.Downloaded == false;
        StatusFilter = filter.Status;
        WatchFilter = filter.WatchState;
    }

    /// <summary>The parts of the filter that only the system views have: new, watch later, bookmarks, recent, unsorted.</summary>
    private LibraryFilter WithShowOnlyParts(LibraryFilter filter)
    {
        var shown = LibraryShowFilter.Apply(new LibraryFilter(), Show, DateTime.UtcNow, RecentSince());
        return filter with
        {
            NewOnly = shown.NewOnly,
            WatchLaterOnly = shown.WatchLaterOnly,
            BookmarksOnly = shown.BookmarksOnly,
            RecentSince = shown.RecentSince,
            UnsortedOnly = shown.UnsortedOnly,
            MissingOnly = shown.MissingOnly,
            ClipsOnly = shown.ClipsOnly,
            TemporaryOnly = shown.TemporaryOnly
        };
    }

    private void MarkSelectedSystemView()
    {
        foreach (var view in SystemViews)
            view.IsSelected = view.Show == Show;
    }

    /// <summary>Change the view within the active source, keeping the search and advanced filters.</summary>
    [RelayCommand]
    private void ShowSystemView(LibraryShow show)
    {
        _logger.LogInformation("Library system view chosen: {Show}", show);
        IsRepairSplitTabOpen = false;
        ChooseShow(show);
    }

    private Task? _counting;
    private bool _countAgain;

    /// <summary>
    /// Whether a load runs on the window's thread, so its database queries move to a background thread. Every finished
    /// download counts the views again. Tests set it to check the queries move.
    /// </summary>
    internal Func<bool> IsOnUiThread { get; set; } = () => UiThread.IsCurrent;

    /// <summary>
    /// Counts the system views and the new videos of each channel again. Asked for again while it counts (downloads that
    /// finish together), it counts once more afterwards, not once for each.
    /// </summary>
    public Task RefreshSystemViewCountsAsync()
    {
        if (_counting is { IsCompleted: false } counting)
        {
            _countAgain = true;
            return counting;
        }

        return _counting = CountAsync();

        async Task CountAsync()
        {
            do
            {
                _countAgain = false;
                await CountSystemViewsAsync();
            }
            while (_countAgain);
        }
    }

    private async Task CountSystemViewsAsync()
    {
        try
        {
            var scope = LibraryShowFilter.Apply(CurrentFilter, LibraryShow.All, DateTime.UtcNow);
            var recentSince = RecentSince();
            var counts = await UiThread.QueryAsync("library view counts", () => _videoRepository.GetSystemViewCountsAsync(scope, recentSince),
                IsOnUiThread) ?? SystemViewCounts.Empty;
            // The filter may be another one by now
            if (_countAgain)
                return;
            SystemViewCounts = counts;
            foreach (var view in SystemViews)
                view.Count = counts.For(view.Show) ?? 0;

            NewCountsByChannel = await UiThread.QueryAsync("library new counts by channel", _videoRepository.GetNewCountsByChannelAsync,
                IsOnUiThread) ?? new Dictionary<int, int>();
            _logger.LogDebug("Library system views counted: {Counts}; {Channels} channels with new videos", counts, NewCountsByChannel.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not count the Library system views");
        }
    }

    /// <summary>Counts the system views again whenever a download finishes, so that New and Recent stay right.</summary>
    public void WatchDownloads(IDownloadQueueManager queueManager)
    {
        void Watch(DownloadItem item) => item.PropertyChanged += OnDownloadChanged;

        foreach (var item in queueManager.QueueItems.ToList())
            Watch(item);

        queueManager.QueueItems.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null)
            {
                foreach (var item in e.NewItems.OfType<DownloadItem>())
                    Watch(item);
            }

            if (e.OldItems != null)
            {
                foreach (var item in e.OldItems.OfType<DownloadItem>())
                    item.PropertyChanged -= OnDownloadChanged;
            }
        };
    }

    private void OnDownloadChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DownloadItem.Status) || sender is not DownloadItem { SkipLibrary: false } item ||
            (item.Status != Models.DownloadStatus.Complete && !item.EndedAsCheckedOnly))
            return;

        _logger.LogDebug("Download {Title} finished; counting the Library system views again", item.Title);
        Dispatcher.UIThread.Post(() => _ = RefreshCompletedDownloadAsync(item.Url));
    }

    internal async Task RefreshCompletedDownloadAsync(string url)
    {
        await RefreshSystemViewCountsAsync();
        var previous = Videos.FirstOrDefault(v => v.Url == url);
        ShowFinishedDownload(url);
        // A row that may leave this view, or is in use, changes only with the others
        if (previous == null || !IsShown || IsListInUse() ||
            CurrentFilter.Downloaded == false || CurrentFilter.IsDownloaded == false || CurrentFilter.Status != null || CurrentFilter.MissingOnly)
            return;

        try
        {
            // Its file shows at once; it goes to its place in the order with the next gathered change
            var saved = await UiThread.QueryAsync("finished library video", () => _videoRepository.GetByIdAsync(previous.Id), IsOnUiThread);
            var index = Videos.IndexOf(previous);
            if (index < 0 || saved == null || IsListInUse())
                return;

            saved.IsWatched = previous.IsWatched;
            saved.WatchPercent = previous.WatchPercent;
            var selected = SelectedVideo == previous;
            Videos[index] = saved;
            if (selected)
                SelectedVideo = saved;
            var selectedIndex = SelectedVideos.IndexOf(previous);
            if (selectedIndex >= 0)
                SelectedVideos[selectedIndex] = saved;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not refresh completed library video {Id}", previous.Id);
        }
    }

    /// <summary>Marks one video (from its menu) or the selected videos (from the toolbar) as not new.</summary>
    [RelayCommand]
    private Task MarkNotNewAsync(Video? video) =>
        ChangeMarkAsync(video, "not new", subject => Loc.F("Library.MarkedAsNotNew", subject), ids => _videoStateService.SetNewAsync(ids, false));

    /// <summary>"Mark all as not new": every new video the list shows, on all its pages.</summary>
    [RelayCommand]
    private async Task MarkAllNotNewAsync()
    {
        try
        {
            var cleared = await _videoStateService.ClearNewAsync(CurrentFilter);
            ShowResult(cleared == 1 ? Loc.T("Library.Marked1VideoAsNot") : Loc.F("Library.MarkedVideosAsNotNew", cleared));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error marking all videos of the view as not new");
            ShowResult(Loc.F("Library.CouldNotMarkTheVideos2", ex.Message), isError: true);
        }

        await LoadPageAsync(1);
    }

    /// <summary>Adds one video or the selected videos to watch later. Never queues a download.</summary>
    [RelayCommand]
    private Task AddToWatchLaterAsync(Video? video) =>
        ChangeMarkAsync(video, "watch later", subject => Loc.F("Library.AddedToWatchLater", subject), ids => _videoStateService.SetWatchLaterAsync(ids, true));

    [RelayCommand]
    private Task RemoveFromWatchLaterAsync(Video? video) =>
        ChangeMarkAsync(video, "not watch later", subject => Loc.F("Library.RemovedFromWatchLater", subject), ids => _videoStateService.SetWatchLaterAsync(ids, false));

    [RelayCommand]
    private Task BookmarkAsync(Video? video) =>
        ChangeMarkAsync(video, "bookmarked", subject => Loc.F("Library.Bookmarked2", subject), ids => _videoStateService.SetBookmarkedAsync(ids, true));

    [RelayCommand]
    private Task RemoveBookmarkAsync(Video? video) =>
        ChangeMarkAsync(video, "not bookmarked", subject => Loc.F("Library.RemovedTheBookmarkOf", subject), ids => _videoStateService.SetBookmarkedAsync(ids, false));

    [RelayCommand]
    private Task MarkMissingAsync(Video? video) =>
        ChangeMarkAsync(video, "missing", subject => Loc.F("Library.MarkedAsMissing", subject), ids => _videoStateService.SetMissingAsync(ids, true, Loc.T("Library.MarkedMissing")));

    [RelayCommand]
    private Task ClearMissingAsync(Video? video) =>
        ChangeMarkAsync(video, "not missing", subject => Loc.F("Library.ClearedMissingMarkOn", subject), ids => _videoStateService.SetMissingAsync(ids, false));

    /// <summary>Checks downloaded videos in parallel for missing files on disk and unavailable/removed errors.</summary>
    [RelayCommand]
    private async Task CheckMissingVideosAsync()
    {
        if (IsCheckingMissingFiles)
            return;

        IsCheckingMissingFiles = true;
        try
        {
            var audit = await _videoStateService.ScanMissingVideosAsync();
            var summary = audit.NewlyMarkedCount == 0 && audit.RestoredOnDiskIds.Count == 0
                ? Loc.F("Library.CheckedDownloadedFileSNo", audit.CheckedLocalFiles)
                : Loc.F("Library.CheckedFileSMissingOn", audit.CheckedLocalFiles, audit.MissingOnDiskIds.Count, audit.UnavailableOnlineIds.Count, audit.RestoredOnDiskIds.Count);
            // Files remuxed, converted or renamed after the download: the library now points at them
            if (audit.Relinked.Count > 0)
                summary = Loc.Text($"{summary} {Loc.F("Library.FoundFilesUnderAnotherName", audit.Relinked.Count)}");
            ShowResult(summary);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking for missing videos");
            ShowResult(Loc.F("Library.CouldNotCheckForMissing", ex.Message), isError: true);
        }
        finally
        {
            IsCheckingMissingFiles = false;
        }

        await LoadPageAsync(1);
    }

    /// <summary>Changes a mark on one video or the selected ones, shows what happened, and updates their rows.</summary>
    private async Task ChangeMarkAsync(Video? video, string state, Func<string, string> done, Func<IReadOnlyCollection<int>, Task<int>> change)
    {
        var ids = video != null ? [video.Id] : SelectedVideos.Select(v => v.Id).ToList();
        if (ids.Count == 0)
        {
            _logger.LogInformation("Marking as {State}: no video chosen", state);
            return;
        }

        try
        {
            var changed = await change(ids);
            if (video == null)
                SelectedVideos.Clear();
            ShowResult(video != null
                ? done($"\"{video.Title}\"")
                : Loc.Together(done(ids.Count == 1 ? Loc.T("Library.T1Video") : Loc.F("Library.CountVideos", ids.Count)), Loc.F("Library.NChanged", changed)));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error marking {Count} videos as {State}", ids.Count, state);
            ShowResult(Loc.F("Library.CouldNotMarkTheVideos", state, ex.Message), isError: true);
        }

        await UpdateRowsAsync(ids);
    }
}
