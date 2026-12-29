using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>What the menu of a library folder starts for it and its subfolders.</summary>
public enum LibraryFolderRun
{
    Check,
    DownloadPending,

    /// <summary>Checks first, then downloads what is pending, also what the check just found.</summary>
    CheckAndDownload
}

/// <summary>What Subscriptions shares with the Library: the Library's actions on its rows, and runs of a library folder.</summary>
public partial class SubscriptionsViewModel
{
    /// <summary>The Library's actions for a channel or playlist row; null until the Library is attached.</summary>
    [ObservableProperty]
    private SubscriptionLibraryActions? _libraryActions;

    /// <summary>
    /// The channels and playlists of a library folder and its subfolders, as one row for <c>DownloadPending</c>, and the
    /// folders, for the videos that are in one by themselves; null for the videos of no channel or playlist at all.
    /// </summary>
    private sealed record FolderRows(string Name, IReadOnlyList<Channel> Channels, IReadOnlyList<Playlist> Playlists, IReadOnlyCollection<int>? FolderIds);

    /// <summary>
    /// Checks every channel and playlist in a library folder and its subfolders, queues what is not downloaded yet in
    /// them, or both (Tartube's Check and Download of a folder).
    /// </summary>
    internal async Task RunLibraryFolderAsync(int folderId, string name, LibraryFolderRun run)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RunLibraryFolder", Run = run, FolderId = folderId });
        if (_folderRepository == null)
        {
            _logger.LogWarning("Library folder {FolderId} not run: library folders are not available", folderId);
            return;
        }

        var folders = LibraryFolderTree.SubtreeIds((await _folderRepository.GetAllAsync()).Select(f => (f.Id, f.ParentFolderId)), folderId);
        var rows = new FolderRows(name,
            Channels.Where(c => c.LibraryFolderId is { } id && folders.Contains(id)).ToList(),
            Playlists.Where(p => p.LibraryFolderId is { } id && folders.Contains(id)).ToList(),
            folders.ToList());
        if (rows.Channels.Count + rows.Playlists.Count == 0 &&
            (run == LibraryFolderRun.Check || (await GetPendingOfFolderAsync(rows)).Count == 0))
        {
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.FolderHasNothingToRun", name), 6000);
            return;
        }

        if (run != LibraryFolderRun.DownloadPending && rows.Channels.Count + rows.Playlists.Count > 0 &&
            !await RunChecksAsync(rows.Channels.ToList(), rows.Playlists.ToList()))
            return;
        if (run != LibraryFolderRun.Check)
            await DownloadPendingAsync(rows);
    }

    /// <summary>
    /// Checks every channel and playlist, then queues all their videos that are not downloaded yet, and those of no
    /// channel or playlist (Tartube's Download all). A check that was stopped queues nothing.
    /// </summary>
    internal async Task DownloadAllAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "DownloadAllSubscriptions" });
        if (await RunChecksAsync(Channels.ToList(), Playlists.ToList()))
            await DownloadPendingAsync(new FolderRows(Loc.T("TrayIconController.DownloadAll"), Channels.ToList(), Playlists.ToList(), null));
    }

    /// <summary>
    /// Checks one channel or playlist, then queues everything in it that is not downloaded yet (Tartube's Download).
    /// A check that was stopped queues nothing.
    /// </summary>
    [RelayCommand]
    private async Task CheckAndDownloadAsync(object? row)
    {
        LogSelection("CheckAndDownload", new { ChannelId = (row as Channel)?.Id, PlaylistId = (row as Playlist)?.Id });
        var (channels, playlists, dontDownload) = row switch
        {
            Channel channel => (new List<Channel> { channel }, new List<Playlist>(), channel.DontDownload),
            Playlist playlist => ([], [playlist], playlist.DontDownload),
            _ => ([], [], false)
        };
        if (channels.Count + playlists.Count == 0)
            return;

        // With "Don't download" on, the second half only says so
        if (dontDownload || await RunChecksAsync(channels, playlists))
            await DownloadPendingAsync(row);
    }

    private CancellationTokenSource _rowChecks = new();

    /// <summary>Ends every check: those started here, scheduled ones and the background check; and the queueing of pending videos.</summary>
    internal void StopChecks()
    {
        CancelCheckAll();
        Interlocked.Exchange(ref _rowChecks, new CancellationTokenSource()).Cancel();
        _pollingService.StopCheck();
        Schedules?.StopChecks();
        _downloadPendingCts?.Cancel();
    }

    /// <summary>The pending videos of a library folder, also those in it by themselves: each once, without those of a channel or playlist with "Don't download" on.</summary>
    private async Task<IReadOnlyList<PendingDownload>> GetPendingOfFolderAsync(FolderRows rows)
    {
        var items = new List<PendingDownload>();
        foreach (var channel in rows.Channels.Where(c => !c.DontDownload))
            items.AddRange(await _subscriptionService.GetPendingDownloadsAsync(channel.Id, null));
        foreach (var playlist in rows.Playlists.Where(p => !p.DontDownload))
            items.AddRange(await _subscriptionService.GetPendingDownloadsAsync(null, playlist.Id));
        // After those of the channels and playlists, which know their profile and route
        items.AddRange(await _subscriptionService.GetPendingOfFoldersAsync(rows.FolderIds) ?? []);
        return items.DistinctBy(i => i.Url, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
