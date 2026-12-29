using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>Several downloads at once: the ticked ones, or all of one channel or playlist.</summary>
public partial class QueueViewModel
{
    /// <summary>How many downloads are ticked; the bar with their actions shows while it is not 0.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private int _selectedCount;

    public bool HasSelection => SelectedCount > 0;

    /// <summary>Set while many ticks change, so that they are counted once.</summary>
    private bool _isChangingSelection;

    private void CountSelection()
    {
        if (!_isChangingSelection)
            SelectedCount = QueueItems.Count(i => i.IsSelected);
    }

    private void Select(IReadOnlyCollection<DownloadItem> items, bool selected)
    {
        _isChangingSelection = true;
        try
        {
            foreach (var item in items)
                item.IsSelected = selected;
        }
        finally
        {
            _isChangingSelection = false;
        }
        CountSelection();
    }

    [RelayCommand]
    private void SelectAllDownloads()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "SelectAllDownloads", QueueItems.Count });
        Select(QueueItems.ToList(), true);
    }

    [RelayCommand]
    private void ClearSelection()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ClearQueueSelection", SelectedCount });
        Select(QueueItems.ToList(), false);
    }

    [RelayCommand]
    private Task PauseSelectedAsync() => ForSelectedAsync("PauseSelected", i => i.CanPause, _queueManager.PauseDownloadAsync);

    [RelayCommand]
    private Task ResumeSelectedAsync() => ForSelectedAsync("ResumeSelected", i => i.CanResume, _queueManager.ResumeDownloadAsync);

    [RelayCommand]
    private Task RetrySelectedAsync() => ForSelectedAsync("RetrySelected", i => i.CanRetry, _queueManager.RetryDownloadAsync);

    [RelayCommand]
    private Task CancelSelectedAsync() => CancelAllAsync("CancelSelected", Selected());

    [RelayCommand]
    private Task RemoveSelectedAsync() =>
        ForEachAsync("RemoveSelected", WaitingFirst(Selected()), _queueManager.RemoveFromQueueAsync);

    /// <summary>Moves the ticked downloads to the top of the queue, in the order they have.</summary>
    [RelayCommand]
    private Task MoveSelectedToTopAsync() =>
        ForEachAsync("MoveSelectedToTop", Selected().AsEnumerable().Reverse().ToList(), _queueManager.MoveToTopAsync);

    private List<DownloadItem> Selected() => QueueItems.Where(i => i.IsSelected).ToList();

    /// <summary>The waiting ones come first: cancelling a running download starts the next waiting one, which goes too.</summary>
    private static List<DownloadItem> WaitingFirst(IEnumerable<DownloadItem> items) =>
        items.OrderBy(i => i.Status == DownloadStatus.Downloading).ToList();

    private Task ForSelectedAsync(string action, Func<DownloadItem, bool> can, Func<Guid, Task> change) =>
        ForEachAsync(action, Selected().Where(can).ToList(), change);

    private Task CancelAllAsync(string action, IEnumerable<DownloadItem> items) =>
        ForEachAsync(action, WaitingFirst(items.Where(i => i.CanCancel)), _queueManager.CancelDownloadAsync);

    /// <summary>One that goes wrong does not keep the others from their turn.</summary>
    private async Task ForEachAsync(string action, IReadOnlyList<DownloadItem> items, Func<Guid, Task> change)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = action, items.Count });
        foreach (var item in items)
        {
            try
            {
                await change(item.QueueId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "{Action} failed for download {QueueId}", action, item.QueueId);
            }
        }
    }

    /// <summary>The library's videos; tests give their own.</summary>
    internal Func<IVideoRepository> SourceVideos { get; set; } = VideoRepository;

    /// <summary>
    /// The channel and playlists a download's video is of, each with the queue's downloads of it: the library says which
    /// video belongs where, and a download that adds nothing to the library knows its own.
    /// </summary>
    internal async Task<IReadOnlyList<QueueSource>> GetSourcesOfAsync(DownloadItem item)
    {
        try
        {
            var items = QueueItems.ToList();
            var urls = items.Where(i => !i.SkipLibrary).Select(i => i.Url).Append(item.Url).Distinct(StringComparer.Ordinal).ToList();
            var unlisted = items.Append(item).Select(i => i.Unlisted).OfType<UnlistedSource>().ToList();
            var sources = await SourceVideos().GetSourcesOfUrlsAsync(urls, unlisted);

            bool IsOf(DownloadItem download, VideoSource source) => download.Unlisted is { } own
                ? (source.IsChannel ? own.ChannelId : own.PlaylistId) == source.Id
                : !download.SkipLibrary && source.Urls.Contains(download.Url);

            return sources.Where(source => IsOf(item, source))
                .Select(source => new QueueSource(source.Name, items.Where(i => IsOf(i, source)).ToList()))
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not look up the channel and playlists of {Url}", item.Url);
            return [];
        }
    }

    /// <summary>Ticks every download of the channel or playlist, and takes the other ticks away.</summary>
    internal void SelectSource(QueueSource source)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "SelectSource", source.Name, source.Items.Count });
        Select(QueueItems.ToList(), false);
        Select(source.Items, true);
    }

    /// <summary>Cancels what waits, runs or is paused of the channel or playlist.</summary>
    internal Task CancelSourceAsync(QueueSource source) => CancelAllAsync("CancelSource", source.ToCancel);
}

/// <summary>A channel or playlist with its downloads in the queue.</summary>
internal sealed record QueueSource(string Name, IReadOnlyList<DownloadItem> Items)
{
    /// <summary>
    /// Not what is being recorded: a cancelled recording is lost, and only the download's own Cancel should do that.
    /// </summary>
    public List<DownloadItem> ToCancel => Items.Where(i => i.CanCancel && !(i.CanStopRecording && !i.IsWaitingForStream)).ToList();
}
