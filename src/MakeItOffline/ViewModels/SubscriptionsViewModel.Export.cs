using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>Export…: the subscribed channels and playlists as an OPML file or a list of addresses.</summary>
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
            Title = opml ? "Export subscriptions as OPML" : "Export subscriptions as a URL list",
            SuggestedFileName = $"jo3ba-subscriptions-{DateTime.Now:yyyy-MM-dd}.{(opml ? "opml" : "txt")}",
            DefaultExtension = opml ? "opml" : "txt",
            FileTypeChoices =
            [
                opml
                    ? new FilePickerFileType("OPML file") { Patterns = ["*.opml", "*.xml"] }
                    : new FilePickerFileType("Plain-text URL list") { Patterns = ["*.txt"] },
                new FilePickerFileType("All files") { Patterns = ["*.*"] }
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
            message = $"Could not export to {path}: {ex.Message}";
        }

        LastExportMessage = message;
        return message;
    }
}
