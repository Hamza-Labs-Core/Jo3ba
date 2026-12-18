using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Views;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Download history… in the menu of a channel, a playlist or a library folder: its history graphs in a window (LI31).
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>Shows a history window; replaced in tests.</summary>
    internal Func<DownloadHistoryViewModel, string, Task>? ShowHistoryOverride { get; set; }

    /// <summary>Reads the history graphs; the app's service unless a test gives one.</summary>
    internal IDownloadHistoryService? HistoryService { get; set; }

    /// <summary>Download history… of a channel or playlist in the sidebar.</summary>
    [RelayCommand]
    private Task ShowLibraryItemHistoryAsync(LibrarySidebarItem? item)
    {
        if (item?.Channel is { } channel)
            return ShowHistoryAsync(HistoryScope.Channel(channel.Id), channel.DisplayName);
        if (item?.Playlist is { } playlist)
            return ShowHistoryAsync(HistoryScope.Playlist(playlist.Id), playlist.DisplayName);
        return Task.CompletedTask;
    }

    /// <summary>Download history… of a library folder: its videos, its subfolders' and those of the channels and playlists in them.</summary>
    private Task ShowLibraryFolderHistoryAsync(FolderViewModel folder) =>
        ShowHistoryAsync(HistoryScope.LibraryFolder(folder.Id), folder.Name);

    private async Task ShowHistoryAsync(HistoryScope scope, string name)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick,
            new { Action = "ShowDownloadHistory", Scope = scope.ToString() });
        var service = HistoryService
                      ?? App.ServiceProvider?.GetService<IDownloadHistoryService>()
                      ?? new DownloadHistoryService(_contextFactory);
        var history = new DownloadHistoryViewModel(service, scope);
        if (ShowHistoryOverride != null)
        {
            await ShowHistoryOverride(history, name);
            return;
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            new DownloadHistoryWindow(history, name).Show(owner);
    }
}
