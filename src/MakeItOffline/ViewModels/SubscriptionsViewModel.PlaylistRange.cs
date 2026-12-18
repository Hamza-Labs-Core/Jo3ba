using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The "Playlist range…" dialog of a channel or playlist: which items of its list a check reads, and how many new
/// videos one check takes (<see cref="PlaylistRange"/>). Empty fields follow its download profile.
/// </summary>
public partial class SubscriptionsViewModel
{
    /// <summary>The channel or playlist whose playlist range is being edited; the dialog is open while set.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditPlaylistRangeOpen), nameof(EditingPlaylistRangeName))]
    private object? _editingPlaylistRangeOf;

    /// <summary>The first item a check reads; empty starts at the first (newest) one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditPlaylistRangeProblem))]
    private int? _editRangeStart;

    /// <summary>The last item a check reads; empty reads the usual number.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditPlaylistRangeProblem))]
    private int? _editRangeEnd;

    /// <summary>At most this many new videos per check; empty takes all.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditPlaylistRangeProblem))]
    private int? _editRangeMaxNew;

    /// <summary>An item list such as "1,3,5-7", read instead of from one item to another; empty reads from-to.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditPlaylistRangeProblem))]
    private string? _editRangeItems;

    /// <summary>An error from saving.</summary>
    [ObservableProperty]
    private string _editPlaylistRangeError = string.Empty;

    /// <summary>What the profile's range is, shown while the fields are empty, or empty when it has none.</summary>
    [ObservableProperty]
    private string _editPlaylistRangeProfileNote = string.Empty;

    public bool IsEditPlaylistRangeOpen => EditingPlaylistRangeOf != null;

    public string EditingPlaylistRangeName => EditingPlaylistRangeOf switch
    {
        Channel channel => channel.DisplayName,
        Playlist playlist => playlist.DisplayName,
        _ => string.Empty
    };

    /// <summary>What is wrong with the values as typed, or null.</summary>
    public string? EditPlaylistRangeProblem => PlaylistRange.Validate(EditRangeStart, EditRangeEnd, EditRangeMaxNew, EditRangeItems);

    [RelayCommand]
    private void EditPlaylistRange(object? subscription)
    {
        var (id, name, own, profile) = subscription switch
        {
            Channel channel => (channel.Id, channel.Name, PlaylistRange.Of(channel), channel.DownloadProfile),
            Playlist playlist => (playlist.Id, playlist.Name, PlaylistRange.Of(playlist), playlist.DownloadProfile),
            _ => (0, null, PlaylistRange.None, null)
        };
        if (id == 0)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "EditPlaylistRange", Type = subscription!.GetType().Name, Id = id, Name = name, Range = own.Describe() });
        EditRangeStart = own.Start;
        EditRangeEnd = own.End;
        EditRangeMaxNew = own.MaxNew;
        EditRangeItems = own.Items;
        var fromProfile = PlaylistRange.Of(profile);
        EditPlaylistRangeProfileNote = fromProfile.IsEmpty
            ? string.Empty
            : Loc.F("Subscriptions.PlaylistRangeFromProfile", profile!.Name, fromProfile.Summary());
        EditPlaylistRangeError = string.Empty;
        EditingPlaylistRangeOf = subscription;
    }

    [RelayCommand]
    private void ClearPlaylistRange()
    {
        EditRangeStart = null;
        EditRangeEnd = null;
        EditRangeMaxNew = null;
        EditRangeItems = null;
        EditPlaylistRangeError = string.Empty;
    }

    [RelayCommand]
    private void CancelEditPlaylistRange()
    {
        _logger.LogInformation("Playlist range dialog closed without saving: {Name}", EditingPlaylistRangeName);
        EditingPlaylistRangeOf = null;
        EditPlaylistRangeError = string.Empty;
    }

    /// <summary>Saves the range. The next check of the channel or playlist uses it.</summary>
    [RelayCommand]
    private async Task SavePlaylistRangeAsync()
    {
        var subscription = EditingPlaylistRangeOf;
        if (subscription == null)
            return;

        if (EditPlaylistRangeProblem is { } problem)
        {
            EditPlaylistRangeError = problem;
            _logger.LogWarning("Playlist range not saved for {Name}: {Error}", EditingPlaylistRangeName, problem);
            return;
        }

        var range = PlaylistRange.Of(EditRangeStart, EditRangeEnd, EditRangeMaxNew, EditRangeItems);
        try
        {
            if (subscription is Channel channel)
                await _subscriptionService.SetChannelPlaylistRangeAsync(channel.Id, range);
            else if (subscription is Playlist playlist)
                await _subscriptionService.SetPlaylistPlaylistRangeAsync(playlist.Id, range);

            var name = EditingPlaylistRangeName;
            EditingPlaylistRangeOf = null;
            EditPlaylistRangeError = string.Empty;
            await LoadSubscriptionsAsync();
            _ = ShowCheckStatusAsync(range.IsEmpty
                ? Loc.F("Subscriptions.PlaylistRangeCleared", name)
                : Loc.F("Subscriptions.PlaylistRangeSaved", name, range.Summary()));
        }
        catch (ArgumentException ex)
        {
            EditPlaylistRangeError = ex.Message.Split(" (Parameter")[0];
            _logger.LogWarning("Playlist range not saved for {Name}: {Error}", EditingPlaylistRangeName, EditPlaylistRangeError);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving the playlist range of {Name}", EditingPlaylistRangeName);
            EditPlaylistRangeError = Loc.F("DownloadRules.CouldNotSave", ex.Message);
        }
    }
}
