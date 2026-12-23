using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Subscriptions commands to convert a channel subscription into a playlist and vice versa.
/// </summary>
public partial class SubscriptionsViewModel
{
    /// <summary>Overrideable in unit tests.</summary>
    internal SubscriptionConversionService? ConversionService { get; set; }

    private static INotificationService? Notifications =>
        App.ServiceProvider?.GetService(typeof(INotificationService)) as INotificationService;

    [RelayCommand]
    private async Task ConvertChannelToPlaylistAsync(Channel? channel)
    {
        if (channel == null)
            return;

        try
        {
            var converter = ConversionService ?? new SubscriptionConversionService(DbFactory, _logger, _settings, _settingsService);
            var result = await converter.ConvertChannelToPlaylistAsync(channel.Id);
            if (!result.Success)
            {
                Notifications?.ShowWarning(Loc.T("Subscriptions.ConvertToPlaylist"), result.Message);
                return;
            }

            await LoadSubscriptionsAsync();
            SelectedTabIndex = 1; // Switch to Playlists tab so the converted entry is visible
            Notifications?.ShowSuccess(Loc.T("Subscriptions.ConvertedToPlaylist"), result.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error converting channel {ChannelId} to playlist", channel.Id);
            Notifications?.ShowError(Loc.T("Subscriptions.ConversionFailed"), ex.Message);
        }
    }

    [RelayCommand]
    private async Task ConvertPlaylistToChannelAsync(Playlist? playlist)
    {
        if (playlist == null)
            return;

        try
        {
            var converter = ConversionService ?? new SubscriptionConversionService(DbFactory, _logger, _settings, _settingsService);
            var result = await converter.ConvertPlaylistToChannelAsync(playlist.Id);
            if (!result.Success)
            {
                Notifications?.ShowWarning(Loc.T("Subscriptions.ConvertToChannel"), result.Message);
                return;
            }

            await LoadSubscriptionsAsync();
            SelectedTabIndex = 0; // Switch to Channels tab so the converted entry is visible
            Notifications?.ShowSuccess(Loc.T("Subscriptions.ConvertedToChannel"), result.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error converting playlist {PlaylistId} to channel", playlist.Id);
            Notifications?.ShowError(Loc.T("Subscriptions.ConversionFailed"), ex.Message);
        }
    }
}
