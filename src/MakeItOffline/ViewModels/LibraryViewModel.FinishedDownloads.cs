using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Finished downloads that the open list does not show yet. They are put into it in place: the page, the scroll
/// position, the selection and the Inspector stay. Downloads that finish together are read together, and nothing is
/// read while another page is shown or a menu or button of the list is in use.
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>The longest pause between two readings, however slow they are.</summary>
    private static readonly TimeSpan LongestGatherTime = TimeSpan.FromSeconds(30);

    private bool _isShown = true;
    private bool _missesDownloads;
    private bool _isAddingDownloads;
    private bool _isMergingRows;
    private TimeSpan _pause = TimeSpan.Zero;

    /// <summary>The addresses of finished downloads whose rows still show them as they were.</summary>
    private readonly HashSet<string> _finishedUrls = [];

    /// <summary>Videos that were marked or edited and whose rows still show them as they were.</summary>
    private readonly HashSet<int> _changedIds = [];

    /// <summary>Counts the readings: only the newest one changes the list.</summary>
    private int _mergeVersion;

    /// <summary>Ends the pause before the next reading.</summary>
    private readonly SemaphoreSlim _readNow = new(0, 1);

    /// <summary>The shortest pause in which finished downloads are gathered; tests change it.</summary>
    internal TimeSpan GatherTime { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Whether a menu of the list or gallery is open or the pointer is pressed in it. The view answers.</summary>
    internal Func<bool> IsListInUse { get; set; } = () => false;

    /// <summary>Raised before and after finished downloads are put into the list, so the view can keep its place.</summary>
    public event EventHandler? DownloadsAdding;

    /// <summary>Tells which videos got a new place or left, so that the view keeps its place by another row.</summary>
    public event EventHandler<IReadOnlySet<int>>? DownloadsAdded;

    /// <summary>Whether the Library is the page the window shows. Opening it adds what was downloaded meanwhile.</summary>
    internal bool IsShown
    {
        get => _isShown;
        set
        {
            if (_isShown == value)
                return;

            _isShown = value;
            if (value)
                AddWaitingDownloadsNow();
        }
    }

    /// <summary>The Library was opened, or its menu or button is no longer in use: what waits is added without a pause.</summary>
    internal void AddWaitingDownloadsNow()
    {
        if (!_missesDownloads)
            return;

        if (!_isAddingDownloads)
            _ = AddFinishedDownloadsAsync(TimeSpan.Zero);
        else if (_readNow.CurrentCount == 0)
            _readNow.Release();
    }

    /// <summary>A download finished: the list shows it in its place soon, or when the Library is opened.</summary>
    private void ShowFinishedDownload(string url)
    {
        _missesDownloads = true;
        _finishedUrls.Add(url);
        _ = AddFinishedDownloadsAsync(_pause > GatherTime ? _pause : GatherTime);
    }

    /// <summary>
    /// Shows the videos that checks add, like finished downloads. The checks do not keep a closed Library alive.
    /// </summary>
    internal void WatchChecks()
    {
        var library = new WeakReference<LibraryViewModel>(this);
        ChannelCheckRunner.VideosAdded += OnVideosAdded;

        void OnVideosAdded()
        {
            if (library.TryGetTarget(out var open))
                Dispatcher.UIThread.Post(() => _ = open.ShowFoundVideosAsync());
            else
                ChannelCheckRunner.VideosAdded -= OnVideosAdded;
        }
    }

    /// <summary>A check added videos: the list shows them in their place soon, or when the Library is opened.</summary>
    internal async Task ShowFoundVideosAsync()
    {
        _missesDownloads = true;
        _ = AddFinishedDownloadsAsync(_pause > GatherTime ? _pause : GatherTime);
        await RefreshSystemViewCountsAsync();
    }

    /// <summary>
    /// Shows what marking or editing changed, without loading the list again: the rows of <paramref name="ids"/> (all
    /// rows when not given) show their videos as they are saved now, and videos that no longer belong to the view leave
    /// it. The other rows, the place in the list and the selection stay.
    /// </summary>
    internal async Task UpdateRowsAsync(IEnumerable<int>? ids = null)
    {
        if (IsLoading)
        {
            // The load that runs may have read the rows before the change
            await LoadPageAsync(CurrentPage);
            return;
        }

        _changedIds.UnionWith(ids ?? Videos.Select(v => v.Id));
        _missesDownloads = true;
        if (IsShown)
            await MergePageAsync();
        // The list was in use or changed meanwhile: the rows are updated as soon as that ends
        AddWaitingDownloadsNow();
        await RefreshSystemViewCountsAsync();
    }

    private async Task AddFinishedDownloadsAsync(TimeSpan wait)
    {
        if (_isAddingDownloads)
            return;

        _isAddingDownloads = true;
        try
        {
            while (_missesDownloads && IsShown && !IsListInUse())
            {
                await _readNow.WaitAsync(wait);
                wait = GatherTime;
                // A page that loads, or a typed search that waits, reads everything itself
                if (!_missesDownloads || !IsShown || IsListInUse() || IsBusyLoading)
                    continue;

                var watch = Stopwatch.StartNew();
                await MergePageAsync();
                // In a large library the reading takes at most about a tenth of the time
                var pause = watch.Elapsed * 10;
                _pause = pause > LongestGatherTime ? LongestGatherTime : pause;
                wait = _pause > GatherTime ? _pause : GatherTime;
            }
        }
        finally
        {
            _isAddingDownloads = false;
        }
    }

    /// <summary>Whether something else is about to change the list.</summary>
    private bool IsBusyLoading => _busyCount > 0 || IsLoading || IsLoadingMore;

    /// <summary>Reads the shown page (or the scrolled part) again and changes only the rows that differ.</summary>
    private async Task MergePageAsync()
    {
        _missesDownloads = false;
        var finished = _finishedUrls.ToHashSet();
        var changed = _changedIds.ToHashSet();
        var version = ++_mergeVersion;
        try
        {
            var filter = CurrentFilter;
            var (sort, descending, page, pageSize) = (SelectedSort, SortDescending, CurrentPage, PageSize);
            var (generation, nextChunk, continuous) = (_feedGeneration, _nextChunkOffset, ContinuousScrollMode);
            var (loaded, shownTotal) = (Videos.Count, TotalCount);
            var skip = continuous ? _windowStartOffset : (page - 1) * pageSize;
            var chosenId = SelectedVideo?.Id;
            var (count, videos, chosen) = await UiThread.QueryAsync("finished library downloads", async () =>
            {
                var total = await _videoRepository.CountAsync(filter);
                // Continuous scroll: the rows that were loaded, and room for the added ones
                var take = continuous
                    ? Math.Min(Math.Max(MaxInMemoryVideos, loaded), Math.Max(pageSize, loaded + Math.Max(0, total - shownTotal)))
                    : pageSize;
                var rows = await _videoRepository.GetPageAsync(filter, sort, descending, skip, take);
                // The chosen video stays although its download took it out of this view
                return (total, rows, chosenId is { } id && rows.All(v => v.Id != id) ? await _videoRepository.GetByIdAsync(id) : null);
            }, IsOnUiThread);

            if (version != _mergeVersion || IsBusyLoading || !IsShown || IsListInUse() || chosenId != SelectedVideo?.Id || generation != _feedGeneration || nextChunk != _nextChunkOffset || loaded != Videos.Count)
            {
                // The list changed or was taken in use while it was read
                _missesDownloads = true;
                return;
            }

            if (videos.Count == 0 && page > 1 && !continuous)
            {
                // The videos left are on fewer pages than before
                await LoadPageAsync(Math.Max(1, (int)Math.Ceiling((double)count / pageSize)));
                return;
            }

            DownloadsAdding?.Invoke(this, EventArgs.Empty);
            var moved = MergeRows(videos, chosen, finished, changed);
            _finishedUrls.ExceptWith(finished);
            _changedIds.ExceptWith(changed);
            DownloadsAdded?.Invoke(this, moved);
            TotalCount = count;
            TotalPages = Math.Max(1, (int)Math.Ceiling((double)count / pageSize));
            LoadedCount = Videos.Count;
            UpdatePaginationCommands();
            UpdateSearchStopped(filter.SearchText);
            if (continuous)
            {
                _loadedVideoIds.Clear();
                _loadedVideoIds.UnionWith(Videos.Select(v => v.Id));
                _nextChunkOffset = skip + videos.Count;
                _reachedEndOfFeed = _nextChunkOffset >= count;
            }

            NotifyContinuousScrollStateChanged();
            _logger.LogInformation("Library rows updated in place: {Count} of {Total} videos on page {Page}, Finished={Finished}, Changed={Changed}",
                Videos.Count, count, page, finished.Count, changed.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not update the rows of the open Library");
        }
    }

    /// <summary>
    /// Makes the list show <paramref name="videos"/>, keeping the rows it has already, except those of
    /// <paramref name="finished"/> downloads, which are new and go where the order puts them. The chosen video stays, as
    /// the last row, when it is not among them, so that the Inspector keeps showing it: <paramref name="chosenNow"/> is it
    /// as it is saved now. The rows of <paramref name="changed"/> videos are replaced where they are, or leave when the view no
    /// longer has them, chosen or not. Returns the videos of the finished rows.
    /// </summary>
    private HashSet<int> MergeRows(IReadOnlyList<Video> videos, Video? chosenNow, HashSet<string> finished, HashSet<int> changed)
    {
        var chosen = SelectedVideo;
        var wanted = videos.ToDictionary(v => v.Id);
        var moved = new HashSet<int>();
        _isMergingRows = true;
        try
        {
            using var rowsOnce = _galleryRows?.ChangeOnce();
            for (var i = Videos.Count - 1; i >= 0; i--)
            {
                var row = Videos[i];
                var isFinished = finished.Contains(row.Url);
                if (isFinished)
                    moved.Add(row.Id);
                if (!isFinished && changed.Contains(row.Id))
                {
                    var isChosen = row.Id == chosen?.Id;
                    if (wanted.TryGetValue(row.Id, out var now))
                        Videos[i] = now;
                    else
                        Videos.RemoveAt(i);
                    if (isChosen)
                        chosen = now;
                    continue;
                }

                if (!wanted.ContainsKey(row.Id) && row.Id == chosen?.Id)
                {
                    if (isFinished && chosenNow != null)
                    {
                        chosenNow.IsWatched = row.IsWatched;
                        chosenNow.WatchPercent = row.WatchPercent;
                        Videos[i] = chosen = chosenNow;
                    }
                }
                else if (isFinished || !wanted.ContainsKey(row.Id))
                {
                    Videos.RemoveAt(i);
                }
            }

            var shown = Videos.ToDictionary(v => v.Id);
            for (var i = 0; i < videos.Count; i++)
            {
                if (i < Videos.Count && Videos[i].Id == videos[i].Id)
                    continue;

                if (shown.TryGetValue(videos[i].Id, out var row))
                    Videos.Remove(row);
                Videos.Insert(i, row ?? videos[i]);
            }

            for (var i = 0; i < SelectedVideos.Count; i++)
            {
                if ((finished.Contains(SelectedVideos[i].Url) || changed.Contains(SelectedVideos[i].Id)) && wanted.TryGetValue(SelectedVideos[i].Id, out var saved))
                    SelectedVideos[i] = saved;
            }
        }
        finally
        {
            _isMergingRows = false;
        }

        // The list box clears the choice when its row moves
        if (chosen != null && finished.Contains(chosen.Url) && wanted.TryGetValue(chosen.Id, out var chosenRow))
            chosen = chosenRow;
        if (SelectedVideo != chosen)
            SelectedVideo = chosen;
        NotifyUiRedesignStateChanged();
        return moved;
    }
}
