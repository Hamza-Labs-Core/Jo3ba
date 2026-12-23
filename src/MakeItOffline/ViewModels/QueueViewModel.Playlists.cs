using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// A playlist address typed in Add URL or Add Download: what the chosen download profile takes of the list, as a check
/// of a subscription with that profile does.
/// </summary>
public partial class QueueViewModel
{
    /// <summary>What the chosen profile takes of the playlist, or that nothing of it is left; empty for all of it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlaylistNote))]
    private string _playlistNote = string.Empty;

    public bool HasPlaylistNote => PlaylistNote.Length > 0;

    /// <summary>Finishes when <see cref="PlaylistNote"/> says what the chosen profile takes.</summary>
    internal Task PlaylistNoteShown { get; private set; } = Task.CompletedTask;

    partial void OnSelectedProfileChanged(ProfileChoice? value) => PlaylistNoteShown = ShowPlaylistNoteAsync();

    partial void OnIsPlaylistModeChanged(bool value) => PlaylistNoteShown = ShowPlaylistNoteAsync();

    private async Task ShowPlaylistNoteAsync()
    {
        PlaylistNote = string.Empty;
        if (!IsPlaylistMode || SelectedProfile is not { Id: int } choice)
            return;
        try
        {
            var profile = await PlaylistProfileAsync(choice.Id);
            if (!IsPlaylistMode || SelectedProfile != choice)
                return;
            var range = PlaylistRange.Of(profile);
            var order = PlaylistOrders.Of(profile);
            var parts = new List<string>();
            if (!(range with { MaxNew = null }).IsEmpty)
                parts.Add((range with { MaxNew = null }).Summary());
            if (range.MaxNew is int max)
                parts.Add(Loc.F("Queue.PlaylistAtMostNew", max));
            if (order != PlaylistOrder.Normal)
                parts.Add(PlaylistOrders.Label(order));
            if (parts.Count > 0)
                PlaylistNote = Loc.F("Queue.PlaylistOnlyProfiles", choice.Name, string.Join(", ", parts));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the playlist range of profile {Profile}", choice.Name);
        }
    }

    private async Task<DownloadProfile?> PlaylistProfileAsync(int? profileId) =>
        profileId is int id && _profilesService != null ? await _profilesService.GetProfileByIdAsync(id) : null;

    /// <summary>
    /// The playlist's videos the profile takes: the items of its range in its order, and with "at most N new" the first
    /// N of them that are not downloaded yet.
    /// </summary>
    private async Task<List<PlaylistVideoEntry>> PlaylistVideosAsync(string url, string? route, int? profileId)
    {
        var profile = await PlaylistProfileAsync(profileId);
        var range = PlaylistRange.Of(profile);
        var order = PlaylistOrders.Of(profile);
        if (range.IsEmpty && order == PlaylistOrder.Normal)
            return route == null
                ? await _playlistInfoService!.GetPlaylistVideosAsync(url)
                : await _playlistInfoService!.GetPlaylistVideosAsync(url, route);

        _logger.LogInformation("Playlist {Url}: profile {Profile} takes {Range}, order {Order}", url, profile!.Name, range.Describe(), order);
        var listed = await _playlistInfoService!.GetPlaylistVideosAsync(url, route, range, order);
        if (range.ItemCount() is int count && listed.Count > count)
            listed = listed.Take(count).ToList();
        if (range.MaxNew is null)
            return listed;

        var taken = new List<PlaylistVideoEntry>();
        foreach (var video in listed)
        {
            if (range.ReachedMax(taken.Count))
                break;
            if (!string.IsNullOrEmpty(video.Id) && Videos is { } library && await library.IsDownloadedByVideoIdAsync(video.Id))
                continue;
            taken.Add(video);
        }

        _logger.LogInformation("Playlist {Url}: {Taken} of {Listed} listed videos taken", url, taken.Count, listed.Count);
        return taken;
    }
}
