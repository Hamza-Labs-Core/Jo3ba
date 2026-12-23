using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>"Don't add videos to the library" of a channel or playlist row (see <see cref="UnlistedDownloads"/>).</summary>
public partial class SubscriptionsViewModel
{
    [RelayCommand]
    private async Task ToggleChannelDontAddVideosAsync(Channel? channel)
    {
        if (channel == null)
            return;

        var on = !channel.DontAddVideos;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "SetChannelDontAddVideos", ChannelId = channel.Id, ChannelName = channel.Name, DontAddVideos = on });
        try
        {
            await _subscriptionService.SetChannelDontAddVideosAsync(channel.Id, on);
            foreach (var shown in Channels.Where(row => row.Id == channel.Id).Append(channel))
                shown.DontAddVideos = on;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not change Don't add videos of channel {ChannelId}", channel.Id);
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.CouldNotChangeSwitches", channel.DisplayName, ex.Message));
        }
    }

    [RelayCommand]
    private async Task TogglePlaylistDontAddVideosAsync(Playlist? playlist)
    {
        if (playlist == null)
            return;

        var on = !playlist.DontAddVideos;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "SetPlaylistDontAddVideos", PlaylistId = playlist.Id, PlaylistName = playlist.Name, DontAddVideos = on });
        try
        {
            await _subscriptionService.SetPlaylistDontAddVideosAsync(playlist.Id, on);
            foreach (var shown in Playlists.Where(row => row.Id == playlist.Id).Append(playlist))
                shown.DontAddVideos = on;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not change Don't add videos of playlist {PlaylistId}", playlist.Id);
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.CouldNotChangeSwitches", playlist.DisplayName, ex.Message));
        }
    }

    private static CheckTrigger DownloadTrigger(bool download, bool addsNoVideos) =>
        download && addsNoVideos ? CheckTrigger.UserDownload : CheckTrigger.User;

    /// <summary>
    /// A check of many leaves out what adds no videos to the library, as it does with "Don't check", unless a download
    /// rule can queue its videos.
    /// </summary>
    private async Task LeaveOutUnlistedAsync(FolderSwitches switches, List<Channel> channels, List<Playlist> playlists)
    {
        var left = 0;
        foreach (var channel in channels.Where(switches.AddsNoVideos).ToList())
        {
            if (!await _subscriptionService.RuleDownloadsFromAsync(channel.Id, null))
                left += channels.Remove(channel) ? 1 : 0;
        }

        foreach (var playlist in playlists.Where(switches.AddsNoVideos).ToList())
        {
            if (!await _subscriptionService.RuleDownloadsFromAsync(null, playlist.Id))
                left += playlists.Remove(playlist) ? 1 : 0;
        }

        if (left > 0)
            _logger.LogInformation("Check of subscriptions leaves out {Count} that add no videos to the library", left);
    }

    /// <summary>
    /// "Download all pending" of a channel, playlist or library folder: lists and queues those that add no videos to
    /// the library, as Download Selected does.
    /// </summary>
    /// <returns>Whether there was one.</returns>
    private async Task<bool> DownloadUnlistedAsync(object? row)
    {
        var (channels, playlists) = row switch
        {
            Channel channel => (new List<Channel> { channel }, new List<Playlist>()),
            Playlist playlist => ([], [playlist]),
            FolderRows folder => (folder.Channels.ToList(), folder.Playlists.ToList()),
            _ => ([], [])
        };
        if (channels.Count + playlists.Count == 0)
            return false;

        var switches = await FolderSwitches.LoadAsync(_folderRepository);
        channels.RemoveAll(c => !switches.AddsNoVideos(c));
        playlists.RemoveAll(p => !switches.AddsNoVideos(p));
        if (channels.Count + playlists.Count == 0)
            return false;
        await RunChecksAsync(channels, playlists, download: true);
        return true;
    }
}
