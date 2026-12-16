using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Renaming channels and playlists from Subscriptions. Only the name shown in Jo3ba changes: checks keep the name on
/// the site, and folders on disk keep their names.
/// </summary>
public partial class SubscriptionsViewModel
{
    internal static string RenameHint => Loc.T("Rename.SubscriptionHint");

    /// <summary>The Rename dialog.</summary>
    public RenameDialogViewModel RenameDialog { get; } = new();

    /// <summary>Raised after a channel or playlist was renamed, so the Library can show the new name.</summary>
    public event EventHandler? LibraryItemRenamed;

    private LibraryRename CreateLibraryRename() => new(
        App.ServiceProvider?.GetService<IDbContextFactory<MakeItOfflineDbContext>>() ?? new SimpleDbContextFactory(),
        _logger);

    [RelayCommand]
    private void RenameChannel(Channel? channel)
    {
        if (channel == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RenameChannel", ChannelId = channel.Id, ChannelName = channel.DisplayName });
        RenameDialog.Open(Loc.T("Rename.ChannelHeading"), channel.DisplayName, channel.NameOnSiteText, RenameHint, canRenameFile: false,
            async (name, _) =>
            {
                var shown = await CreateLibraryRename().RenameChannelAsync(channel.Id, name);
                channel.CustomName = LibraryRename.CustomNameFor(name, channel.Name);
                await AfterRenameAsync(shown);
            });
    }

    [RelayCommand]
    private void RenamePlaylist(Playlist? playlist)
    {
        if (playlist == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RenamePlaylist", PlaylistId = playlist.Id, PlaylistName = playlist.DisplayName });
        RenameDialog.Open(Loc.T("Rename.PlaylistHeading"), playlist.DisplayName, playlist.NameOnSiteText, RenameHint, canRenameFile: false,
            async (name, _) =>
            {
                var shown = await CreateLibraryRename().RenamePlaylistAsync(playlist.Id, name);
                playlist.CustomName = LibraryRename.CustomNameFor(name, playlist.Name);
                await AfterRenameAsync(shown);
            });
    }

    private async Task AfterRenameAsync(string shown)
    {
        await LoadSubscriptionsAsync();
        LibraryItemRenamed?.Invoke(this, EventArgs.Empty);
        _ = ShowCheckStatusAsync(Loc.F("Rename.RenamedToShort", shown));
    }

    /// <summary>Reloads the rows after something was renamed in the Library.</summary>
    internal Task ReloadAfterRenameAsync() => LoadSubscriptionsAsync();
}
