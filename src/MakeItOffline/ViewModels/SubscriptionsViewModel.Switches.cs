using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>The "Don't check" and "Don't download" switches of a channel or playlist row (see <see cref="SubscriptionSwitches"/>).</summary>
public partial class SubscriptionsViewModel
{
    [RelayCommand]
    private Task ToggleChannelDontCheckAsync(Channel? channel) =>
        channel == null ? Task.CompletedTask : SetChannelSwitchesAsync(channel, !channel.DontCheck, channel.DontDownload);

    [RelayCommand]
    private Task ToggleChannelDontDownloadAsync(Channel? channel) =>
        channel == null ? Task.CompletedTask : SetChannelSwitchesAsync(channel, channel.DontCheck, !channel.DontDownload);

    [RelayCommand]
    private Task TogglePlaylistDontCheckAsync(Playlist? playlist) =>
        playlist == null ? Task.CompletedTask : SetPlaylistSwitchesAsync(playlist, !playlist.DontCheck, playlist.DontDownload);

    [RelayCommand]
    private Task TogglePlaylistDontDownloadAsync(Playlist? playlist) =>
        playlist == null ? Task.CompletedTask : SetPlaylistSwitchesAsync(playlist, playlist.DontCheck, !playlist.DontDownload);

    private async Task SetChannelSwitchesAsync(Channel channel, bool dontCheck, bool dontDownload)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "SetChannelSwitches", ChannelId = channel.Id, ChannelName = channel.Name, DontCheck = dontCheck, DontDownload = dontDownload });
        try
        {
            await _subscriptionService.SetChannelSwitchesAsync(channel.Id, dontCheck, dontDownload);
            // The details panel may hold another copy of the row: both show the change
            foreach (var shown in Channels.Where(c => c.Id == channel.Id).Append(channel))
            {
                shown.DontCheck = dontCheck;
                shown.DontDownload = dontDownload;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not change the switches of channel {ChannelId}", channel.Id);
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.CouldNotChangeSwitches", channel.DisplayName, ex.Message));
        }
    }

    private async Task SetPlaylistSwitchesAsync(Playlist playlist, bool dontCheck, bool dontDownload)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "SetPlaylistSwitches", PlaylistId = playlist.Id, PlaylistName = playlist.Name, DontCheck = dontCheck, DontDownload = dontDownload });
        try
        {
            await _subscriptionService.SetPlaylistSwitchesAsync(playlist.Id, dontCheck, dontDownload);
            foreach (var shown in Playlists.Where(p => p.Id == playlist.Id).Append(playlist))
            {
                shown.DontCheck = dontCheck;
                shown.DontDownload = dontDownload;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not change the switches of playlist {PlaylistId}", playlist.Id);
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.CouldNotChangeSwitches", playlist.DisplayName, ex.Message));
        }
    }
}
