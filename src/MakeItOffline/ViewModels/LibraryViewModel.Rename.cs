using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Renaming in the Library: a video (and, if asked, its file and the files that go with it), and the channels and
/// playlists of the sidebar. Rename… in a menu, or F2 on the chosen one.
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
                await RefreshCurrentPageAsync();
                ShowResult(result.FilesRenamed > 0
                    ? result.FilesRenamed == 1
                        ? Loc.F("Rename.RenamedWithOneFile", result.Title)
                        : Loc.F("Rename.RenamedWithFiles", result.Title, result.FilesRenamed)
                    : Loc.F("Rename.RenamedTo", result.Title));
            });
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
                canRenameFile: false,
                async (name, _) =>
                {
                    var shown = await CreateLibraryRename().RenameChannelAsync(channel.Id, name);
                    channel.CustomName = LibraryRename.CustomNameFor(name, channel.Name);
                    await AfterSidebarRenameAsync(shown);
                });
        }
        else if (item?.Playlist is { } playlist)
        {
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
                new { Action = "RenamePlaylist", PlaylistId = playlist.Id, PlaylistName = playlist.DisplayName });
            RenameDialog.Open(Loc.T("Rename.PlaylistHeading"), playlist.DisplayName, playlist.NameOnSiteText, SubscriptionsViewModel.RenameHint,
                canRenameFile: false,
                async (name, _) =>
                {
                    var shown = await CreateLibraryRename().RenamePlaylistAsync(playlist.Id, name);
                    playlist.CustomName = LibraryRename.CustomNameFor(name, playlist.Name);
                    await AfterSidebarRenameAsync(shown);
                });
        }
    }

    /// <summary>F2 in the Libraries list: renames the chosen channel or playlist.</summary>
    [RelayCommand]
    private void RenameSelectedLibraryItem() => RenameLibraryItem(SelectedLibraryEntry);

    private async Task AfterSidebarRenameAsync(string shown)
    {
        await ReloadAfterRenameAsync();
        if (SubscriptionActions?.Subscriptions is { } subscriptions)
            await subscriptions.ReloadAfterRenameAsync();
        ShowResult(Loc.F("Rename.RenamedTo", shown));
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
