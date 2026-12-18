using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Renaming channels and playlists from Subscriptions. The name shown in Jo3ba changes and checks keep the name on the
/// site. With "Also rename its folder on disk" the folder of a channel (or of a playlist with a folder of its own) is
/// renamed to the new name too, as Tartube does (<see cref="LibraryRename"/>).
/// </summary>
public partial class SubscriptionsViewModel
{
    internal static string RenameHint => Loc.T("Rename.SubscriptionHint");

    /// <summary>The Rename dialog.</summary>
    public RenameDialogViewModel RenameDialog { get; } = new();

    /// <summary>Raised after a channel or playlist was renamed, so the Library can show the new name.</summary>
    public event EventHandler? LibraryItemRenamed;

    private LibraryRename CreateLibraryRename() => new(
        App.ServiceProvider?.GetService<IDbContextFactory<MakeItOfflineDbContext>>() ?? new SimpleDbContextFactory(),
        _logger);

    [RelayCommand]
    private void RenameChannel(Channel? channel)
    {
        if (channel == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RenameChannel", ChannelId = channel.Id, ChannelName = channel.DisplayName });
        RenameDialog.Open(Loc.T("Rename.ChannelHeading"), channel.DisplayName, channel.NameOnSiteText, RenameHint, canRenameFile: true,
            async (name, renameFolder) =>
            {
                var rename = CreateLibraryRename();
                if (renameFolder)
                {
                    var result = await rename.RenameChannelAsync(channel.Id, name, FolderRenameRequestNow());
                    channel.CustomName = LibraryRename.CustomNameFor(name, channel.Name);
                    channel.DownloadFolder = result.Folder;
                    await AfterRenameAsync(RenamedWithFolderText(result));
                    return;
                }

                var shown = await rename.RenameChannelAsync(channel.Id, name);
                channel.CustomName = LibraryRename.CustomNameFor(name, channel.Name);
                await AfterRenameAsync(Loc.F("Rename.RenamedToShort", shown));
            },
            Loc.T("Rename.AlsoFolder"), Loc.T("Rename.AlsoFolderHint"));
    }

    [RelayCommand]
    private void RenamePlaylist(Playlist? playlist)
    {
        if (playlist == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RenamePlaylist", PlaylistId = playlist.Id, PlaylistName = playlist.DisplayName });
        RenameDialog.Open(Loc.T("Rename.PlaylistHeading"), playlist.DisplayName, playlist.NameOnSiteText, RenameHint,
            canRenameFile: !string.IsNullOrWhiteSpace(playlist.DownloadFolder),
            async (name, renameFolder) =>
            {
                var rename = CreateLibraryRename();
                if (renameFolder)
                {
                    var result = await rename.RenamePlaylistAsync(playlist.Id, name, FolderRenameRequestNow());
                    playlist.CustomName = LibraryRename.CustomNameFor(name, playlist.Name);
                    playlist.DownloadFolder = result.Folder;
                    await AfterRenameAsync(RenamedWithFolderText(result));
                    return;
                }

                var shown = await rename.RenamePlaylistAsync(playlist.Id, name);
                playlist.CustomName = LibraryRename.CustomNameFor(name, playlist.Name);
                await AfterRenameAsync(Loc.F("Rename.RenamedToShort", shown));
            },
            Loc.T("Rename.AlsoFolder"), Loc.T("Rename.AlsoFolderHint"));
    }

    /// <summary>"Renamed to …, with its folder on disk (…)".</summary>
    internal static string RenamedWithFolderText(ContainerRenameResult result) =>
        Loc.F("Rename.RenamedWithFolder", result.Name, Path.GetFileName(result.Folder));

    /// <summary>
    /// What the folder rename must know now: the app's download folder, and what runs that could write in the folder
    /// (a check here or in the background, the queue's downloads that run, wait or are paused).
    /// </summary>
    internal FolderRenameRequest FolderRenameRequestNow()
    {
        var settings = _settings ?? App.ServiceProvider?.GetService<Models.AppSettings>();
        var polling = App.ServiceProvider?.GetService<BackgroundPollingService>();
        var checkRunning = IsCheckingSubscriptions || IsCheckingInProgress || IsCheckingChannel || IsCheckingPlaylist
                           || polling?.IsChecking == true;
        var queue = _queue ?? App.ServiceProvider?.GetService<IDownloadQueueManager>();
        return new FolderRenameRequest(DownloadService.AppDownloadFolder(settings),
            RunningWorkOf(queue?.QueueItems.ToList() ?? [], checkRunning));
    }

    /// <summary>The downloads that could still write somewhere: those that run, wait or are paused.</summary>
    internal static RunningWork RunningWorkOf(IEnumerable<Models.DownloadItem> queue, bool checkRunning) =>
        new(checkRunning, queue
            .Where(d => d.Status is Models.DownloadStatus.Queued or Models.DownloadStatus.Downloading or Models.DownloadStatus.Paused)
            .Select(d => new RunningDownload(d.Url, d.FilePath, d.SaveFolder))
            .ToList());

    private async Task AfterRenameAsync(string message)
    {
        await LoadSubscriptionsAsync();
        LibraryItemRenamed?.Invoke(this, EventArgs.Empty);
        _ = ShowCheckStatusAsync(message);
    }

    /// <summary>Reloads the rows after something was renamed in the Library.</summary>
    internal Task ReloadAfterRenameAsync() => LoadSubscriptionsAsync();
}
