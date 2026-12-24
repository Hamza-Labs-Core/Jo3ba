using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Finished downloads that the open list does not show yet. They are put into it in place: the page, the scroll
/// position, the selection and the Inspector stay. Downloads that finish together are read together, and nothing is
/// read while another page is shown.
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>The longest pause between two readings, however slow they are.</summary>
    private static readonly TimeSpan LongestGatherTime = TimeSpan.FromSeconds(30);

    private bool _isShown = true;
    private bool _missesDownloads;
    private bool _isAddingDownloads;
    private TimeSpan _gatherTime = TimeSpan.FromSeconds(1);

    /// <summary>Raised before and after finished downloads are put into the list, so the view can keep its place.</summary>
    public event EventHandler? DownloadsAdding;

    public event EventHandler? DownloadsAdded;

    /// <summary>Whether the Library is the page the window shows. Opening it adds what was downloaded meanwhile.</summary>
    internal bool IsShown
    {
        get => _isShown;
        set
        {
            if (_isShown == value)
                return;

            _isShown = value;
            if (value && _missesDownloads)
                _ = AddFinishedDownloadsAsync(TimeSpan.Zero);
        }
    }

    /// <summary>A finished download is not in the list: it is added soon, or when the Library is opened.</summary>
    private void ShowFinishedDownloads()
    {
        _missesDownloads = true;
        if (IsShown)
            _ = AddFinishedDownloadsAsync(_gatherTime);
    }

    private async Task AddFinishedDownloadsAsync(TimeSpan wait)
    {
        if (_isAddingDownloads)
            return;

        _isAddingDownloads = true;
        try
        {
            while (_missesDownloads && IsShown)
            {
                await Task.Delay(wait);
                wait = _gatherTime;
                // A page that loads, or a typed search that waits, reads everything itself
                if (!_missesDownloads || !IsShown || IsBusyLoading)
                    continue;

                var watch = Stopwatch.StartNew();
                await MergePageAsync();
                // In a large library the reading takes at most about a tenth of the time
                var pause = watch.Elapsed * 10;
                _gatherTime = wait = pause < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1)
                    : pause > LongestGatherTime ? LongestGatherTime : pause;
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
        try
        {
            var filter = CurrentFilter;
            var (sort, descending, page, pageSize) = (SelectedSort, SortDescending, CurrentPage, PageSize);
            var (generation, nextChunk, continuous) = (_feedGeneration, _nextChunkOffset, ContinuousScrollMode);
            var (loaded, shownTotal) = (Videos.Count, TotalCount);
            var skip = continuous ? _windowStartOffset : (page - 1) * pageSize;
            var (count, videos) = await UiThread.QueryAsync("finished library downloads", async () =>
            {
                var total = await _videoRepository.CountAsync(filter);
                // Continuous scroll: the rows that were loaded, and room for the added ones
                var take = continuous
                    ? Math.Min(Math.Max(MaxInMemoryVideos, loaded), Math.Max(pageSize, loaded + Math.Max(0, total - shownTotal)))
                    : pageSize;
                return (total, await _videoRepository.GetPageAsync(filter, sort, descending, skip, take));
            }, IsOnUiThread);

            if (IsBusyLoading || generation != _feedGeneration || nextChunk != _nextChunkOffset || loaded != Videos.Count)
            {
                // The list changed while it was read
                _missesDownloads = true;
                return;
            }

            if (videos.Count == 0 && count > 0 && !continuous)
            {
                // The videos left are on fewer pages than before
                await LoadPageAsync(Math.Max(1, (int)Math.Ceiling((double)count / pageSize)));
                return;
            }

            DownloadsAdding?.Invoke(this, EventArgs.Empty);
            MergeRows(videos);
            DownloadsAdded?.Invoke(this, EventArgs.Empty);
            TotalCount = count;
            TotalPages = Math.Max(1, (int)Math.Ceiling((double)count / pageSize));
            LoadedCount = Videos.Count;
            UpdateSearchStopped(filter.SearchText);
            if (continuous)
            {
                _loadedVideoIds.Clear();
                _loadedVideoIds.UnionWith(Videos.Select(v => v.Id));
                _nextChunkOffset = skip + videos.Count;
                _reachedEndOfFeed = _nextChunkOffset >= count;
            }

            NotifyContinuousScrollStateChanged();
            _logger.LogInformation("Finished downloads added to the open Library: {Count} of {Total} videos on page {Page}",
                Videos.Count, count, page);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not add finished downloads to the open Library");
        }
    }

    /// <summary>
    /// Makes the list show <paramref name="videos"/>, keeping the rows it has already. The chosen video stays, as the
    /// last row, when new ones push it off the page, so that the Inspector keeps showing it.
    /// </summary>
    private void MergeRows(IReadOnlyList<Video> videos)
    {
        var chosen = SelectedVideo;
        var wanted = videos.Select(v => v.Id).ToHashSet();
        for (var i = Videos.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(Videos[i].Id) && Videos[i].Id != chosen?.Id)
                Videos.RemoveAt(i);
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

        // The list box clears the choice when its row moves
        if (SelectedVideo != chosen)
            SelectedVideo = chosen;
    }
}
