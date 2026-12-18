using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A playlist's Details window and its "Schedule checks…", as a channel has.</summary>
public partial class SubscriptionsViewModel
{
    /// <summary>The Details window of a playlist; the Library shows the same one.</summary>
    public ContainerDetailsViewModel PlaylistDetails { get; } = new();

    [RelayCommand]
    private async Task ShowPlaylistDetailsAsync(Playlist? playlist)
    {
        if (playlist == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ShowPlaylistDetails", PlaylistId = playlist.Id });

        // One details window at a time
        if (IsChannelDetailsOpen)
            CloseChannelDetails();

        await PlaylistDetails.OpenPlaylistAsync(playlist.Id);
    }

    /// <summary>Opens the Schedules tab with a new schedule for this playlist.</summary>
    [RelayCommand]
    private async Task SchedulePlaylistAsync(Playlist? playlist)
    {
        if (playlist == null || Schedules == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "SchedulePlaylist", PlaylistId = playlist.Id });

        SelectedTabIndex = SchedulesTab;
        await Schedules.ShowAddForPlaylistAsync(playlist);
    }

    /// <summary>Opens the Schedules tab with a new schedule for this library folder.</summary>
    public async Task ScheduleFolderAsync(int folderId, string folderName)
    {
        if (Schedules == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ScheduleFolder", FolderId = folderId });

        SelectedTabIndex = SchedulesTab;
        await Schedules.ShowAddForFolderAsync(folderId, folderName);
    }
}
