using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views.Settings.Sections;

/// <summary>Settings → Downloads: folder, how many at once, and the files saved with each video.</summary>
public partial class DownloadsSection : UserControl
{
    public DownloadsSection()
    {
        InitializeComponent();
    }

    private async void BrowseDownloader_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is { } owner && DataContext is MainWindowViewModel vm &&
            await FilePickers.PickFileAsync(owner, new FilePickerOpenOptions { Title = Loc.T("DownloadsSection.ChooseExternalDownloader") }) is { } file)
            vm.SettingsScreen.DownloaderPath = file;
    }

    private async void BrowseDownloadFolder_Click(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var folder = await FilePickers.PickFolderAsync(topLevel, new FolderPickerOpenOptions
        {
            Title = Loc.T("Settings.Downloads.ChooseTheDownloadFolder"),
            AllowMultiple = false
        });
        if (folder != null)
        {
            viewModel.Settings.DownloadFolder = folder;
            await viewModel.SettingsScreen.SaveNowAsync();
        }
    }

    /// <summary>Choose the folder a drop zone saves into.</summary>
    private async void BrowseDropZoneFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is { } owner && sender is Control { DataContext: DropZoneRow row } &&
            await FilePickers.PickFolderAsync(owner, new FolderPickerOpenOptions { Title = Loc.F("DropZones.ChooseFolder", row.Name) }) is { } folder)
            row.Folder = folder;
    }

    private void OpenDownloadFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            FolderOpener.Open(DownloadService.AppDownloadFolder(viewModel.Settings), createIfMissing: true);
        }
    }
}
