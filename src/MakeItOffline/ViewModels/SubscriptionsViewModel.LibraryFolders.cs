using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Channels and playlists in library folders, from Subscriptions. A library folder groups things inside the app:
/// download folders, Open folder and checks are not affected.
/// </summary>
public partial class SubscriptionsViewModel
{
    private readonly IFolderRepository? _folderRepository;

    /// <summary>The library folder picker; null when library folders are not available (design time, some tests).</summary>
    public LibraryFolderPickerViewModel? LibraryFolders { get; }

    /// <summary>Raised after a channel or playlist was put in a library folder or taken out, so the Library can refresh.</summary>
    public event EventHandler? LibraryFolderChanged;

    /// <summary>Opens the library folder picker for a channel.</summary>
    [RelayCommand]
    private async Task ChooseChannelLibraryFolderAsync(Channel? channel)
    {
        if (channel == null || LibraryFolders == null || _folderRepository == null)
            return;

        await LibraryFolders.OpenAsync(Loc.F("Subscriptions.Channel", channel.Name), channel.LibraryFolderId, async folder =>
        {
            try
            {
                await _folderRepository.SetChannelLibraryFolderAsync(channel.Id, folder?.Id);
                channel.LibraryFolderId = folder?.Id;
                _logger.LogInformation("Channel {ChannelId} {Name} put in library folder {FolderId} from Subscriptions",
                    channel.Id, channel.Name, folder?.Id.ToString() ?? "none");
                await ShowLibraryFolderResultAsync(channel.Name, folder);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error putting channel {ChannelId} in a library folder", channel.Id);
                _ = ShowCheckStatusAsync(Loc.F("Subscriptions.CouldNotChangeTheLibrary", channel.Name, ex.Message), 8000);
            }
        });
    }

    /// <summary>Opens the library folder picker for a playlist.</summary>
    [RelayCommand]
    private async Task ChoosePlaylistLibraryFolderAsync(Playlist? playlist)
    {
        if (playlist == null || LibraryFolders == null || _folderRepository == null)
            return;

        await LibraryFolders.OpenAsync(Loc.F("Subscriptions.Playlist", playlist.Name), playlist.LibraryFolderId, async folder =>
        {
            try
            {
                await _folderRepository.SetPlaylistLibraryFolderAsync(playlist.Id, folder?.Id);
                playlist.LibraryFolderId = folder?.Id;
                _logger.LogInformation("Playlist {PlaylistId} {Name} put in library folder {FolderId} from Subscriptions",
                    playlist.Id, playlist.Name, folder?.Id.ToString() ?? "none");
                await ShowLibraryFolderResultAsync(playlist.Name, folder);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error putting playlist {PlaylistId} in a library folder", playlist.Id);
                _ = ShowCheckStatusAsync(Loc.F("Subscriptions.CouldNotChangeTheLibrary", playlist.Name, ex.Message), 8000);
            }
        });
    }

    private async Task ShowLibraryFolderResultAsync(string name, FolderViewModel? folder)
    {
        LibraryFolderChanged?.Invoke(this, EventArgs.Empty);
        await ShowCheckStatusAsync(folder == null
            ? $"{name} is no longer in a library folder. Files on disk were not moved."
            : $"{name} is in library folder \"{folder.Name}\": the folder shows all of its videos. Files on disk were not moved.", 6000);
    }
}
