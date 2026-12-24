using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Avalonia.Views;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// Settings → Data Management: Export Data (the library in one file, with folders and extra addresses, never site
/// logins) and Import Data (the dialog that brings an export back).
/// </summary>
public partial class DataTransferViewModel : ViewModelBase
{
    private readonly ILibraryExportService _export;
    private readonly IBackupService _backups;
    private readonly ILoggerService _logger;

    public DataTransferViewModel(ILibraryExportService export, IBackupService backups)
    {
        _export = export;
        _backups = backups;
        _logger = LoggerService.ForContext<DataTransferViewModel>();
    }

    /// <summary>What the last export did, or what went wrong; shown with the log buttons.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string? _statusText;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportDataCommand))]
    private bool _isBusy;

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    private bool IsNotBusy => !IsBusy;

    /// <summary>Shows the import dialog; replaced in tests.</summary>
    internal Func<ImportDataViewModel, Task>? ShowImportDialogOverride { get; set; }

    /// <summary>Raised after an import changed the library, so the screens read it again.</summary>
    public event Action? LibraryImported;

    /// <summary>Writes the library to a file and says what was written, or what went wrong.</summary>
    public static async Task<(bool Success, string Message)> ExportAsync(ILibraryExportService export, string path)
    {
        var logger = LoggerService.ForContext<DataTransferViewModel>();
        try
        {
            logger.LogInformation("Exporting the library to {Path}", path);
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var ext = Path.GetExtension(path);
            if (string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase))
            {
                var written = await export.ExportLibraryToStreamAsync(Stream.Null, includeSettings: false);
                var csv = LibraryTextExportFormatter.FormatCsv(written, export.CsvSeparator);
                await WholeFile.WriteTextAsync(path, csv);
                var message = Loc.F("DataTransfer.ExportedToCSV", written.Videos.Count, written.Channels.Count, written.Playlists.Count, path);
                logger.LogInformation("CSV export finished: {Message}", message);
                return (true, message);
            }

            if (string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase))
            {
                var written = await export.ExportLibraryToStreamAsync(Stream.Null, includeSettings: false);
                var (text, urlCount) = LibraryTextExportFormatter.FormatPlainTextUrls(written);
                await WholeFile.WriteTextAsync(path, text);
                var message = urlCount == 1
                    ? Loc.F("DataTransfer.Exported1URLTo", path)
                    : Loc.F("DataTransfer.ExportedURLsTo", urlCount, path);
                logger.LogInformation("Plain-text URL export finished: {Message}", message);
                return (true, message);
            }

            // Settings stay out: they can hold API keys and tokens. Site logins are never part of an export.
            var jsonWritten = await WholeFile.WriteAsync(path, stream => export.ExportLibraryToStreamAsync(stream, includeSettings: false));

            var meta = jsonWritten.Metadata;
            var jsonMessage = Loc.Together(
                Loc.F("DataTransfer.ExportedVideosChannelsPlaylists", meta.VideoCount, meta.ChannelCount, meta.PlaylistCount),
                Loc.F("DataTransfer.FoldersRulesSchedulesTo", meta.FolderCount, meta.DownloadRuleCount, meta.ScheduledDownloadCount, path));
            logger.LogInformation("Export finished: {Message}", jsonMessage);
            return (true, jsonMessage);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Export to {Path} failed", path);
            return (false, Loc.F("DataTransfer.CouldNotExportTo", path, ex.Message));
        }
    }

    /// <summary>Writes one library folder on its own to a file and says what was written, or what went wrong.</summary>
    public static Task<(bool Success, string Message)> ExportFolderAsync(ILibraryExportService export, int folderId,
        string folderName, string path) =>
        ExportPartAsync("library folder", folderId, path, export.CsvSeparator,
            stream => export.ExportFolderToStreamAsync(folderId, stream),
            meta => Loc.F("LibraryFolderExport.Exported", folderName, meta.VideoCount, meta.ChannelCount, meta.PlaylistCount, path));

    /// <summary>
    /// Export… of a channel or playlist: writes it on its own to a file and says what was written, or what went wrong.
    /// </summary>
    public static Task<(bool Success, string Message)> ExportSourceAsync(ILibraryExportService export, bool isChannel,
        int id, string name, string path) =>
        ExportPartAsync(isChannel ? "channel" : "playlist", id, path, export.CsvSeparator,
            stream => isChannel ? export.ExportChannelToStreamAsync(id, stream) : export.ExportPlaylistToStreamAsync(id, stream),
            meta => Loc.F("SourceExport.Exported", name, meta.VideoCount, meta.ChannelCount, meta.PlaylistCount, path));

    /// <summary>Export… of a system view: writes its videos to a file and says what was written, or what went wrong.</summary>
    public static Task<(bool Success, string Message)> ExportVideosAsync(ILibraryExportService export, IReadOnlyCollection<string> urls,
        string name, string path) =>
        ExportPartAsync("videos", urls.Count, path, export.CsvSeparator,
            stream => export.ExportVideosToStreamAsync(urls, name, stream),
            meta => Loc.F("SourceExport.Exported", name, meta.VideoCount, meta.ChannelCount, meta.PlaylistCount, path));

    /// <summary>
    /// Export… of several channels and playlists (and library folders) together: writes them to one file and says what
    /// was written, or what went wrong.
    /// </summary>
    public static Task<(bool Success, string Message)> ExportSelectionAsync(ILibraryExportService export,
        IReadOnlyCollection<int> folderIds, IReadOnlyCollection<int> channelIds, IReadOnlyCollection<int> playlistIds, string path) =>
        ExportPartAsync("selection", folderIds.Count + channelIds.Count + playlistIds.Count, path, export.CsvSeparator,
            stream => export.ExportSelectionToStreamAsync(folderIds, channelIds, playlistIds, stream),
            meta => Loc.F("SelectionExport.Exported", meta.VideoCount, meta.ChannelCount, meta.PlaylistCount, meta.FolderCount, path));

    /// <summary>Writes one part of the library to a file and says what was written, or what went wrong.</summary>
    private static async Task<(bool Success, string Message)> ExportPartAsync(string kind, int id, string path, CsvSeparator separator,
        Func<Stream, Task<LibraryExport>> exportTo, Func<ExportMetadata, string> describe)
    {
        var logger = LoggerService.ForContext<DataTransferViewModel>();
        var existed = File.Exists(path);
        try
        {
            logger.LogInformation("Exporting {Kind} {Id} to {Path}", kind, id, path);
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            // As Export Data: a .csv or .txt file gets the spreadsheet or the address list, anything else the JSON export
            var ext = Path.GetExtension(path);
            LibraryExport written;
            if (string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase))
            {
                written = await exportTo(Stream.Null);
                await WholeFile.WriteTextAsync(path, LibraryTextExportFormatter.FormatCsv(written, separator));
            }
            else if (string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase))
            {
                written = await exportTo(Stream.Null);
                await WholeFile.WriteTextAsync(path, LibraryTextExportFormatter.FormatPlainTextUrls(written).Content);
            }
            else
            {
                written = await WholeFile.WriteAsync(path, exportTo);
            }

            var message = describe(written.Metadata);
            logger.LogInformation("Export of {Kind} {Id} finished: {Message}", kind, id, message);
            return (true, message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Export of {Kind} {Id} to {Path} failed", kind, id, path);
            // A file this export started is not left half written
            if (!existed)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception deleteError) when (deleteError is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning("Could not delete the unfinished export {Path}: {Error}", path, deleteError.Message);
                }
            }

            return (false, Loc.F("DataTransfer.CouldNotExportTo", path, ex.Message));
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task ExportDataAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ExportData" });
        if (global::Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            return;

        var path = await FilePickers.PickSaveFileAsync(owner, new FilePickerSaveOptions
        {
            Title = Loc.T("Settings.Library.ExportTheLibrary"),
            SuggestedFileName = LibraryExportService.GetDefaultExportFileName(),
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType(Loc.T("DataTransfer.Jo3baExportJSON")) { Patterns = ["*.json"] },
                new FilePickerFileType(Loc.T("DataTransfer.CSVSpreadsheet")) { Patterns = ["*.csv"] },
                new FilePickerFileType(Loc.T("DataTransfer.PlainTextURLList")) { Patterns = ["*.txt"] },
                new FilePickerFileType(Loc.T("SubscriptionImport.AllFiles")) { Patterns = ["*.*"] }
            ]
        });
        if (string.IsNullOrEmpty(path))
            return;

        IsBusy = true;
        StatusText = Loc.T("DataTransfer.Exporting");
        try
        {
            StatusText = (await ExportAsync(_export, path)).Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ImportDataAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "OpenImportData" });
        var dialog = new ImportDataViewModel(_export, _backups);
        dialog.Imported += () => LibraryImported?.Invoke();
        if (ShowImportDialogOverride != null)
        {
            await ShowImportDialogOverride(dialog);
            return;
        }

        if (global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            await new ImportDataDialog(dialog).ShowDialog(owner);
    }
}

/// <summary>A way to treat what is already in the library, as the import dialog offers it.</summary>
public sealed record ImportStrategyOption(ImportMergeStrategy Strategy, string Label, string Description) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>
/// A library folder, channel or playlist in the Import Data dialog. Leaving one out leaves out what is in it; choosing
/// one chooses the folders above it too.
/// </summary>
public partial class ImportChoiceViewModel : ShownObject
{
    private readonly ImportChoiceViewModel? _parent;
    private readonly List<ImportChoiceViewModel> _children = [];
    private readonly Action _changed;
    private bool _following;

    private ImportChoiceViewModel(ImportItem item, ImportChoiceViewModel? parent, Action changed)
    {
        Item = item;
        _parent = parent;
        _changed = changed;
        Indent = new global::Avalonia.Thickness(parent == null ? 0 : parent.Indent.Left + 20, 0, 0, 0);
    }

    public ImportItem Item { get; }

    public string Name => Item.Kind == ImportItemKind.OtherVideos ? Loc.T("ImportData.OtherVideos") : Item.Name;

    /// <summary>"Channel, 12 videos"</summary>
    public string Details => Item.Kind switch
    {
        ImportItemKind.Folder => Loc.T("ContainerDetails.LibraryFolder") + ", ",
        ImportItemKind.Channel => Loc.T("BulkEdit.Channel") + ", ",
        ImportItemKind.Playlist => Loc.T("BulkEdit.Playlist") + ", ",
        _ => ""
    } + Loc.F("Library.CountVideos", Item.VideoCount);

    public global::Avalonia.Thickness Indent { get; }

    [ObservableProperty]
    private bool _isChosen = true;

    partial void OnIsChosenChanged(bool value)
    {
        if (_following)
            return;
        Follow(value);
        for (var above = _parent; value && above != null; above = above._parent)
            above.Set(true);
        _changed();
    }

    private void Follow(bool value)
    {
        foreach (var child in _children)
        {
            child.Set(value);
            child.Follow(value);
        }
    }

    private void Set(bool value)
    {
        _following = true;
        IsChosen = value;
        _following = false;
    }

    /// <summary>The lines of a tree from top to bottom, all chosen.</summary>
    internal static IReadOnlyList<ImportChoiceViewModel> From(IReadOnlyList<ImportItem> items, Action changed)
    {
        var lines = new List<ImportChoiceViewModel>();
        Add(items, null);
        return lines;

        void Add(IReadOnlyList<ImportItem> level, ImportChoiceViewModel? parent)
        {
            foreach (var item in level)
            {
                var line = new ImportChoiceViewModel(item, parent, changed);
                parent?._children.Add(line);
                lines.Add(line);
                Add(item.Children, line);
            }
        }
    }
}

/// <summary>
/// The Import Data dialog: pick an export, see what is in it, choose how to treat what is already in the library,
/// and import. The library is backed up first.
/// </summary>
public partial class ImportDataViewModel : ViewModelBase
{
    private readonly ILibraryExportService _export;
    private readonly IBackupService _backups;
    private readonly ILoggerService _logger;

    public ImportDataViewModel(ILibraryExportService export, IBackupService backups)
    {
        _export = export;
        _backups = backups;
        _logger = LoggerService.ForContext<ImportDataViewModel>();
        _selectedStrategy = Strategies[0];
    }

    public static ImportStrategyOption[] Strategies { get; } =
    [
        new(ImportMergeStrategy.Skip, Loc.T("DataTransfer.SkipExisting"), Loc.T("DataTransfer.OnlyAddWhatIsNot")),
        new(ImportMergeStrategy.Merge, Loc.T("DataTransfer.UpdateExisting"), Loc.T("DataTransfer.AddWhatIsNewAnd2")),
        new(ImportMergeStrategy.Overwrite, Loc.T("DataTransfer.Replace"), Loc.T("DataTransfer.AddWhatIsNewAnd"))
    ];

    public event Action? CloseRequested;

    public event Action? Imported;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    private string? _filePath;

    /// <summary>What the file holds: when it was made, by which version, and how much of everything.</summary>
    [ObservableProperty]
    private string? _fileSummary;

    [ObservableProperty]
    private ImportStrategyOption _selectedStrategy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    private bool _isBusy;

    /// <summary>What the import did, or what went wrong; shown with the log buttons.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    private string? _resultText;

    public bool HasResult => !string.IsNullOrEmpty(ResultText);

    /// <summary>What the file holds, to tick what is imported; every line at its depth.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChoices))]
    private IReadOnlyList<ImportChoiceViewModel> _choices = [];

    public bool HasChoices => Choices.Count > 0;

    /// <summary>Tartube's "Import videos": off brings only the folders, channels and playlists.</summary>
    [ObservableProperty]
    private bool _importVideos = true;

    private bool CanImport => !IsBusy && !string.IsNullOrEmpty(FilePath) && (!HasChoices || Choices.Any(c => c.IsChosen));

    [RelayCommand]
    private void SelectAll() => ChooseAll(true);

    [RelayCommand]
    private void SelectNone() => ChooseAll(false);

    private void ChooseAll(bool chosen)
    {
        foreach (var choice in Choices)
            choice.IsChosen = chosen;
    }

    /// <summary>Reads what a file holds; refuses a file that is not an export.</summary>
    public async Task UseFileAsync(string path)
    {
        _logger.LogInformation("Import file chosen: {Path}", path);
        ResultText = null;
        var metadata = await _export.GetExportMetadataAsync(path);
        if (metadata == null)
        {
            FilePath = null;
            FileSummary = null;
            Choices = [];
            ResultText = Loc.F("DataTransfer.IsNotAJo3baExport", Path.GetFileName(path));
            _logger.LogWarning("Not an export file: {Path}", path);
            return;
        }

        ImportVideos = true;
        Choices = ImportChoiceViewModel.From(metadata.Items, () => ImportCommand.NotifyCanExecuteChanged());
        FilePath = path;
        FileSummary = Describe(metadata);
    }

    internal static string Describe(ExportMetadata metadata) =>
        Loc.Together(
            metadata.Source is not { } source ? Loc.F("DataTransfer.ExportedAt", DateText(metadata.ExportedAt))
                : metadata.ExportedAt == default ? Loc.F("DataTransfer.ExportOf", source)
                : Loc.Text($"{Loc.F("DataTransfer.ExportOf", source)} {DateText(metadata.ExportedAt)}"),
            string.IsNullOrWhiteSpace(metadata.ApplicationVersion) ? "" : Loc.F("DataTransfer.ByVersion", metadata.ApplicationVersion),
            Loc.F("DataTransfer.FormatVideosChannels", metadata.Version, metadata.VideoCount, metadata.ChannelCount),
            Loc.F("DataTransfer.ExportDetails", metadata.PlaylistCount, metadata.FolderCount, metadata.TagCount,
                metadata.CollectionCount, metadata.DownloadRuleCount, metadata.ScheduledDownloadCount));

    private static string DateText(DateTime exportedAt) => exportedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportAsync()
    {
        var path = FilePath!;
        var strategy = SelectedStrategy.Strategy;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ImportData", Path = path, Strategy = strategy });
        IsBusy = true;
        try
        {
            ResultText = Loc.T("DataTransfer.BackingUpTheLibraryFirst");
            var backup = await _backups.BackUpNowAsync();
            if (!backup.Success)
            {
                ResultText = Loc.F("DataTransfer.NothingWasImportedBecauseThe", backup.Message);
                _logger.LogWarning("Import stopped: backup failed: {Message}", backup.Message);
                return;
            }

            ResultText = Loc.T("DataTransfer.Importing");
            // Everything: also what belongs to no folder, channel or playlist
            var result = ImportVideos && Choices.All(c => c.IsChosen)
                ? await _export.ImportLibraryAsync(path, strategy)
                : await _export.ImportLibraryAsync(path, strategy,
                    new ImportSelection(Choices.Where(c => c.IsChosen).Select(c => c.Item.Key).ToHashSet(StringComparer.Ordinal), ImportVideos));
            ResultText = Summarize(result, backup.Message);
            _logger.LogInformation("Import finished: {Result}", ResultText);
            if (result.Success)
                Imported?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Import of {Path} failed", path);
            ResultText = Loc.F("DataTransfer.TheImportFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    internal static string Summarize(ImportResult result, string? backupMessage)
    {
        if (!result.Success)
            return Loc.F("DataTransfer.TheImportFailed", result.ErrorMessage);
        var s = result.Statistics;
        var text = Loc.Together(
            Loc.F("DataTransfer.ImportedSkippedUpdatedFailed", s.TotalImported, s.TotalSkipped, s.TotalUpdated, s.Failed),
            Loc.F("DataTransfer.ChannelsNewUpdatedVideosNew", s.ChannelsImported, s.ChannelsUpdated, s.VideosImported, s.VideosUpdated),
            Loc.F("DataTransfer.PlaylistsNewLibraryFoldersNew", s.PlaylistsImported, s.FoldersImported),
            Loc.F("DataTransfer.RulesNewSchedulesNew", s.DownloadRulesImported, s.SchedulesImported));
        if (result.Warnings.Count > 0)
            text = Loc.Text($"{text}\n{Loc.Join("\n", result.Warnings.Select(Loc.Shown))}");
        if (!string.IsNullOrWhiteSpace(backupMessage))
            text = Loc.Text($"{text}\n{backupMessage}");
        return text;
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();
}
