using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>"Auto-delete…" of a channel or playlist row: its own switch and days.</summary>
public partial class SubscriptionsViewModel
{
    /// <summary>Opens the auto-delete dialog of a channel.</summary>
    [RelayCommand]
    private Task AutoDeleteChannelAsync(Channel? channel) =>
        channel == null ? Task.CompletedTask : AutoDeleteItemViewModel.OpenAsync(AutoDeleteItemKind.Channel, channel.Id, channel.Name);

    /// <summary>Opens the auto-delete dialog of a playlist.</summary>
    [RelayCommand]
    private Task AutoDeletePlaylistAsync(Playlist? playlist) =>
        playlist == null ? Task.CompletedTask : AutoDeleteItemViewModel.OpenAsync(AutoDeleteItemKind.Playlist, playlist.Id, playlist.Name);

    /// <summary>Raised after the videos of a channel or playlist were marked here, so the Library shows it.</summary>
    public event EventHandler? VideosMarked;

    /// <summary>Makes a channel a favourite, or not, with the videos it has; new videos a check finds in it are marked too.</summary>
    [RelayCommand]
    private async Task ToggleChannelFavoriteAsync(Channel? channel)
    {
        if (channel == null)
            return;
        var next = !channel.IsFavorite;
        if (!await FavoriteContainers.Default.SetAsync(FavoriteContainerKind.Channel, channel.Id, next))
            return;
        channel.IsFavorite = next;
        VideosMarked?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Makes a playlist a favourite, or not, with the videos it has; new videos a check finds in it are marked too.</summary>
    [RelayCommand]
    private async Task TogglePlaylistFavoriteAsync(Playlist? playlist)
    {
        if (playlist == null)
            return;
        var next = !playlist.IsFavorite;
        if (!await FavoriteContainers.Default.SetAsync(FavoriteContainerKind.Playlist, playlist.Id, next))
            return;
        playlist.IsFavorite = next;
        VideosMarked?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reads the channels and playlists again, so their "Auto-delete on" shows.</summary>
    [RelayCommand]
    public Task ReloadAsync() => LoadSubscriptionsAsync();
}
