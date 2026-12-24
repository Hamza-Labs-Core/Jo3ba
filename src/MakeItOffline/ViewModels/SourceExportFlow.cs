using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Export… of one channel or playlist (in Subscriptions, the Library's sidebar and the library folder tree): asks
/// where, then writes it on its own in a Jo3ba export file, which Settings → Import Data reads, or as a spreadsheet or
/// a list of addresses (Tartube's export of a channel or playlist).
/// </summary>
internal static class SourceExportFlow
{
    /// <summary>A name that is safe in a file name: "Talks: 2024" becomes "Talks- 2024", at most 60 characters.</summary>
    internal static string SafeFileNamePart(string name, string fallback)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '-' : c).ToArray()).Trim();
        if (safe.Length == 0)
            safe = fallback;
        if (safe.Length > 60)
            safe = safe[..60];
        return safe;
    }

    /// <summary>The file name offered: "jo3ba-channel-Speaker-2026-12-17-101500.json".</summary>
    internal static string DefaultFileName(bool isChannel, string name)
    {
        var kind = isChannel ? "channel" : "playlist";
        return FormattableString.Invariant($"jo3ba-{kind}-{SafeFileNamePart(name, kind)}-{DateTime.Now:yyyy-MM-dd-HHmmss}.json");
    }

    /// <summary>Asks where to write the export; null when there is no window or the picker was cancelled.</summary>
    internal static async Task<string?> PickFileAsync(bool isChannel, string name)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            return null;

        var path = await FilePickers.PickSaveFileAsync(owner, new FilePickerSaveOptions
        {
            Title = Loc.F(isChannel ? "SourceExport.ChannelPickerTitle" : "SourceExport.PlaylistPickerTitle", name),
            SuggestedFileName = DefaultFileName(isChannel, name),
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType(Loc.T("LibraryFolderExport.FileType")) { Patterns = ["*.json"] },
                new FilePickerFileType(Loc.T("LibraryFolderExport.CsvFileType")) { Patterns = ["*.csv"] },
                new FilePickerFileType(Loc.T("LibraryFolderExport.TextFileType")) { Patterns = ["*.txt"] }
            ]
        });
        return string.IsNullOrEmpty(path) ? null : path;
    }

    /// <summary>Writes the channel or playlist to <paramref name="path"/> and says what was written, or what went wrong.</summary>
    internal static Task<(bool Success, string Message)> WriteAsync(bool isChannel, int id, string name, string path)
    {
        var export = App.ServiceProvider?.GetService<ILibraryExportService>();
        return export == null
            ? Task.FromResult((false, Loc.F("DataTransfer.CouldNotExportTo", path, "no export service")))
            : DataTransferViewModel.ExportSourceAsync(export, isChannel, id, name, path);
    }

    /// <summary>
    /// Export… from a menu: asks where, says it is exporting (with <paramref name="progress"/>, when given), writes the
    /// file and shows what was written with <paramref name="show"/> (the message and whether it is an error).
    /// <paramref name="write"/> replaces the writing in tests.
    /// </summary>
    internal static async Task RunAsync(bool isChannel, int id, string name, Action<string, bool> show,
        Action<string>? progress = null, Func<bool, int, string, string, Task<(bool Success, string Message)>>? write = null)
    {
        var logger = LoggerService.ForContext(nameof(SourceExportFlow));
        logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = isChannel ? "ExportChannel" : "ExportPlaylist", Id = id, Name = name });

        var path = await PickFileAsync(isChannel, name);
        if (path == null)
        {
            logger.LogInformation("Export of {Kind} {Id} cancelled", isChannel ? "channel" : "playlist", id);
            return;
        }

        await RunToAsync(isChannel, id, name, path, show, progress, write);
    }

    /// <summary>Writes the export to <paramref name="path"/>, saying first that it runs and then what was written.</summary>
    internal static async Task RunToAsync(bool isChannel, int id, string name, string path, Action<string, bool> show,
        Action<string>? progress = null, Func<bool, int, string, string, Task<(bool Success, string Message)>>? write = null)
    {
        progress?.Invoke(Loc.F("LibraryFolderExport.Exporting", name));
        var (success, message) = await (write ?? WriteAsync)(isChannel, id, name, path);
        show(message, !success);
    }
}
