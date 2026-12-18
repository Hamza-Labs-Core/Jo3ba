using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Export…: the subscribed channels and playlists as an OPML file or a list of addresses; and one channel or playlist
/// on its own, with its videos, in a file Import Data reads (<see cref="SourceExportFlow"/>).
/// </summary>
public partial class SubscriptionsViewModel
{
    /// <summary>What the last export wrote, or what went wrong.</summary>
    public string? LastExportMessage { get; private set; }

    [RelayCommand]
    private Task ExportSubscriptionsOpmlAsync() => PickAndExportAsync(SubscriptionExportFormat.Opml);

    [RelayCommand]
    private Task ExportSubscriptionsUrlListAsync() => PickAndExportAsync(SubscriptionExportFormat.UrlList);

    private async Task PickAndExportAsync(SubscriptionExportFormat format)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ExportSubscriptions", Format = format.ToString() });
        if (global::Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            return;

        var opml = format == SubscriptionExportFormat.Opml;
        var path = await FilePickers.PickSaveFileAsync(owner, new FilePickerSaveOptions
        {
            Title = Loc.T(opml ? "Subscriptions.ExportAsOpmlTitle" : "Subscriptions.ExportAsUrlListTitle"),
            SuggestedFileName = $"jo3ba-subscriptions-{DateTime.Now:yyyy-MM-dd}.{(opml ? "opml" : "txt")}",
            DefaultExtension = opml ? "opml" : "txt",
            FileTypeChoices =
            [
                opml
                    ? new FilePickerFileType(Loc.T("Subscriptions.OpmlFile")) { Patterns = ["*.opml", "*.xml"] }
                    : new FilePickerFileType(Loc.T("Subscriptions.PlainTextUrlList")) { Patterns = ["*.txt"] },
                new FilePickerFileType(Loc.T("SubscriptionImport.AllFiles")) { Patterns = ["*.*"] }
            ]
        });
        if (string.IsNullOrEmpty(path))
            return;

        var message = await ExportSubscriptionsAsync(path, format);
        _ = ShowCheckStatusAsync(message, 8000);
    }

    /// <summary>Writes every subscribed channel and playlist to <paramref name="path"/> and says what was written.</summary>
    internal async Task<string> ExportSubscriptionsAsync(string path, SubscriptionExportFormat format)
    {
        string message;
        try
        {
            var channels = (await _subscriptionService.GetAllChannelSubscriptionsAsync()).ToList();
            var playlists = (await _subscriptionService.GetAllPlaylistSubscriptionsAsync()).ToList();
            var result = await SubscriptionListExporter.WriteFileAsync(path, format, channels, playlists);
            message = result.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Subscription export to {Path} failed", path);
            message = Loc.F("Subscriptions.CouldNotExportTo", path, ex.Message);
        }

        LastExportMessage = message;
        return message;
    }

    /// <summary>Writes a channel's or playlist's export; replaced in tests.</summary>
    internal Func<bool, int, string, string, Task<(bool Success, string Message)>>? ExportSourceOverride { get; set; }

    /// <summary>Export… in a channel's menu: the channel on its own (its videos and playlists).</summary>
    [RelayCommand]
    private Task ExportChannelAsync(Channel? channel) =>
        channel == null ? Task.CompletedTask : SourceExportFlow.RunAsync(true, channel.Id, channel.DisplayName, ShowSourceExportResult, write: ExportSourceOverride);

    /// <summary>Export… in a playlist's menu: the playlist on its own (its videos).</summary>
    [RelayCommand]
    private Task ExportPlaylistAsync(Playlist? playlist) =>
        playlist == null ? Task.CompletedTask : SourceExportFlow.RunAsync(false, playlist.Id, playlist.DisplayName, ShowSourceExportResult, write: ExportSourceOverride);

    /// <summary>Writes a channel or playlist to <paramref name="path"/> and shows what was written.</summary>
    internal Task ExportSourceToAsync(bool isChannel, int id, string name, string path) =>
        SourceExportFlow.RunToAsync(isChannel, id, name, path, ShowSourceExportResult, write: ExportSourceOverride);

    private void ShowSourceExportResult(string message, bool isError)
    {
        LastExportMessage = message;
        _ = ShowCheckStatusAsync(message, 8000);
    }
}
