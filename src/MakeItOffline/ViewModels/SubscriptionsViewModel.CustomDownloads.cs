using System;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Custom download… in the menus of channels and playlists, for the ticked ones and for all of them: the main window opens its
/// chooser of custom downloads (Tartube's custom downloads) for them.
/// </summary>
public partial class SubscriptionsViewModel
{
    /// <summary>Raised with what to run a custom download on, and its name for the chooser.</summary>
    public event Action<CustomDownloadTargets, string>? CustomDownloadRequested;

    /// <summary>Custom download… of one channel or playlist.</summary>
    [RelayCommand]
    private void StartCustomDownload(object? row)
    {
        CustomDownloadTargets targets;
        string name;
        if (row is Channel channel)
            (targets, name) = (CustomDownloadTargets.Channel(channel.Id), channel.DisplayName);
        else if (row is Playlist playlist)
            (targets, name) = (CustomDownloadTargets.Playlist(playlist.Id), playlist.DisplayName);
        else
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "CustomDownload", ChannelId = (row as Channel)?.Id, PlaylistId = (row as Playlist)?.Id });
        CustomDownloadRequested?.Invoke(targets, name);
    }

    /// <summary>Custom download… of the ticked channels, playlists and library folders.</summary>
    [RelayCommand]
    private void StartCustomDownloadForSelected()
    {
        var channels = Channels.Where(c => c.IsCheckedForRun).Select(c => c.Id).ToList();
        var playlists = Playlists.Where(p => p.IsCheckedForRun).Select(p => p.Id).ToList();
        var folders = TickedFolderIds();
        var count = channels.Count + playlists.Count + folders.Count;
        LogSelection("CustomDownloadSelected");
        if (count == 0)
        {
            _ = ShowCheckStatusAsync(Loc.T("CustomDownloads.TickSomething"));
            return;
        }

        CustomDownloadRequested?.Invoke(new CustomDownloadTargets(channels, playlists, folders),
            Loc.F("CustomDownloads.TickedTarget", count));
    }

    /// <summary>Custom download all… (Tartube's "Custom download all"): every subscribed channel and playlist.</summary>
    [RelayCommand]
    private void StartCustomDownloadForAll()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "CustomDownloadAll" });
        CustomDownloadRequested?.Invoke(CustomDownloadTargets.All, Loc.T("DownloadRules.AllChannelsAndPlaylists"));
    }
}
