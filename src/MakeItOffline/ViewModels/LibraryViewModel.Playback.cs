using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// What playing changed: watched marks, resume places and new flags. Only the rows that differ change; the list, the
/// scroll position and the selection stay.
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>
    /// Shows the videos of the open list as they are saved now, after they were played. A video that no longer belongs
    /// to the view, such as a watched one in New, keeps its row until the list is loaded again.
    /// </summary>
    public async Task UpdatePlayedRowsAsync()
    {
        if (IsLoading)
        {
            // The load that runs may have read the rows before the player saved its place
            await RefreshCurrentPageAsync();
            return;
        }

        Interlocked.Increment(ref _busyCount);
        try
        {
            var filter = CurrentFilter;
            var ids = Videos.Select(v => v.Id).ToList();
            var (generation, nextChunk) = (_feedGeneration, _nextChunkOffset);
            var (count, saved) = await UiThread.QueryAsync("played library videos", async () => (
                await _videoRepository.CountAsync(filter),
                (await _videoRepository.GetByIdsAsync(ids)).ToDictionary(v => v.Id)), IsOnUiThread);

            // By ID, so this is right also when the list changed meanwhile
            var changed = ReplaceChangedRows(saved);

            if (generation == _feedGeneration && nextChunk == _nextChunkOffset && !IsLoading && !IsLoadingMore && count < TotalCount)
            {
                // The videos after those that left the view moved up: the next chunk starts that much earlier
                _nextChunkOffset = Math.Max(0, _nextChunkOffset - (TotalCount - count));
                // The rows that stay still count, so the last one is not covered by the text for an empty view
                TotalCount = Math.Max(count, Videos.Count);
                TotalPages = Math.Max(1, (int)Math.Ceiling((double)TotalCount / PageSize));
                NotifyContinuousScrollStateChanged();
                UpdatePaginationCommands();
            }

            _logger.LogInformation("Library rows updated after playback: {Changed} of {Count}", changed, ids.Count);
            await RefreshSystemViewCountsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not update the library rows after playback");
        }
        finally
        {
            Interlocked.Decrement(ref _busyCount);
        }
    }

    private int ReplaceChangedRows(Dictionary<int, Video> saved)
    {
        var rows = Enumerable.Range(0, Videos.Count)
            .Where(i => saved.TryGetValue(Videos[i].Id, out var now) && !ShownState(now).Equals(ShownState(Videos[i])))
            .ToList();
        if (rows.Count == 0)
            return 0;

        var chosen = SelectedVideo;
        DownloadsAdding?.Invoke(this, EventArgs.Empty);
        _isMergingRows = true;
        try
        {
            foreach (var i in rows)
            {
                var old = Videos[i];
                var now = saved[old.Id];
                Videos[i] = now;
                var selected = SelectedVideos.IndexOf(old);
                if (selected >= 0)
                    SelectedVideos[selected] = now;
                if (chosen?.Id == now.Id)
                    chosen = now;
            }
        }
        finally
        {
            _isMergingRows = false;
        }

        // The list box clears the choice when its row is replaced
        if (SelectedVideo != chosen)
            SelectedVideo = chosen;
        NotifyUiRedesignStateChanged();
        DownloadsAdded?.Invoke(this, new HashSet<int>());
        return rows.Count;
    }

    /// <summary>What playing, or downloading to watch, can change in a row.</summary>
    private static object ShownState(Video video) => (
        (video.IsWatched, video.WatchPercent, video.IsNew, video.IsWatchLater, video.DurationSeconds),
        (video.Status, video.FilePath, video.FileSizeBytes, video.IsTemporary, video.FileRemovedAt),
        (video.IsMissing, video.ErrorMessage, video.WarningMessage, video.LiveStatus, video.ThumbnailDisplay));
}
