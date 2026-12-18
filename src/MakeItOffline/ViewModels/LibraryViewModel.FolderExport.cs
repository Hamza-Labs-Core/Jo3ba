using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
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
    internal static string DefaultFolderExportFileName(string folderName)
    {
        var safe = new string(folderName.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '-' : c).ToArray()).Trim();
        if (safe.Length == 0)
            safe = "folder";
        if (safe.Length > 60)
            safe = safe[..60];
        return $"jo3ba-folder-{safe}-{DateTime.Now:yyyy-MM-dd-HHmmss}.json";
    }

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
}
