using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A playlist of the channel shown in the Library, with how many videos it has.</summary>
public sealed record ChannelPlaylistItem(Playlist Playlist, int Count, bool IsShown) : ShownRecord
{
    public string Name => Playlist.DisplayName;
}

/// <summary>The playlists of a channel, listed on the channel's page.</summary>
public partial class LibraryViewModel
{
    /// <summary>The playlists of the channel shown, also while one of them is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChannelPlaylists))]
    private IReadOnlyList<ChannelPlaylistItem> _channelPlaylists = [];

    public bool HasChannelPlaylists => ChannelPlaylists.Count > 0;

    private int? PlaylistsOfChannelId => PlaylistFilter == null ? SelectedChannel?.Id : PlaylistFilter.ChannelId;

    internal async Task LoadChannelPlaylistsAsync()
    {
        var shown = PlaylistFilter?.Id;
        if (PlaylistsOfChannelId is not { } channelId)
        {
            ChannelPlaylists = [];
            return;
        }

        try
        {
            var found = await Services.UiThread.QueryAsync("channel playlists", async () =>
            {
                await using var context = await _contextFactory.CreateDbContextAsync();
                return await context.Playlists.AsNoTracking()
                    .Where(p => p.ChannelId == channelId)
                    .Select(p => new { Playlist = p, Count = context.PlaylistVideos.Count(v => v.PlaylistId == p.Id) })
                    .ToListAsync();
            }, IsOnUiThread);

            // Another channel or playlist was chosen meanwhile, which loads its own
            if (PlaylistsOfChannelId != channelId || PlaylistFilter?.Id != shown)
                return;
            ChannelPlaylists = found
                .Select(p => new ChannelPlaylistItem(p.Playlist, p.Count, p.Playlist.Id == shown))
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _logger.LogDebug("Channel {ChannelId} has {Count} playlists", channelId, found.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load the playlists of channel {ChannelId}", channelId);
        }
    }

    /// <summary>Shows the videos of a playlist of the channel; the one shown goes back to the whole channel.</summary>
    [RelayCommand]
    private void ShowChannelPlaylist(ChannelPlaylistItem? item)
    {
        if (item == null)
            return;
        if (!item.IsShown)
            SelectSidebarPlaylist(item.Playlist);
        else if (Channels.FirstOrDefault(c => c.Id == item.Playlist.ChannelId) is { } channel)
            SelectedChannel = channel;
    }
}
