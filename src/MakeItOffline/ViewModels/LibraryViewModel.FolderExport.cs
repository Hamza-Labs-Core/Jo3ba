using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Export folder… in a library folder's menu: the folder on its own (its subfolders, channels, playlists and videos)
/// in a Jo3ba export file, which Settings → Import Data reads, or as a spreadsheet or a list of addresses (Tartube's
/// export of a folder).
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>Writes the export; replaced in tests.</summary>
    internal Func<int, string, string, Task<(bool Success, string Message)>>? ExportFolderOverride { get; set; }

    /// <summary>The file name offered: "jo3ba-folder-Talks-2026-12-17-101500.json".</summary>
    internal static string DefaultFolderExportFileName(string folderName) =>
        FormattableString.Invariant($"jo3ba-folder-{SourceExportFlow.SafeFileNamePart(folderName, "folder")}-{DateTime.Now:yyyy-MM-dd-HHmmss}.json");

    private async Task ExportLibraryFolderAsync(FolderViewModel folder)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            return;

        var path = await FilePickers.PickSaveFileAsync(owner, new FilePickerSaveOptions
        {
            Title = Loc.F("LibraryFolderExport.PickerTitle", folder.Name),
            SuggestedFileName = DefaultFolderExportFileName(folder.Name),
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType(Loc.T("LibraryFolderExport.FileType")) { Patterns = ["*.json"] },
                new FilePickerFileType(Loc.T("LibraryFolderExport.CsvFileType")) { Patterns = ["*.csv"] },
                new FilePickerFileType(Loc.T("LibraryFolderExport.TextFileType")) { Patterns = ["*.txt"] }
            ]
        });
        if (string.IsNullOrEmpty(path))
        {
            _logger.LogInformation("Export of library folder {FolderId} cancelled", folder.Id);
            return;
        }

        await ExportLibraryFolderToAsync(folder.Id, folder.Name, path);
    }

    /// <summary>Writes the library folder to <paramref name="path"/> and shows what was written.</summary>
    internal async Task ExportLibraryFolderToAsync(int folderId, string folderName, string path)
    {
        ShowResult(Loc.F("LibraryFolderExport.Exporting", folderName));
        (bool Success, string Message) result;
        if (ExportFolderOverride != null)
        {
            result = await ExportFolderOverride(folderId, folderName, path);
        }
        else
        {
            var export = App.ServiceProvider?.GetService<ILibraryExportService>();
            result = export == null
                ? (false, Loc.F("DataTransfer.CouldNotExportTo", path, "no export service"))
                : await DataTransferViewModel.ExportFolderAsync(export, folderId, folderName, path);
        }

        ShowResult(result.Message, isError: !result.Success);
    }
    /// <summary>Writes a channel's or playlist's export; replaced in tests.</summary>
    internal Func<bool, int, string, string, Task<(bool Success, string Message)>>? ExportSourceOverride { get; set; }

    /// <summary>Export… in a channel's or playlist's menu in the sidebar: it on its own, in a file Import Data reads.</summary>
    [RelayCommand]
    private Task ExportLibraryItemAsync(LibrarySidebarItem? item)
    {
        if (item?.Channel is { } channel)
            return SourceExportFlow.RunAsync(true, channel.Id, channel.DisplayName, ShowExportResult, m => ShowResult(m), ExportSourceOverride);
        if (item?.Playlist is { } playlist)
            return SourceExportFlow.RunAsync(false, playlist.Id, playlist.DisplayName, ShowExportResult, m => ShowResult(m), ExportSourceOverride);
        return Task.CompletedTask;
    }

    /// <summary>Export… of a channel or playlist in the library folder tree.</summary>
    private Task ExportLibraryFolderSourceAsync(LibraryFolderSourceViewModel source) =>
        SourceExportFlow.RunAsync(source.IsChannel, source.Id, source.Name, ShowExportResult, m => ShowResult(m), ExportSourceOverride);

    /// <summary>Writes a channel or playlist to <paramref name="path"/> and shows what was written.</summary>
    internal Task ExportSourceToAsync(bool isChannel, int id, string name, string path) =>
        SourceExportFlow.RunToAsync(isChannel, id, name, path, ShowExportResult, m => ShowResult(m), ExportSourceOverride);

    private void ShowExportResult(string message, bool isError) => ShowResult(message, isError);
}
