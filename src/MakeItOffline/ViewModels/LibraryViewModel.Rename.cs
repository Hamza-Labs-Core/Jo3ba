using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Renaming in the Library: a video (and, if asked, its file and the files that go with it), and the channels and
/// playlists of the sidebar (and, if asked, their folders on disk). Rename… in a menu, or F2 on the chosen one.
/// </summary>
public partial class LibraryViewModel
{
    internal static string VideoRenameHint => Loc.T("Rename.VideoHint");

    /// <summary>The Rename dialog.</summary>
    public RenameDialogViewModel RenameDialog { get; } = new();

    private LibraryRename CreateLibraryRename() => new(_contextFactory, _logger);

    [RelayCommand]
    private void RenameVideo(Video? video)
    {
        if (video == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RenameVideo", VideoId = video.Id, video.Title });
        RenameDialog.Open(Loc.T("Rename.VideoHeading"), video.Title, video.TitleOnSiteText, VideoRenameHint,
            canRenameFile: !string.IsNullOrEmpty(video.FilePath),
            async (title, renameFile) =>
            {
                var result = await CreateLibraryRename().RenameVideoAsync(video.Id, title, renameFile);
                await UpdateRowsAsync([video.Id]);
                ShowResult(result.FilesRenamed > 0
                    ? result.FilesRenamed == 1
                        ? Loc.F("Rename.RenamedWithOneFile", result.Title)
                        : Loc.F("Rename.RenamedWithFiles", result.Title, result.FilesRenamed)
                    : Loc.F("Rename.RenamedTo", result.Title));
            });
    }

    /// <summary>
    /// "Download with name…" and "Download again with name…": asks for the file name, then queues the video with it. A
    /// video that has a file keeps it until the new one is there. The name its file has already changes nothing.
    /// </summary>
    [RelayCommand]
    private void DownloadWithName(Video? video)
    {
        if (video is not { CanDownloadWithName: true })
            return;

        var again = video.IsDownloaded;
        var nameNow = again ? Path.GetFileNameWithoutExtension(video.FilePath) ?? string.Empty : string.Empty;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "DownloadWithName", VideoId = video.Id, video.Title, Again = again });
        RenameDialog.Open(Loc.T(again ? "Library.DownloadAgainWithNameHeading" : "Library.DownloadWithNameHeading"), nameNow, null,
            Loc.T(again ? "Library.DownloadAgainWithNameHint" : "Library.DownloadWithNameHint"), canRenameFile: false,
            async (typed, _) =>
            {
                var name = ChosenFileName.Normalize(typed) ?? throw new RenameRefusedException(Loc.T("Rename.TypeAFileName"));
                if (ChosenFileName.Validate(typed) is { } problem)
                    throw new RenameRefusedException(problem);
                if (name != nameNow)
                    await QueueVideosAsync([video], again, name);
            },
            saveLabel: Loc.T(again ? "Library.DownloadAgain" : "Library.DownloadVideo"));
    }

    /// <summary>F2 in the video list: renames the chosen video.</summary>
    [RelayCommand]
    private void RenameSelectedVideo() => RenameVideo(SelectedVideo);

    [RelayCommand]
    private void RenameLibraryItem(LibrarySidebarItem? item)
    {
        if (item?.Channel is { } channel)
        {
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
                new { Action = "RenameChannel", ChannelId = channel.Id, ChannelName = channel.DisplayName });
            RenameDialog.Open(Loc.T("Rename.ChannelHeading"), channel.DisplayName, channel.NameOnSiteText, SubscriptionsViewModel.RenameHint,
                canRenameFile: true,
                async (name, renameFolder) =>
                {
                    if (renameFolder)
                    {
                        var result = await CreateLibraryRename().RenameChannelAsync(channel.Id, name, FolderRenameRequestNow());
                        channel.CustomName = LibraryRename.CustomNameFor(name, channel.Name);
                        channel.DownloadFolder = result.Folder;
                        await AfterSidebarRenameAsync(SubscriptionsViewModel.RenamedWithFolderText(result));
                        return;
                    }

                    var shown = await CreateLibraryRename().RenameChannelAsync(channel.Id, name);
                    channel.CustomName = LibraryRename.CustomNameFor(name, channel.Name);
                    await AfterSidebarRenameAsync(Loc.F("Rename.RenamedTo", shown));
                },
                Loc.T("Rename.AlsoFolder"), Loc.T("Rename.AlsoFolderHint"));
        }
        else if (item?.Playlist is { } playlist)
        {
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
                new { Action = "RenamePlaylist", PlaylistId = playlist.Id, PlaylistName = playlist.DisplayName });
            RenameDialog.Open(Loc.T("Rename.PlaylistHeading"), playlist.DisplayName, playlist.NameOnSiteText, SubscriptionsViewModel.RenameHint,
                canRenameFile: !string.IsNullOrWhiteSpace(playlist.DownloadFolder),
                async (name, renameFolder) =>
                {
                    if (renameFolder)
                    {
                        var result = await CreateLibraryRename().RenamePlaylistAsync(playlist.Id, name, FolderRenameRequestNow());
                        playlist.CustomName = LibraryRename.CustomNameFor(name, playlist.Name);
                        playlist.DownloadFolder = result.Folder;
                        await AfterSidebarRenameAsync(SubscriptionsViewModel.RenamedWithFolderText(result));
                        return;
                    }

                    var shown = await CreateLibraryRename().RenamePlaylistAsync(playlist.Id, name);
                    playlist.CustomName = LibraryRename.CustomNameFor(name, playlist.Name);
                    await AfterSidebarRenameAsync(Loc.F("Rename.RenamedTo", shown));
                },
                Loc.T("Rename.AlsoFolder"), Loc.T("Rename.AlsoFolderHint"));
        }
    }

    /// <summary>What a folder rename must know now (see <see cref="SubscriptionsViewModel.FolderRenameRequestNow"/>).</summary>
    private FolderRenameRequest FolderRenameRequestNow()
    {
        if (SubscriptionActions?.Subscriptions is { } subscriptions)
            return subscriptions.FolderRenameRequestNow();
        var queue = App.ServiceProvider?.GetService<IDownloadQueueManager>();
        var checkRunning = App.ServiceProvider?.GetService<BackgroundPollingService>()?.IsChecking == true;
        return new FolderRenameRequest(
            DownloadService.AppDownloadFolder(_settings ?? App.ServiceProvider?.GetService<Models.AppSettings>()),
            SubscriptionsViewModel.RunningWorkOf(queue?.QueueItems.ToList() ?? [], checkRunning));
    }

    /// <summary>F2 in the Libraries list: renames the chosen channel or playlist.</summary>
    [RelayCommand]
    private void RenameSelectedLibraryItem() => RenameLibraryItem(SelectedLibraryEntry);

    private async Task AfterSidebarRenameAsync(string message)
    {
        await ReloadAfterRenameAsync();
        if (SubscriptionActions?.Subscriptions is { } subscriptions)
            await subscriptions.ReloadAfterRenameAsync();
        ShowResult(message);
    }

    /// <summary>Shows new names: the sidebar and the page are loaded again.</summary>
    internal async Task ReloadAfterRenameAsync()
    {
        await LoadChannelsAsync();
        await RefreshCurrentPageAsync();
        OnPropertyChanged(nameof(ActiveHeadingTitle));
        OnPropertyChanged(nameof(SourceName));
    }
}
