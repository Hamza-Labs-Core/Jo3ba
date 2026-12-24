using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services.Import;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service interface for exporting and importing the video library
/// </summary>
public interface ILibraryExportService
{
    /// <summary>What stands between the columns when an export is written as CSV: the choice in Settings.</summary>
    CsvSeparator CsvSeparator => CsvSeparator.Comma;

    /// <summary>
    /// Export the entire library to a JSON file
    /// </summary>
    /// <param name="filePath">Path where the export JSON file will be saved</param>
    /// <param name="includeSettings">Whether to include application settings in the export</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>True if export succeeded, false otherwise</returns>
    Task<bool> ExportLibraryAsync(string filePath, bool includeSettings = true, CancellationToken cancellationToken = default);

    /// <summary>
    /// Export the library to a stream (for testing or custom scenarios)
    /// </summary>
    /// <param name="stream">Stream to write the export data to</param>
    /// <param name="includeSettings">Whether to include application settings in the export</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>The export data that was written</returns>
    Task<LibraryExport> ExportLibraryToStreamAsync(Stream stream, bool includeSettings = true, CancellationToken cancellationToken = default);

    /// <summary>
    /// Export one library folder on its own (its subfolders, channels, playlists and videos; see
    /// <see cref="LibraryFolderExport"/>) in the usual format, so Import Data reads it. Never settings or site logins.
    /// </summary>
    /// <param name="folderId">The library folder</param>
    /// <param name="stream">Stream to write the export data to</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>The export data that was written</returns>
    /// <exception cref="System.InvalidOperationException">There is no such library folder.</exception>
    Task<LibraryExport> ExportFolderToStreamAsync(int folderId, Stream stream, CancellationToken cancellationToken = default);

    /// <summary>
    /// Export one channel on its own (its videos and playlists; see <see cref="LibraryFolderExport.ForChannel"/>) in the
    /// usual format, so Import Data reads it. Never rules, schedules, settings or site logins.
    /// </summary>
    /// <exception cref="System.InvalidOperationException">There is no such channel.</exception>
    Task<LibraryExport> ExportChannelToStreamAsync(int channelId, Stream stream, CancellationToken cancellationToken = default);

    /// <summary>
    /// Export one playlist on its own (its videos; see <see cref="LibraryFolderExport.ForPlaylist"/>) in the usual
    /// format, so Import Data reads it. Never rules, schedules, settings or site logins.
    /// </summary>
    /// <exception cref="System.InvalidOperationException">There is no such playlist.</exception>
    Task<LibraryExport> ExportPlaylistToStreamAsync(int playlistId, Stream stream, CancellationToken cancellationToken = default);

    /// <summary>
    /// Export several library folders, channels and playlists together (see <see cref="LibraryFolderExport.ForSelection"/>)
    /// in the usual format, so Import Data reads it. Never rules, schedules, settings or site logins.
    /// </summary>
    /// <exception cref="System.InvalidOperationException">None of them is in the library.</exception>
    Task<LibraryExport> ExportSelectionToStreamAsync(IReadOnlyCollection<int> folderIds, IReadOnlyCollection<int> channelIds,
        IReadOnlyCollection<int> playlistIds, Stream stream, CancellationToken cancellationToken = default);

    /// <summary>
    /// Export videos on their own (see <see cref="LibraryFolderExport.ForVideos"/>) in the usual format, so Import Data
    /// reads it. Never rules, schedules, settings or site logins.
    /// </summary>
    /// <param name="urls">The addresses of the videos</param>
    /// <param name="name">The name of the view they are in</param>
    Task<LibraryExport> ExportVideosToStreamAsync(IReadOnlyCollection<string> urls, string name, Stream stream, CancellationToken cancellationToken = default);

    /// <summary>
    /// Import a library from an export: this app's JSON, CSV or address list, or an export of Tartube (JSON, CSV or text)
    /// </summary>
    /// <param name="filePath">Path to the export file</param>
    /// <param name="mergeStrategy">Strategy for handling conflicts with existing data</param>
    /// <param name="importSettings">Whether to import application settings</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Result of the import operation with statistics</returns>
    Task<ImportResult> ImportLibraryAsync(
        string filePath,
        ImportMergeStrategy mergeStrategy = ImportMergeStrategy.Skip,
        bool importSettings = false,
        CancellationToken cancellationToken = default);

    /// <summary>Import only what was chosen of a file (see <see cref="ExportMetadata.Items"/>).</summary>
    /// <param name="filePath">Path to the export file</param>
    /// <param name="mergeStrategy">Strategy for handling conflicts with existing data</param>
    /// <param name="selection">The chosen library folders, channels and playlists</param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task<ImportResult> ImportLibraryAsync(
        string filePath,
        ImportMergeStrategy mergeStrategy,
        ImportSelection selection,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Import a library from a stream (for testing or custom scenarios)
    /// </summary>
    /// <param name="stream">Stream containing the export JSON data</param>
    /// <param name="mergeStrategy">Strategy for handling conflicts with existing data</param>
    /// <param name="importSettings">Whether to import application settings</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Result of the import operation with statistics</returns>
    Task<ImportResult> ImportLibraryFromStreamAsync(
        Stream stream,
        ImportMergeStrategy mergeStrategy = ImportMergeStrategy.Skip,
        bool importSettings = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validate an export file without importing it
    /// </summary>
    /// <param name="filePath">Path to the export JSON file</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>True if the file is a valid export, false otherwise</returns>
    Task<bool> ValidateExportFileAsync(string filePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Get metadata from an export file without importing it
    /// </summary>
    /// <param name="filePath">Path to the export JSON file</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Export metadata or null if file is invalid</returns>
    Task<ExportMetadata?> GetExportMetadataAsync(string filePath, CancellationToken cancellationToken = default);
}
