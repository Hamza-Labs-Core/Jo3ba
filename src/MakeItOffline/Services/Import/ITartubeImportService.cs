using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>
/// Service for importing Tartube database exports
/// </summary>
public interface ITartubeImportService
{
    /// <summary>
    /// Load and parse Tartube JSON export file
    /// </summary>
    /// <param name="filePath">Path to JSON export file</param>
    /// <returns>Loaded Tartube export data</returns>
    Task<ImportResult<TartubeExportData>> LoadExportAsync(string filePath);

    /// <summary>
    /// Validate Tartube export data before import
    /// </summary>
    /// <param name="data">Export data to validate</param>
    /// <returns>Validation result</returns>
    Task<ValidationResult> ValidateAsync(TartubeExportData data);

    /// <summary>
    /// Get statistics about what will be imported
    /// </summary>
    /// <param name="data">Export data</param>
    /// <param name="options">Import options</param>
    /// <returns>Import statistics</returns>
    Task<ImportStatistics> GetStatisticsAsync(TartubeExportData data, ImportOptions options);

    /// <summary>
    /// Import Tartube data into Jo3ba database
    /// </summary>
    /// <param name="data">Export data to import</param>
    /// <param name="options">Import options</param>
    /// <param name="progress">Progress reporter (optional)</param>
    /// <returns>Import result with statistics</returns>
    Task<ImportResult<ImportStatistics>> ImportAsync(
        TartubeExportData data,
        ImportOptions options,
        IProgress<ImportProgress>? progress = null);

    /// <summary>
    /// Import from directory of per-channel JSON files (memory efficient)
    /// Each file contains one channel with all its playlists and videos
    /// </summary>
    /// <param name="directoryPath">Path to directory containing channel JSON files</param>
    /// <param name="options">Import options</param>
    /// <param name="progress">Progress reporter (optional)</param>
    /// <returns>Import result with statistics</returns>
    Task<ImportResult<ImportStatistics>> ImportFromDirectoryAsync(
        string directoryPath,
        ImportOptions options,
        IProgress<ImportProgress>? progress = null);
}

/// <summary>
/// Wrapper for Tartube export data
/// </summary>
public class TartubeExportData
{
    public required Models.Import.TartubeExport Export { get; set; }
}

/// <summary>
/// Options for configuring the import process
/// </summary>
public class ImportOptions
{
    /// <summary>
    /// Path to Tartube downloads directory (to locate video files)
    /// </summary>
    public string? TartubeDownloadsPath { get; set; }

    /// <summary>
    /// The app's download folder before the import, which paths of the library that are not full paths are in; null when
    /// it is not known, then they are in Tartube's.
    /// </summary>
    public string? DownloadFolder { get; set; }

    /// <summary>
    /// If true, channels/playlists/videos that already exist (by URL) are kept as they are; only what a video lacks
    /// (description, uploader, file, timestamps) is filled in.
    /// If false, update existing entries with new data
    /// </summary>
    public bool SkipDuplicates { get; set; } = true;

    /// <summary>
    /// If true, re-scan file paths for ALL existing videos (useful if files were moved)
    /// This will update FilePath, ThumbnailFilePath, InfoJsonPath, and Status
    /// Works independently of SkipDuplicates - always re-scans existing videos
    /// </summary>
    public bool RescanFilePaths { get; set; } = false;

    /// <summary>
    /// If true, mark all imported channels as subscribed
    /// </summary>
    public bool MarkChannelsAsSubscribed { get; set; } = true;

    /// <summary>
    /// If true, import playlists
    /// </summary>
    public bool ImportPlaylists { get; set; } = true;

    /// <summary>
    /// If true, import videos
    /// </summary>
    public bool ImportVideos { get; set; } = true;

    /// <summary>
    /// If true, Tartube's folders become library folders, with their channels, playlists and videos in them.
    /// Library folders group things inside the app; files on disk are not moved.
    /// </summary>
    public bool ImportFolders { get; set; } = true;

    /// <summary>If true, Tartube's scheduled downloads become schedules, switched off.</summary>
    public bool ImportSchedules { get; set; } = true;

    /// <summary>If true, Tartube's download options become download profiles, given to what they were applied to.</summary>
    public bool ImportProfiles { get; set; } = true;

    /// <summary>If true, Tartube's custom downloads become custom downloads, and its schedules run them.</summary>
    public bool ImportCustomDownloads { get; set; } = true;

    /// <summary>
    /// If true, what Tartube's download archives name is not downloaded again: it goes in the archive of Jo3ba, which is
    /// switched on. Only together with <see cref="ImportVideos"/>, or videos the library lacks could not be downloaded.
    /// </summary>
    public bool UseArchives { get; set; } = true;

    /// <summary>The custom downloads in Settings before the import; null when there are no settings to add to.</summary>
    public IReadOnlyList<CustomDownload>? CustomDownloads { get; set; }

    /// <summary>
    /// Tartube's own folders that are not imported: they are virtual or hold copies of videos kept elsewhere.
    /// </summary>
    public HashSet<string> SystemFoldersToSkip { get; set; } = new(TartubeFolderTree.DefaultSystemFolders, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// If true, keep Tartube's favourite, bookmark, waiting (watch later), archive and new marks. A video gets them once:
    /// importing again leaves them as they were changed in Jo3ba since.
    /// </summary>
    public bool ImportUserMarks { get; set; } = true;
}

/// <summary>
/// Tartube marks that a video carries into Jo3ba.
/// </summary>
[Flags]
public enum ImportedMarks
{
    None = 0,
    Favorite = 1,
    Bookmark = 2,
    WatchLater = 4,
    Archived = 8,
    New = 16
}

/// <summary>
/// Result of an import operation
/// </summary>
public class ImportResult<T>
{
    public bool Success { get; set; }
    public T? Data { get; set; }
    public string? ErrorMessage { get; set; }
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// Validation result
/// </summary>
public class ValidationResult
{
    public bool IsValid { get; set; }
    public List<string> Errors { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// Statistics about what will be / was imported
/// </summary>
public class ImportStatistics
{
    public int TotalChannels { get; set; }
    public int ImportedChannels { get; set; }
    public int UpdatedChannels { get; set; }
    public int SkippedChannels { get; set; }
    public int FailedChannels { get; set; }

    public int TotalPlaylists { get; set; }
    public int ImportedPlaylists { get; set; }
    public int UpdatedPlaylists { get; set; }
    public int SkippedPlaylists { get; set; }
    public int FailedPlaylists { get; set; }

    public int TotalVideos { get; set; }
    public int ImportedVideos { get; set; }
    public int UpdatedVideos { get; set; }
    public int SkippedVideos { get; set; }
    public int FailedVideos { get; set; }

    /// <summary>What names the items of Tartube's database that could not be read and were skipped.</summary>
    public List<string> UnreadableItems { get; } = new();

    /// <summary>Tartube folders to import as library folders (system folders not counted).</summary>
    public int TotalFolders { get; set; }

    /// <summary>Library folders made from Tartube folders.</summary>
    public int ImportedFolders { get; set; }

    /// <summary>Tartube folders that matched a library folder made by an earlier import.</summary>
    public int SkippedFolders { get; set; }

    public int FailedFolders { get; set; }

    /// <summary>Tartube's scheduled downloads.</summary>
    public int TotalSchedules { get; set; }

    /// <summary>Schedules made from them; one with several times in its timetable makes several.</summary>
    public int ImportedSchedules { get; set; }

    /// <summary>Those left out: a schedule has their name, or nothing they check is in the library.</summary>
    public int SkippedSchedules { get; set; }

    /// <summary>Tartube's sets of download options that something uses, and the others that were changed.</summary>
    public int TotalProfiles { get; set; }

    /// <summary>Download profiles made from them; sets that download the same way share one.</summary>
    public int ImportedProfiles { get; set; }

    /// <summary>Tartube's custom downloads that do more than a usual download.</summary>
    public int TotalCustomDownloads { get; set; }

    /// <summary>Custom downloads made from them, to add to Settings.</summary>
    public List<CustomDownload> NewCustomDownloads { get; } = [];

    public int ImportedCustomDownloads => NewCustomDownloads.Count;

    /// <summary>Videos that Tartube's download archives name.</summary>
    public int TotalArchiveEntries { get; set; }

    /// <summary>Those to put in the archive of Jo3ba.</summary>
    public List<string> NewArchiveEntries { get; } = [];

    /// <summary>Videos that are not downloaded again since this import.</summary>
    public int UsedArchiveEntries { get; set; }

    /// <summary>Channels, playlists and videos put in a library folder by the import.</summary>
    public int ItemsPutInFolders { get; set; }

    /// <summary>Channels and playlists whose download folder came from Tartube's external_dir.</summary>
    public int ExternalDownloadFolders { get; set; }

    /// <summary>Channels and playlists whose download folder came from Tartube's alternative destination (master_dbid).</summary>
    public int AlternativeDownloadFolders { get; set; }

    /// <summary>Total containers using a custom Tartube download destination (external_dir or master_dbid).</summary>
    public int TotalCustomDownloadFolders => ExternalDownloadFolders + AlternativeDownloadFolders;

    public int FilesFound { get; set; }
    public int FilesMissing { get; set; }
    public int FilesRescanned { get; set; }

    public int RelationshipsCreated { get; set; }

    /// <summary>Videos that carry Tartube's favourite mark into the library.</summary>
    public int MarkedFavorites { get; set; }

    /// <summary>Videos that carry Tartube's bookmark into the library.</summary>
    public int MarkedBookmarks { get; set; }

    /// <summary>Videos that carry Tartube's waiting mark into the watch-later list.</summary>
    public int MarkedWatchLater { get; set; }

    /// <summary>Videos that carry Tartube's archive mark into the library.</summary>
    public int MarkedArchived { get; set; }

    /// <summary>Newly imported videos that are new in Tartube.</summary>
    public int MarkedNew { get; set; }

    /// <summary>All marks kept.</summary>
    public int TotalMarked => MarkedFavorites + MarkedBookmarks + MarkedWatchLater + MarkedArchived + MarkedNew;

    /// <summary>"1 favourite, 2 bookmarks, 3 watch later, 4 archived, 5 new", or "none".</summary>
    public string MarkedVideosSummary => TotalMarked == 0
        ? Loc.T("ImportWizard.NoMarks")
        : Loc.F("ImportWizard.Marks", MarkedFavorites, MarkedBookmarks, MarkedWatchLater, MarkedArchived, MarkedNew);

    /// <summary>Counts the marks one video carries.</summary>
    public void CountMarks(ImportedMarks marks)
    {
        if (marks.HasFlag(ImportedMarks.Favorite)) MarkedFavorites++;
        if (marks.HasFlag(ImportedMarks.Bookmark)) MarkedBookmarks++;
        if (marks.HasFlag(ImportedMarks.WatchLater)) MarkedWatchLater++;
        if (marks.HasFlag(ImportedMarks.Archived)) MarkedArchived++;
        if (marks.HasFlag(ImportedMarks.New)) MarkedNew++;
    }

    public List<string> Warnings { get; set; } = new();
    public List<string> Errors { get; set; } = new();

    public TimeSpan Duration { get; set; }

    /// <summary>
    /// Total number of items imported (channels + playlists + videos)
    /// </summary>
    public int TotalImported => ImportedChannels + ImportedPlaylists + ImportedVideos;

    /// <summary>
    /// Total number of items updated
    /// </summary>
    public int TotalUpdated => UpdatedChannels + UpdatedPlaylists + UpdatedVideos;
}

/// <summary>
/// Progress update during import
/// </summary>
public class ImportProgress
{
    public ImportPhase Phase { get; set; }
    public int Current { get; set; }
    public int Total { get; set; }
    public string? Message { get; set; }
    public double PercentComplete => Total > 0 ? (double)Current / Total * 100 : 0;
}

/// <summary>
/// Phases of the import process
/// </summary>
public enum ImportPhase
{
    NotStarted,
    Loading,
    Validating,
    Importing,
    ImportingChannels,
    ImportingPlaylists,
    ImportingVideos,
    CreatingRelationships,
    Complete
}
