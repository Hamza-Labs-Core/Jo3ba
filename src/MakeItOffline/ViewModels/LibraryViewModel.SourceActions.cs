using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Actions a channel, playlist, library folder or video has in every menu it appears in: marking all its videos,
/// queueing, a custom download and copying the address.
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>Copies text; replaced in tests so they never touch the clipboard.</summary>
    internal Func<string?, Task<bool>> CopyTextAsync { get; set; } = AppLog.CopyAsync;

    internal event Action<string>? FormatPickerRequested;

    [RelayCommand]
    private void ChooseFormats(Video? video)
    {
        if (Uri.TryCreate(video?.Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            FormatPickerRequested?.Invoke(video!.Url);
        else
            ShowResult(Loc.T("MainWindow.EnterAVideoURLFirst"), isError: true);
    }

    /// <summary>Raised with the videos to run a custom download on, and their name for the chooser.</summary>
    public event Action<CustomDownloadTargets, string>? CustomDownloadRequested;

    /// <summary>"Mark all videos as" of a channel, playlist or library folder in the Library.</summary>
    [RelayCommand]
    private async Task MarkAllAsync(VideoMarkRequest? request)
    {
        if (await MarkAllOfAsync(request) is { } result)
            ShowResult(result.Message, result.IsError);
    }

    /// <summary>The videos the menu of a row acts on, and the row's name; null for a row that holds no videos.</summary>
    private (LibraryFilter Scope, string Name)? VideosOf(object? source, bool onlyFolderVideos = false) =>
        VideoRows.Of(source, CurrentFilter, RecentSince(), onlyFolderVideos);

    /// <summary>Marks all videos of the row, loads the page again, and says what happened; null when there is nothing to mark.</summary>
    internal async Task<(string Message, bool IsError)?> MarkAllOfAsync(VideoMarkRequest? request)
    {
        if (request == null || VideosOf(request.Source, request.OnlyFolderVideos) is not { } target)
            return null;

        var (mark, on, textKey) = request.Choice;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "MarkAll", Mark = mark.ToString(), On = on, target.Scope.ChannelId, target.Scope.PlaylistId, target.Scope.LibraryFolderId });
        (string, bool) result;
        try
        {
            var changed = await _videoStateService.MarkAllAsync(target.Scope, mark, on);
            result = (changed == 0
                ? Loc.F("MarkAll.NothingChanged", target.Name, Loc.T(textKey))
                : Loc.F("MarkAll.Done", target.Name, changed, Loc.T(textKey)), false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not mark all videos: {Mark}={On}", mark, on);
            result = (Loc.F("Library.CouldNotMarkVideos", ex.Message), true);
        }

        await LoadPageAsync(CurrentPage);
        return result;
    }

    /// <summary>The same actions for the rows of Subscriptions.</summary>
    internal SubscriptionLibraryActions ActionsForSubscriptions(SubscriptionsViewModel subscriptions, Action openLibrary) => new(
        history: ShowLibraryItemHistoryAsync,
        repairSplit: async item =>
        {
            openLibrary();
            await RepairSplitForSidebarItemAsync(item);
        },
        renameFiles: RenameFilesForSidebarItemAsync,
        tidy: TidySidebarItemAsync,
        markAll: async request =>
        {
            if (await MarkAllOfAsync(request) is not { } result)
                return;
            await subscriptions.ReloadAsync();
            _ = subscriptions.ShowCheckStatusAsync(result.Message, 6000);
        },
        descriptions: request => RunDescriptionsAsync(request, (message, isError) => _ = subscriptions.ShowCheckStatusAsync(message, 6000)),
        videoCommand: VideoCommand,
        clearDescriptions: ClearDescriptions);

    /// <summary>Check for new videos, or download the pending ones, of everything in a library folder.</summary>
    private async Task RunLibraryFolderAsync(FolderViewModel folder, bool download)
    {
        if (SubscriptionActions is not { } actions)
        {
            _logger.LogWarning("Library folder {FolderId} not run: the Subscriptions screen is not ready", folder.Id);
            return;
        }

        await actions.RunFolderAsync(folder.Id, folder.Name, download);
    }

    /// <summary>The videos a menu (one) or the selection toolbar (the selected ones) means.</summary>
    private List<Video> ChosenVideos(Video? video) => video != null ? [video] : SelectedVideos.ToList();

    /// <summary>Custom download… of one video, or of the selected ones.</summary>
    [RelayCommand]
    private void StartCustomDownload(Video? video)
    {
        var videos = ChosenVideos(video).Where(v => !string.IsNullOrWhiteSpace(v.Url)).ToList();
        if (videos.Count == 0)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "CustomDownloadVideos", Count = videos.Count, FromMenu = video != null });
        CustomDownloadRequested?.Invoke(CustomDownloadTargets.ForVideos(videos),
            video != null ? video.Title : Loc.F("CustomDownloads.VideosTarget", videos.Count));
    }

    /// <summary>Copy URL of a video.</summary>
    [RelayCommand]
    private async Task CopyVideoUrlAsync(Video? video)
    {
        if (video == null || string.IsNullOrWhiteSpace(video.Url))
            return;
        if (await CopyTextAsync(video.Url))
            ShowResult(Loc.F("Subscriptions.CopiedURLFor", video.Title));
    }

    [RelayCommand]
    private Task MarkNewAsync(Video? video) =>
        ChangeMarkAsync(video, "new", subject => Loc.F("Library.MarkedAsNew", subject), ids => _videoStateService.SetNewAsync(ids, true));

    [RelayCommand]
    private Task MarkFavoriteAsync(Video? video) =>
        ChangeMarkAsync(video, "favourite", subject => Loc.F("Library.MarkedAsFavourite", subject), ids => _videoStateService.SetFavoriteAsync(ids, true));

    [RelayCommand]
    private Task RemoveFavoriteAsync(Video? video) =>
        ChangeMarkAsync(video, "not favourite", subject => Loc.F("Library.RemovedFromFavourites", subject), ids => _videoStateService.SetFavoriteAsync(ids, false));

    /// <summary>Download of the selected videos: those not downloaded yet join the queue.</summary>
    [RelayCommand(CanExecute = nameof(CanExecuteBatchOperation))]
    private async Task DownloadSelectedAsync()
    {
        var videos = SelectedVideos.Where(v => !v.IsDownloaded).ToList();
        if (videos.Count == 0)
        {
            ShowResult(Loc.T("Library.SelectedAlreadyDownloaded"));
            return;
        }

        if (await QueueVideosAsync(videos))
            SelectedVideos.Clear();
    }

    /// <summary>
    /// Puts the videos in the download queue. A stream that has not ended is left out, as it would download
    /// unfinished. Says how many were queued; false when the queue is not available.
    /// </summary>
    /// <param name="videos">The videos.</param>
    /// <param name="again">Re-download: each new file replaces the one the video has, once it is there.</param>
    /// <param name="fileName">The name typed for the file; null names it as usual.</param>
    private async Task<bool> QueueVideosAsync(IReadOnlyCollection<Video> videos, bool again = false, string? fileName = null)
    {
        if (WatchQueue() is not { } queue)
        {
            _logger.LogError("Cannot queue {Count} videos: the download queue is not available", videos.Count);
            ShowResult(Loc.T("DownloadAndWatch.NoQueue"), isError: true);
            return false;
        }

        var queued = 0;
        foreach (var video in videos.Where(v => !string.IsNullOrWhiteSpace(v.Url) && !v.IsWaitingLivestream))
        {
            try
            {
                // One at a time: the queue's database work must not overlap
                await queue.RemoveEndedAsync(video.Url);
                if (again || fileName != null)
                    await queue.AddToQueueAsync(video.Url, Models.DownloadPriority.Normal, null, null, null, false, null, new Models.DownloadChoices(FileName: fileName, IsRedownload: again));
                else
                    await queue.AddToQueueAsync(video.Url, Models.DownloadPriority.Normal);
                queued++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not queue video {VideoId}", video.Id);
            }
        }

        _logger.LogInformation("Queued {Queued} of {Count} chosen videos", queued, videos.Count);
        ShowResult(Loc.F("Library.QueuedVideos", queued, videos.Count), isError: queued == 0);
        return true;
    }
}
