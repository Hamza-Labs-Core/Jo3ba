using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>The "Don't check", "Don't download" and "Always simulate" switches of a channel or playlist row (see <see cref="SubscriptionSwitches"/>).</summary>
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

    [RelayCommand]
    private async Task ToggleChannelAlwaysSimulateAsync(Channel? channel)
    {
        if (channel == null)
            return;

        var on = !channel.AlwaysSimulate;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "SetChannelAlwaysSimulate", ChannelId = channel.Id, ChannelName = channel.Name, AlwaysSimulate = on });
        try
        {
            await _subscriptionService.SetChannelAlwaysSimulateAsync(channel.Id, on);
            foreach (var shown in Channels.Where(row => row.Id == channel.Id).Append(channel))
                shown.AlwaysSimulate = on;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not change Always simulate of channel {ChannelId}", channel.Id);
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.CouldNotChangeSwitches", channel.DisplayName, ex.Message));
        }
    }

    [RelayCommand]
    private async Task TogglePlaylistAlwaysSimulateAsync(Playlist? playlist)
    {
        if (playlist == null)
            return;

        var on = !playlist.AlwaysSimulate;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "SetPlaylistAlwaysSimulate", PlaylistId = playlist.Id, PlaylistName = playlist.Name, AlwaysSimulate = on });
        try
        {
            await _subscriptionService.SetPlaylistAlwaysSimulateAsync(playlist.Id, on);
            foreach (var shown in Playlists.Where(row => row.Id == playlist.Id).Append(playlist))
                shown.AlwaysSimulate = on;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not change Always simulate of playlist {PlaylistId}", playlist.Id);
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.CouldNotChangeSwitches", playlist.DisplayName, ex.Message));
        }
    }
}
