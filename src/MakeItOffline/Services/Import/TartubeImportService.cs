using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>
/// Service for importing Tartube database exports (recursive db_dict format)
/// </summary>
public partial class TartubeImportService : ITartubeImportService
{
    private MakeItOfflineDbContext _dbContext;

    internal void ChangeDatabase(MakeItOfflineDbContext context)
    {
        _dbContext.Dispose();
        _dbContext = context;
    }
    private readonly IChannelRepository _channelRepository;
    private readonly IPlaylistRepository _playlistRepository;
    private readonly IVideoRepository _videoRepository;
    private readonly TartubeDataMapper _mapper;
    private readonly ILogger<TartubeImportService>? _logger;

    public TartubeImportService(
        MakeItOfflineDbContext dbContext,
        IChannelRepository channelRepository,
        IPlaylistRepository playlistRepository,
        IVideoRepository videoRepository,
        TartubeDataMapper mapper,
        ILogger<TartubeImportService>? logger = null)
    {
        _dbContext = dbContext;
        _channelRepository = channelRepository;
        _playlistRepository = playlistRepository;
        _videoRepository = videoRepository;
        _mapper = mapper;
        _logger = logger;
    }

    public async Task<ImportResult<TartubeExportData>> LoadExportAsync(string filePath)
    {
        try
        {
            _logger?.LogInformation("Loading Tartube export from {FilePath}", filePath);

            if (!File.Exists(filePath))
            {
                return new ImportResult<TartubeExportData>
                {
                    Success = false,
                    ErrorMessage = $"File not found: {filePath}"
                };
            }

            // Offload CPU-intensive JSON deserialization to background thread
            var skipped = new List<string>();
            var export = await Task.Run(async () =>
            {
                var jsonContent = await File.ReadAllTextAsync(filePath).ConfigureAwait(false);
                return JsonSerializer.Deserialize<TartubeExport>(jsonContent, TartubeJson.Options(skipped));
            }).ConfigureAwait(false);

            if (export == null)
            {
                return new ImportResult<TartubeExportData>
                {
                    Success = false,
                    ErrorMessage = "Failed to parse JSON file"
                };
            }

            export.SkippedItems = [.. export.SkippedItems ?? [], .. skipped];
            if (export.SkippedItems.Count > 0)
                _logger?.LogWarning("{Count} items of the Tartube database could not be read: {Names}", export.SkippedItems.Count, string.Join(", ", export.SkippedItems.Take(100)));

            _logger?.LogInformation("Successfully loaded Tartube export (version {Version})", export.ScriptVersion);

            return new ImportResult<TartubeExportData>
            {
                Success = true,
                Data = new TartubeExportData { Export = export }
            };
        }
        catch (JsonException ex)
        {
            _logger?.LogError(ex, "Invalid JSON format");
            return new ImportResult<TartubeExportData>
            {
                Success = false,
                ErrorMessage = $"Invalid JSON format: {ex.Message}"
            };
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error loading file");
            return new ImportResult<TartubeExportData>
            {
                Success = false,
                ErrorMessage = $"Error loading file: {ex.Message}"
            };
        }
    }

    public async Task<ValidationResult> ValidateAsync(TartubeExportData data)
    {
        var result = new ValidationResult { IsValid = true };

        // Validate version
        if (data.Export.ScriptName != "tartube")
        {
            result.Warnings.Add($"Unknown script name: {data.Export.ScriptName}. Expected 'tartube'");
        }

        // Offload CPU-intensive tree traversal to background thread to avoid blocking UI
        var (videosWithoutUrl, missingUrlCount, invalidUrlCount) = await Task.Run(() =>
            CountValidationIssues(data.Export.DbDict)
        ).ConfigureAwait(false);

        // Add summary warnings instead of individual item warnings (performance optimization)
        if (videosWithoutUrl > 0)
        {
            result.Warnings.Add($"{videosWithoutUrl} videos have no address. The ones whose file is there are imported with it; the others are skipped");
        }
        if (missingUrlCount > 0)
        {
            result.Warnings.Add($"{missingUrlCount} channels/playlists have no URL and will be skipped during import");
        }
        if (invalidUrlCount > 0)
        {
            result.Warnings.Add($"{invalidUrlCount} items have invalid URLs and may fail during import");
        }

        return result;
    }

    /// <summary>
    /// Lightweight validation that just counts issues instead of creating individual warning messages
    /// This is much faster than creating thousands of warning strings
    /// Runs synchronously on background thread (called via Task.Run)
    /// </summary>
    private (int videosWithoutUrl, int missingUrlCount, int invalidUrlCount) CountValidationIssues(Dictionary<string, TartubeMediaObject>? dbDict)
    {
        if (dbDict == null) return (0, 0, 0);

        int videosWithoutUrl = 0;
        int missingUrlCount = 0;
        int invalidUrlCount = 0;

        foreach (var kvp in dbDict)
        {
            var obj = kvp.Value;

            // Count validation issues (don't create warning strings - performance optimization)
            if (obj.IsVideo || obj.IsChannel || obj.IsPlaylist)
            {
                if (string.IsNullOrWhiteSpace(obj.Source))
                {
                    if (obj.IsVideo)
                        videosWithoutUrl++;
                    else
                        missingUrlCount++;
                }
                else if (!_mapper.IsValidUrl(obj.Source))
                {
                    invalidUrlCount++;
                }
            }

            // Recursively count children
            if (obj.DbDict != null && obj.DbDict.Count > 0)
            {
                var (childVideos, childMissing, childInvalid) = CountValidationIssues(obj.DbDict);
                videosWithoutUrl += childVideos;
                missingUrlCount += childMissing;
                invalidUrlCount += childInvalid;
            }
        }

        return (videosWithoutUrl, missingUrlCount, invalidUrlCount);
    }

    public async Task<ImportStatistics> GetStatisticsAsync(TartubeExportData data, ImportOptions options)
    {
        var stats = new ImportStatistics();

        // Offload CPU-intensive tree traversal to background thread to avoid blocking UI
        var finder = new TartubeFileFinder(options.TartubeDownloadsPath,
            TartubeFolderTree.Build(data.Export.DbDict, options.SystemFoldersToSkip));
        await Task.Run(() =>
        {
            var downloaded = new List<TartubeVideoEntry>();
            CountMediaObjects(data.Export.DbDict, null, options, stats, downloaded);
            if (string.IsNullOrEmpty(options.TartubeDownloadsPath))
                return;

            // Looked for as the import does
            finder.Reserve(downloaded);
            stats.FilesFound = downloaded.Count(entry => finder.Find([entry]) != null);
            stats.FilesMissing = downloaded.Count - stats.FilesFound;
        }).ConfigureAwait(false);
        if (options.UseArchives)
        {
            try
            {
                stats.TotalArchiveEntries = await Task.Run(() => ArchiveEntries(data, options).Count).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                // The import says so if it cannot read them either
                _logger?.LogWarning(ex, "Failed to count what Tartube's download archives name");
            }
        }

        if (options.ImportFolders)
        {
            stats.TotalFolders = TartubeFolderTree.Build(data.Export.DbDict, options.SystemFoldersToSkip).Folders.Count;
        }

        if (options.ImportSchedules)
            stats.TotalSchedules = data.Export.Schedules?.Count ?? 0;
        if (options.ImportProfiles)
            stats.TotalProfiles = OptionsToImport(data.Export).Count();
        if (options.ImportCustomDownloads)
            stats.TotalCustomDownloads = CustomDownloadsToImport(data.Export.CustomDownloads).Count();

        _logger?.LogInformation("Preview: {Videos} videos, {Channels} channels, {Playlists} playlists",
            stats.TotalVideos, stats.TotalChannels, stats.TotalPlaylists);

        return stats;
    }

    /// <summary>
    /// Recursively count all media objects - runs synchronously on background thread (called via Task.Run)
    /// </summary>
    private static void CountMediaObjects(Dictionary<string, TartubeMediaObject>? dbDict, TartubeMediaObject? parent, ImportOptions options,
        ImportStatistics stats, List<TartubeVideoEntry> downloaded)
    {
        if (dbDict == null) return;

        foreach (var kvp in dbDict)
        {
            var obj = kvp.Value;

            if (obj.IsVideo && options.ImportVideos)
            {
                stats.TotalVideos++;

                if (options.ImportUserMarks)
                {
                    stats.CountMarks(TartubeDataMapper.MarksOf(obj));
                }

                if (obj.DlFlag == true)
                    downloaded.Add(new TartubeVideoEntry(obj, parent));
            }
            else if (obj.IsChannel)
            {
                stats.TotalChannels++;
            }
            else if (obj.IsPlaylist && options.ImportPlaylists)
            {
                stats.TotalPlaylists++;
            }

            // Recursively count children
            if (obj.DbDict != null && obj.DbDict.Count > 0)
            {
                CountMediaObjects(obj.DbDict, obj.IsContainer ? obj : parent, options, stats, downloaded);
            }
        }
    }

    public async Task<ImportResult<ImportStatistics>> ImportAsync(
        TartubeExportData data,
        ImportOptions options,
        IProgress<ImportProgress>? progress = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var stats = new ImportStatistics();
        var idMapping = new TartubeIdMapping();

        _logger?.LogInformation("Starting Tartube import - incremental commit mode");

        // NO TRANSACTION - commit each item immediately for incremental progress
        try
        {
            NoteUnreadable(data.Export, stats);
            await StoreFullPathsAsync(options);

            // Phase 1: First pass - collect all objects by type
            progress?.Report(new ImportProgress
            {
                Phase = ImportPhase.Loading,
                Current = 0,
                Total = 1,
                Message = "Analyzing import structure..."
            });

            var allChannels = new List<TartubeMediaObject>();
            var allPlaylists = new List<TartubeMediaObject>();
            var allVideos = new List<(TartubeMediaObject Video, TartubeMediaObject? Parent)>();

            // Offload CPU-intensive tree collection to background thread to avoid blocking UI
            await Task.Run(() => CollectMediaObjects(data.Export.DbDict, allChannels, allPlaylists, allVideos, null)).ConfigureAwait(false);
            var folderTree = await Task.Run(() => TartubeFolderTree.Build(data.Export.DbDict, options.SystemFoldersToSkip)).ConfigureAwait(false);

            // Deduplicate by URL to avoid tracking conflicts (same channel can appear multiple times in hierarchy)
            allChannels = allChannels
                .Where(c => !string.IsNullOrWhiteSpace(c.Source))
                .GroupBy(c => c.Source)
                .Select(g => g.First())
                .ToList();

            allPlaylists = allPlaylists
                .Where(p => !string.IsNullOrWhiteSpace(p.Source))
                .GroupBy(p => p.Source)
                .Select(g => g.First())
                .ToList();

            stats.TotalChannels = allChannels.Count;
            stats.TotalPlaylists = options.ImportPlaylists ? allPlaylists.Count : 0;
            stats.TotalVideos = options.ImportVideos ? allVideos.Count : 0;

            _logger?.LogInformation("Found {Channels} channels, {Playlists} playlists, {Videos} videos",
                stats.TotalChannels, stats.TotalPlaylists, stats.TotalVideos);

            // Phase 2: Import Channels
            progress?.Report(new ImportProgress
            {
                Phase = ImportPhase.ImportingChannels,
                Current = 0,
                Total = stats.TotalChannels,
                Message = "Importing channels..."
            });

            // Tartube folders first, so channels can be put in them
            if (options.ImportFolders)
            {
                await ImportFoldersAsync(folderTree, stats, idMapping);
            }

            await ImportChannelsAsync(allChannels, options, stats, idMapping, progress, folderTree);

            // Phase 3: Import Playlists
            if (options.ImportPlaylists)
            {
                progress?.Report(new ImportProgress
                {
                    Phase = ImportPhase.ImportingPlaylists,
                    Current = 0,
                    Total = stats.TotalPlaylists,
                    Message = "Importing playlists..."
                });

                await ImportPlaylistsAsync(allPlaylists, options, stats, idMapping, progress, folderTree);
            }

            // Phase 4: Import Videos
            if (options.ImportVideos)
            {
                progress?.Report(new ImportProgress
                {
                    Phase = ImportPhase.ImportingVideos,
                    Current = 0,
                    Total = stats.TotalVideos,
                    Message = "Importing videos..."
                });

                await ImportVideosAsync(allVideos, options, stats, idMapping, progress, folderTree);
            }

            if (options is { ImportVideos: true, ImportPlaylists: true })
            {
                await LinkPlaylistVideosAsync(allPlaylists, allVideos, stats, idMapping);
            }

            if (options.ImportFolders)
            {
                await PutInLibraryFoldersAsync(folderTree, allChannels, allPlaylists, allVideos, options, stats, idMapping);
            }

            // Last: they name channels, playlists and folders
            if (options.ImportProfiles)
                await ImportOptionsAsync(data.Export, stats, idMapping);
            if (options is { ImportCustomDownloads: true, CustomDownloads: { } known })
                ImportCustomDownloads(data.Export.CustomDownloads ?? [], known, stats, idMapping);
            if (options.ImportSchedules && data.Export.Schedules is { Count: > 0 } schedules)
                await ImportSchedulesAsync(schedules, stats, idMapping);
            if (options is { UseArchives: true, ImportVideos: true })
                await ReadArchivesAsync(data, options, stats);

            // No transaction commit needed - each item commits immediately
            stopwatch.Stop();
            stats.Duration = stopwatch.Elapsed;

            _logger?.LogInformation("Import completed: {Summary}", GetStatisticsSummary(stats));

            progress?.Report(new ImportProgress
            {
                Phase = ImportPhase.Complete,
                Current = stats.TotalImported,
                Total = stats.TotalChannels + stats.TotalPlaylists + stats.TotalVideos,
                Message = "Import complete!"
            });

            return new ImportResult<ImportStatistics>
            {
                Success = true,
                Data = stats,
                Warnings = stats.Warnings
            };
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Import failed");

            // No rollback needed - already committed items remain in database
            stopwatch.Stop();
            stats.Duration = stopwatch.Elapsed;

            return new ImportResult<ImportStatistics>
            {
                Success = false,
                ErrorMessage = $"Import failed: {ex.Message}",
                Data = stats
            };
        }
    }

    /// <summary>
    /// Recursively collect all media objects into flat lists by type
    /// Tracks parent context for videos to enable detailed logging
    /// Runs synchronously on background thread (called via Task.Run)
    /// </summary>
    private void CollectMediaObjects(
        Dictionary<string, TartubeMediaObject>? dbDict,
        List<TartubeMediaObject> channels,
        List<TartubeMediaObject> playlists,
        List<(TartubeMediaObject Video, TartubeMediaObject? Parent)> videos,
        TartubeMediaObject? parent)
    {
        if (dbDict == null) return;

        foreach (var kvp in dbDict)
        {
            var obj = kvp.Value;

            // Log container type detection for debugging
            if (!obj.IsVideo)
            {
                _logger?.LogDebug(
                    "Container detected: Type=\"{Type}\", Name=\"{Name}\", URL=\"{Url}\", " +
                    "IsChannel={IsChannel}, IsPlaylist={IsPlaylist}",
                    obj.Type, obj.Name, obj.Source,
                    obj.IsChannel, obj.IsPlaylist);
            }

            if (obj.IsChannel)
                channels.Add(obj);
            else if (obj.IsPlaylist)
                playlists.Add(obj);
            else if (obj.IsVideo)
                videos.Add((obj, parent));

            // Recursively process children (use current object as parent if it's a container)
            if (obj.DbDict != null && obj.DbDict.Count > 0)
            {
                var nextParent = obj.IsContainer ? obj : parent;
                CollectMediaObjects(obj.DbDict, channels, playlists, videos, nextParent);
            }
        }
    }

    private async Task ImportChannelsAsync(
        List<TartubeMediaObject> channels,
        ImportOptions options,
        ImportStatistics stats,
        TartubeIdMapping idMapping,
        IProgress<ImportProgress>? progress,
        TartubeFolderTree? folders = null)
    {
        int current = 0;

        foreach (var tartubeChannel in channels)
        {
            current++;
            progress?.Report(new ImportProgress
            {
                Phase = ImportPhase.ImportingChannels,
                Current = current,
                Total = stats.TotalChannels,
                Message = $"Importing channel: {tartubeChannel.Nickname ?? tartubeChannel.Name}"
            });

            try
            {
                if (string.IsNullOrWhiteSpace(tartubeChannel.Source))
                {
                    stats.SkippedChannels++;
                    _logger?.LogWarning(
                        "Skipping channel {ChannelId} ({ChannelName}): No URL available",
                        tartubeChannel.DbId,
                        tartubeChannel.Nickname ?? tartubeChannel.Name);
                    continue;
                }

                var resolved = TartubeDataMapper.ResolveContainerFolder(
                    tartubeChannel,
                    options.TartubeDownloadsPath,
                    folders,
                    folders?.DiskParentsOf(tartubeChannel));
                LogContainerDestination("channel", tartubeChannel, resolved);

                // Check for duplicates
                var existing = await _channelRepository.GetByUrlAsync(tartubeChannel.Source);
                if (existing != null)
                {
                    if (options.SkipDuplicates)
                    {
                        stats.SkippedChannels++;
                        idMapping.AddChannelMapping(tartubeChannel.DbId, existing.Id);
                        // A channel imported before folders were stored still needs its Tartube folder;
                        // never overwrite a download folder the user already set.
                        if (string.IsNullOrWhiteSpace(existing.DownloadFolder) && resolved.Folder is { } skippedFolder)
                        {
                            existing.DownloadFolder = skippedFolder;
                            await _channelRepository.UpdateAsync(existing);
                            CountCustomDestination(stats, resolved);
                            _logger?.LogInformation("Stored Tartube folder for existing channel {Name}: {Folder} ({Kind})", existing.Name, skippedFolder, resolved.Kind);
                        }
                        _logger?.LogDebug("Skipping duplicate channel: {Name}", tartubeChannel.Name);
                        continue;
                    }

                    // Update existing channel (never overwrite a user-set DownloadFolder)
                    existing.Name = tartubeChannel.Nickname ?? tartubeChannel.Name ?? existing.Name;
                    if (string.IsNullOrWhiteSpace(existing.DownloadFolder) && resolved.Folder is { } updatedFolder)
                    {
                        existing.DownloadFolder = updatedFolder;
                        CountCustomDestination(stats, resolved);
                    }
                    if (options.MarkChannelsAsSubscribed)
                    {
                        existing.IsSubscribed = true;
                    }

                    await _channelRepository.UpdateAsync(existing);
                    idMapping.AddChannelMapping(tartubeChannel.DbId, existing.Id);
                    stats.UpdatedChannels++;
                    _logger?.LogDebug("Updated existing channel: {Name} (ID: {Id})", existing.Name, existing.Id);
                    continue;
                }

                // Map and add new channel
                var channel = _mapper.MapChannel(tartubeChannel, options.TartubeDownloadsPath, folders?.DiskParentsOf(tartubeChannel), folders);
                CountCustomDestination(stats, resolved);
                if (options.MarkChannelsAsSubscribed)
                {
                    channel.IsSubscribed = true;
                }

                var addedChannel = await _channelRepository.AddAsync(channel);
                idMapping.AddChannelMapping(tartubeChannel.DbId, addedChannel.Id);
                stats.ImportedChannels++;

                _logger?.LogDebug("Imported channel: {Name} (ID: {Id})", channel.Name, addedChannel.Id);
            }
            catch (Exception ex)
            {
                stats.FailedChannels++;
                stats.Errors.Add($"Failed to import channel {tartubeChannel.DbId}: {ex.Message}");
                _logger?.LogError(ex, "Failed to import channel {Name}", tartubeChannel.Name);
            }
        }
    }

    private async Task ImportPlaylistsAsync(
        List<TartubeMediaObject> playlists,
        ImportOptions options,
        ImportStatistics stats,
        TartubeIdMapping idMapping,
        IProgress<ImportProgress>? progress,
        TartubeFolderTree? folders = null)
    {
        int current = 0;

        foreach (var tartubePlaylist in playlists)
        {
            current++;
            progress?.Report(new ImportProgress
            {
                Phase = ImportPhase.ImportingPlaylists,
                Current = current,
                Total = stats.TotalPlaylists,
                Message = $"Importing playlist: {tartubePlaylist.Nickname ?? tartubePlaylist.Name}"
            });

            try
            {
                if (string.IsNullOrWhiteSpace(tartubePlaylist.Source))
                {
                    stats.SkippedPlaylists++;
                    _logger?.LogWarning(
                        "Skipping playlist {PlaylistId} ({PlaylistName}): No URL available",
                        tartubePlaylist.DbId,
                        tartubePlaylist.Nickname ?? tartubePlaylist.Name);
                    continue;
                }

                var resolved = TartubeDataMapper.ResolveContainerFolder(
                    tartubePlaylist,
                    options.TartubeDownloadsPath,
                    folders,
                    folders?.DiskParentsOf(tartubePlaylist));
                LogContainerDestination("playlist", tartubePlaylist, resolved);

                // Check for duplicates
                var existing = await _playlistRepository.GetByUrlAsync(tartubePlaylist.Source);
                if (existing != null)
                {
                    if (options.SkipDuplicates)
                    {
                        stats.SkippedPlaylists++;
                        idMapping.AddPlaylistMapping(tartubePlaylist.DbId, existing.Id);
                        if (string.IsNullOrWhiteSpace(existing.DownloadFolder) && resolved.Folder is { } skippedFolder)
                        {
                            existing.DownloadFolder = skippedFolder;
                            await _playlistRepository.UpdateAsync(existing);
                            CountCustomDestination(stats, resolved);
                            _logger?.LogInformation("Stored Tartube folder for existing playlist {Name}: {Folder} ({Kind})", existing.Name, skippedFolder, resolved.Kind);
                        }
                        _logger?.LogDebug("Skipping duplicate playlist: {Name}", tartubePlaylist.Name);
                        continue;
                    }

                    // Update existing playlist (never overwrite a user-set DownloadFolder)
                    existing.Name = tartubePlaylist.Nickname ?? tartubePlaylist.Name ?? existing.Name;
                    if (string.IsNullOrWhiteSpace(existing.DownloadFolder) && resolved.Folder is { } updatedFolder)
                    {
                        existing.DownloadFolder = updatedFolder;
                        CountCustomDestination(stats, resolved);
                    }
                    existing.IsSubscribed = true; // Re-imported playlists are subscribed

                    await _playlistRepository.UpdateAsync(existing);
                    idMapping.AddPlaylistMapping(tartubePlaylist.DbId, existing.Id);
                    stats.UpdatedPlaylists++;
                    _logger?.LogDebug("Updated existing playlist: {Name} (ID: {Id})", existing.Name, existing.Id);
                    continue;
                }

                // Map and add new playlist
                var playlist = _mapper.MapPlaylist(tartubePlaylist, options.TartubeDownloadsPath, folders?.DiskParentsOf(tartubePlaylist), folders);
                CountCustomDestination(stats, resolved);

                var addedPlaylist = await _playlistRepository.AddAsync(playlist);
                idMapping.AddPlaylistMapping(tartubePlaylist.DbId, addedPlaylist.Id);
                stats.ImportedPlaylists++;

                _logger?.LogDebug("Imported playlist: {Name} (ID: {Id})", playlist.Name, addedPlaylist.Id);
            }
            catch (Exception ex)
            {
                stats.FailedPlaylists++;
                stats.Errors.Add($"Failed to import playlist {tartubePlaylist.DbId}: {ex.Message}");
                _logger?.LogError(ex, "Failed to import playlist {Name}", tartubePlaylist.Name);
            }
        }
    }

    private void LogContainerDestination(string containerType, TartubeMediaObject container, TartubeResolvedDestination resolved)
    {
        var label = container.Nickname ?? container.Name;
        if (!string.IsNullOrEmpty(resolved.FallbackReason))
        {
            _logger?.LogWarning(
                "Tartube {Type} {Name} (dbid {DbId}): {Reason}; falling back to folder-tree destination {Folder}",
                containerType, label, container.DbId, resolved.FallbackReason, resolved.Folder ?? "(none)");
            return;
        }

        switch (resolved.Kind)
        {
            case TartubeDestinationKind.ExternalDirectory:
                _logger?.LogInformation(
                    "Tartube {Type} {Name} (dbid {DbId}): using external_dir {Folder}",
                    containerType, label, container.DbId, resolved.Folder);
                break;
            case TartubeDestinationKind.AlternativeContainer:
                _logger?.LogInformation(
                    "Tartube {Type} {Name} (dbid {DbId}): using alternative destination master_dbid {MasterDbId} -> {Folder}",
                    containerType, label, container.DbId, resolved.ResolvedMasterDbId, resolved.Folder);
                break;
            case TartubeDestinationKind.FolderTree:
                _logger?.LogDebug(
                    "Tartube {Type} {Name} (dbid {DbId}): using folder-tree destination {Folder}",
                    containerType, label, container.DbId, resolved.Folder);
                break;
        }
    }

    private static void CountCustomDestination(ImportStatistics stats, TartubeResolvedDestination resolved)
    {
        switch (resolved.Kind)
        {
            case TartubeDestinationKind.ExternalDirectory:
                stats.ExternalDownloadFolders++;
                break;
            case TartubeDestinationKind.AlternativeContainer:
                stats.AlternativeDownloadFolders++;
                break;
        }
    }

    public async Task<ImportResult<ImportStatistics>> ImportFromDirectoryAsync(
        string directoryPath,
        ImportOptions options,
        IProgress<ImportProgress>? progress = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var stats = new ImportStatistics();

        _logger?.LogInformation("Starting memory-efficient directory import from: {Path}", directoryPath);

        try
        {
            if (!Directory.Exists(directoryPath))
            {
                return new ImportResult<ImportStatistics>
                {
                    Success = false,
                    ErrorMessage = $"Directory not found: {directoryPath}"
                };
            }

            // Get all JSON files
            var jsonFiles = Directory.GetFiles(directoryPath, "*.json")
                .Where(f => !Path.GetFileName(f).StartsWith("_"))  // Skip orphans file
                .ToArray();

            if (jsonFiles.Length == 0)
            {
                return new ImportResult<ImportStatistics>
                {
                    Success = false,
                    ErrorMessage = $"No JSON files found in directory: {directoryPath}"
                };
            }

            _logger?.LogInformation("Found {Count} channel files to import", jsonFiles.Length);
            await StoreFullPathsAsync(options);

            // Process each channel file individually (memory efficient - only one channel in memory at a time)
            for (int i = 0; i < jsonFiles.Length; i++)
            {
                var filePath = jsonFiles[i];
                var fileName = Path.GetFileName(filePath);

                progress?.Report(new ImportProgress
                {
                    Phase = ImportPhase.Importing,
                    Current = i + 1,
                    Total = jsonFiles.Length,
                    Message = $"Importing channel file {i + 1}/{jsonFiles.Length}: {fileName}"
                });

                try
                {
                    _logger?.LogInformation("Processing channel file {Index}/{Total}: {File}",
                        i + 1, jsonFiles.Length, fileName);

                    // Load this channel file (only one channel in memory)
                    var channelResult = await LoadExportAsync(filePath);
                    if (!channelResult.Success || channelResult.Data == null)
                    {
                        _logger?.LogError("Failed to load channel file {File}: {Error}",
                            fileName, channelResult.ErrorMessage);
                        stats.Errors.Add($"Failed to load {fileName}: {channelResult.ErrorMessage}");
                        continue;
                    }

                    NoteUnreadable(channelResult.Data.Export, stats);

                    // Import this channel using existing ImportAsync method
                    var idMapping = new TartubeIdMapping();  // Fresh mapping for each channel
                    var channelData = channelResult.Data;

                    // Collect objects for this channel
                    var allChannels = new List<TartubeMediaObject>();
                    var allPlaylists = new List<TartubeMediaObject>();
                    var allVideos = new List<(TartubeMediaObject Video, TartubeMediaObject? Parent)>();

                    await Task.Run(() => CollectMediaObjects(
                        channelData.Export.DbDict,
                        allChannels,
                        allPlaylists,
                        allVideos,
                        null)).ConfigureAwait(false);
                    var folderTree = TartubeFolderTree.Build(channelData.Export.DbDict, options.SystemFoldersToSkip);
                    if (options.ImportFolders)
                    {
                        await ImportFoldersAsync(folderTree, stats, idMapping);
                    }

                    // Deduplicate by URL to avoid tracking conflicts
                    allChannels = allChannels
                        .Where(c => !string.IsNullOrWhiteSpace(c.Source))
                        .GroupBy(c => c.Source)
                        .Select(g => g.First())
                        .ToList();

                    allPlaylists = allPlaylists
                        .Where(p => !string.IsNullOrWhiteSpace(p.Source))
                        .GroupBy(p => p.Source)
                        .Select(g => g.First())
                        .ToList();

                    // Update totals
                    stats.TotalChannels += allChannels.Count;
                    stats.TotalPlaylists += options.ImportPlaylists ? allPlaylists.Count : 0;
                    stats.TotalVideos += options.ImportVideos ? allVideos.Count : 0;

                    // Import channel
                    if (allChannels.Count > 0)
                    {
                        await ImportChannelsAsync(allChannels, options, stats, idMapping, null, folderTree);
                    }

                    // Import playlists
                    if (options.ImportPlaylists && allPlaylists.Count > 0)
                    {
                        await ImportPlaylistsAsync(allPlaylists, options, stats, idMapping, null, folderTree);
                    }

                    // Import videos
                    if (options.ImportVideos && allVideos.Count > 0)
                    {
                        await ImportVideosAsync(allVideos, options, stats, idMapping, null, folderTree);
                    }

                    if (options.ImportFolders)
                    {
                        await PutInLibraryFoldersAsync(folderTree, allChannels, allPlaylists, allVideos, options, stats, idMapping);
                    }

                    // Free memory by clearing channel data
                    allChannels.Clear();
                    allPlaylists.Clear();
                    allVideos.Clear();

                    // Force garbage collection after each channel to reclaim memory
                    if (i % 10 == 0)  // Every 10 channels
                    {
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                    }

                    _logger?.LogInformation(
                        "Completed channel file {Index}/{Total}: {Channels} channels, {Playlists} playlists, {Videos} videos",
                        i + 1, jsonFiles.Length,
                        allChannels.Count, allPlaylists.Count, allVideos.Count);
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "Error processing channel file: {File}", fileName);
                    stats.Errors.Add($"Error processing {fileName}: {ex.Message}");
                }
            }

            stopwatch.Stop();
            stats.Duration = stopwatch.Elapsed;

            _logger?.LogInformation("Directory import completed: {Summary}", GetStatisticsSummary(stats));

            progress?.Report(new ImportProgress
            {
                Phase = ImportPhase.Complete,
                Current = jsonFiles.Length,
                Total = jsonFiles.Length,
                Message = "Import complete!"
            });

            return new ImportResult<ImportStatistics>
            {
                Success = true,
                Data = stats
            };
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Directory import failed");

            stopwatch.Stop();
            stats.Duration = stopwatch.Elapsed;

            return new ImportResult<ImportStatistics>
            {
                Success = false,
                ErrorMessage = $"Import failed: {ex.Message}",
                Data = stats
            };
        }
    }

    private string GetStatisticsSummary(ImportStatistics stats)
    {
        var totalImported = stats.ImportedChannels + stats.ImportedPlaylists + stats.ImportedVideos;
        var totalSkipped = stats.SkippedChannels + stats.SkippedPlaylists + stats.SkippedVideos;
        var totalFailed = stats.FailedChannels + stats.FailedPlaylists + stats.FailedVideos;
        var customDest = stats.TotalCustomDownloadFolders > 0
            ? $" | Custom destinations: {stats.TotalCustomDownloadFolders} ({stats.ExternalDownloadFolders} external, {stats.AlternativeDownloadFolders} alternative)"
            : string.Empty;

        return $"Imported: {totalImported} ({stats.ImportedChannels} channels, {stats.ImportedPlaylists} playlists, {stats.ImportedVideos} videos) | " +
               FormattableString.Invariant($"Skipped: {totalSkipped} | Failed: {totalFailed}{customDest} | Duration: {stats.Duration.TotalSeconds:F1}s");
    }
}
