using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Avalonia.ViewModels.Settings;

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
            SuggestedFileName = FormattableString.Invariant($"jo3ba-subscriptions-{DateTime.Now:yyyy-MM-dd}.{(opml ? "opml" : "txt")}"),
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
            message = Loc.Shown(result.Message);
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

    /// <summary>Writes the ticked library folders, channels and playlists; replaced in tests.</summary>
    internal Func<IReadOnlyCollection<int>, IReadOnlyCollection<int>, IReadOnlyCollection<int>, string, Task<(bool Success, string Message)>>? ExportSelectionOverride { get; set; }

    /// <summary>The file the next Export ticked… writes to, instead of asking; for tests and the command line.</summary>
    internal string? ExportSelectionPath { get; set; }

    /// <summary>
    /// Export ticked…: the ticked channels, playlists and library folders together in one file (Tartube exports the items chosen in its
    /// Video Index), each with its videos, which Import Data reads; or as a spreadsheet or a list of addresses.
    /// </summary>
    [RelayCommand]
    private async Task ExportSelectedAsync()
    {
        var channelIds = Channels.Where(c => c.IsCheckedForRun).Select(c => c.Id).ToList();
        var playlistIds = Playlists.Where(p => p.IsCheckedForRun).Select(p => p.Id).ToList();
        var folderIds = TickedFolderIds();
        var count = channelIds.Count + playlistIds.Count + folderIds.Count;
        LogSelection("ExportSelected");
        if (count == 0)
            return;

        var path = ExportSelectionPath ?? await PickSelectionExportFileAsync(count);
        ExportSelectionPath = null;
        if (string.IsNullOrEmpty(path))
            return;

        _ = ShowCheckStatusAsync(Loc.T("SelectionExport.Exporting"), 30000);
        var (success, message) = ExportSelectionOverride != null
            ? await ExportSelectionOverride(folderIds, channelIds, playlistIds, path)
            : App.ServiceProvider?.GetService(typeof(ILibraryExportService)) is ILibraryExportService export
                ? await DataTransferViewModel.ExportSelectionAsync(export, folderIds, channelIds, playlistIds, path)
                : (false, Loc.F("DataTransfer.CouldNotExportTo", path, "no export service"));
        ShowSourceExportResult(message, !success);
    }

    private static async Task<string?> PickSelectionExportFileAsync(int count)
    {
        if (global::Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            return null;

        return await FilePickers.PickSaveFileAsync(owner, new FilePickerSaveOptions
        {
            Title = Loc.F("SelectionExport.PickerTitle", count),
            SuggestedFileName = FormattableString.Invariant($"jo3ba-selection-{DateTime.Now:yyyy-MM-dd-HHmmss}.json"),
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType(Loc.T("LibraryFolderExport.FileType")) { Patterns = ["*.json"] },
                new FilePickerFileType(Loc.T("LibraryFolderExport.CsvFileType")) { Patterns = ["*.csv"] },
                new FilePickerFileType(Loc.T("LibraryFolderExport.TextFileType")) { Patterns = ["*.txt"] }
            ]
        });
    }

    private void ShowSourceExportResult(string message, bool isError)
    {
        LastExportMessage = message;
        _ = ShowCheckStatusAsync(message, 8000);
    }
}
