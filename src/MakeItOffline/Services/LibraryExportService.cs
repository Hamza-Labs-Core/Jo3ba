using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services.Import;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for exporting and importing the video library
/// Handles serialization, deserialization, and merge strategies
/// </summary>
public class LibraryExportService : ILibraryExportService
{
    private readonly IVideoRepository _videoRepository;
    private readonly IChannelRepository _channelRepository;
    private readonly IPlaylistRepository _playlistRepository;
    private readonly ITagRepository _tagRepository;
    private readonly ICollectionRepository _collectionRepository;
    private readonly IProfileRepository _profileRepository;
    private readonly AppSettings _settings;
    private readonly ILoggerService _logger;
    private readonly IDbContextFactory<MakeItOfflineDbContext>? _contextFactory;

    /// <summary>The format this version writes. 1.0 files (and the old Export Data files) are still read.</summary>
    public const string CurrentVersion = "2.0";

    /// <summary>"jo3ba-export-2026-12-01-093000.json"</summary>
    public static string GetDefaultExportFileName() => FormattableString.Invariant($"jo3ba-export-{DateTime.Now:yyyy-MM-dd-HHmmss}.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public LibraryExportService(
        IVideoRepository videoRepository,
        IChannelRepository channelRepository,
        IPlaylistRepository playlistRepository,
        ITagRepository tagRepository,
        ICollectionRepository collectionRepository,
        IProfileRepository profileRepository,
        AppSettings settings,
        ILoggerService logger,
        IDbContextFactory<MakeItOfflineDbContext>? contextFactory = null)
    {
        _contextFactory = contextFactory;
        _videoRepository = videoRepository ?? throw new ArgumentNullException(nameof(videoRepository));
        _channelRepository = channelRepository ?? throw new ArgumentNullException(nameof(channelRepository));
        _playlistRepository = playlistRepository ?? throw new ArgumentNullException(nameof(playlistRepository));
        _tagRepository = tagRepository ?? throw new ArgumentNullException(nameof(tagRepository));
        _collectionRepository = collectionRepository ?? throw new ArgumentNullException(nameof(collectionRepository));
        _profileRepository = profileRepository ?? throw new ArgumentNullException(nameof(profileRepository));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public CsvSeparator CsvSeparator => _settings.CsvSeparator;

    public async Task<bool> ExportLibraryAsync(string filePath, bool includeSettings = true, CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation("Starting library export to {FilePath}", filePath);

            // Ensure directory exists
            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await WholeFile.WriteAsync(filePath, stream => ExportLibraryToStreamAsync(stream, includeSettings, cancellationToken));

            _logger.LogInformation("Library export completed successfully to {FilePath}", filePath);
            return true;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Library export was cancelled");
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to export library to {FilePath}", filePath);
            return false;
        }
    }

    public async Task<LibraryExport> ExportLibraryToStreamAsync(Stream stream, bool includeSettings = true, CancellationToken cancellationToken = default)
    {
        var export = await BuildExportAsync(includeSettings, cancellationToken);

        // Serialize to stream
        await JsonSerializer.SerializeAsync(stream, export, JsonOptions, cancellationToken);

        var meta = export.Metadata;
        _logger.LogInformation("Exported {VideoCount} videos, {ChannelCount} channels, {PlaylistCount} playlists, {TagCount} tags, {CollectionCount} collections, {FolderCount} folders, {RuleCount} rules, {ScheduleCount} schedules (format {Version}, no site logins)",
            meta.VideoCount, meta.ChannelCount, meta.PlaylistCount, meta.TagCount, meta.CollectionCount,
            meta.FolderCount, meta.DownloadRuleCount, meta.ScheduledDownloadCount, CurrentVersion);

        return export;
    }

    public async Task<LibraryExport> ExportFolderToStreamAsync(int folderId, Stream stream, CancellationToken cancellationToken = default)
    {
        var path = await LibraryFolderPathAsync(folderId, cancellationToken)
                   ?? throw new InvalidOperationException($"Library folder {folderId} is not in the library.");
        _logger.LogInformation("Exporting library folder {FolderId} ({FolderPath}) on its own", folderId, path);

        var export = LibraryFolderExport.ForFolder(await BuildExportAsync(includeSettings: false, cancellationToken), path);
        await JsonSerializer.SerializeAsync(stream, export, JsonOptions, cancellationToken);

        var meta = export.Metadata;
        _logger.LogInformation("Exported library folder {FolderPath}: {VideoCount} videos, {ChannelCount} channels, {PlaylistCount} playlists, {FolderCount} folders, {TagCount} tags, {CollectionCount} collections (format {Version})",
            path, meta.VideoCount, meta.ChannelCount, meta.PlaylistCount, meta.FolderCount, meta.TagCount, meta.CollectionCount, CurrentVersion);
        return export;
    }

    public async Task<LibraryExport> ExportChannelToStreamAsync(int channelId, Stream stream, CancellationToken cancellationToken = default)
    {
        var channel = await _channelRepository.GetByIdAsync(channelId)
                      ?? throw new InvalidOperationException($"Channel {channelId} is not in the library.");
        _logger.LogInformation("Exporting channel {ChannelId} ({ChannelName}) on its own", channelId, channel.Name);

        var export = LibraryFolderExport.ForChannel(await BuildExportAsync(includeSettings: false, cancellationToken), channel.Url)
                     ?? throw new InvalidOperationException($"Channel {channelId} is not in the library.");
        return await WriteSourceExportAsync(export, "channel", channel.Name, stream, cancellationToken);
    }

    public async Task<LibraryExport> ExportPlaylistToStreamAsync(int playlistId, Stream stream, CancellationToken cancellationToken = default)
    {
        var playlist = await _playlistRepository.GetByIdAsync(playlistId)
                       ?? throw new InvalidOperationException($"Playlist {playlistId} is not in the library.");
        _logger.LogInformation("Exporting playlist {PlaylistId} ({PlaylistName}) on its own", playlistId, playlist.Name);

        var export = LibraryFolderExport.ForPlaylist(await BuildExportAsync(includeSettings: false, cancellationToken), playlist.Url)
                     ?? throw new InvalidOperationException($"Playlist {playlistId} is not in the library.");
        return await WriteSourceExportAsync(export, "playlist", playlist.Name, stream, cancellationToken);
    }

    public async Task<LibraryExport> ExportSelectionToStreamAsync(IReadOnlyCollection<int> folderIds, IReadOnlyCollection<int> channelIds,
        IReadOnlyCollection<int> playlistIds, Stream stream, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Exporting chosen items together: {FolderCount} library folders, {ChannelCount} channels, {PlaylistCount} playlists",
            folderIds.Count, channelIds.Count, playlistIds.Count);
        var folderPaths = new List<string>();
        foreach (var folderId in folderIds)
        {
            if (await LibraryFolderPathAsync(folderId, cancellationToken) is { } path)
                folderPaths.Add(path);
            else
                _logger.LogWarning("Library folder {FolderId} is not in the library; left out of the export", folderId);
        }

        var channelUrls = new List<string>();
        foreach (var channelId in channelIds)
        {
            if (await _channelRepository.GetByIdAsync(channelId) is { } channel)
                channelUrls.Add(channel.Url);
            else
                _logger.LogWarning("Channel {ChannelId} is not in the library; left out of the export", channelId);
        }

        var playlistUrls = new List<string>();
        foreach (var playlistId in playlistIds)
        {
            if (await _playlistRepository.GetByIdAsync(playlistId) is { } playlist)
                playlistUrls.Add(playlist.Url);
            else
                _logger.LogWarning("Playlist {PlaylistId} is not in the library; left out of the export", playlistId);
        }

        var export = LibraryFolderExport.ForSelection(await BuildExportAsync(includeSettings: false, cancellationToken), folderPaths, channelUrls, playlistUrls)
                     ?? throw new InvalidOperationException("None of the chosen library folders, channels and playlists is in the library.");
        return await WriteSourceExportAsync(export, "selection", export.Metadata.Description ?? "chosen items", stream, cancellationToken);
    }

    public async Task<LibraryExport> ExportVideosToStreamAsync(IReadOnlyCollection<string> urls, string name, Stream stream, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Exporting the {Count} videos of {Name} on their own", urls.Count, name);
        var export = LibraryFolderExport.ForVideos(await BuildExportAsync(includeSettings: false, cancellationToken), urls, name);
        return await WriteSourceExportAsync(export, "view", name, stream, cancellationToken);
    }

    private async Task<LibraryExport> WriteSourceExportAsync(LibraryExport export, string kind, string name, Stream stream,
        CancellationToken cancellationToken)
    {
        await JsonSerializer.SerializeAsync(stream, export, JsonOptions, cancellationToken);
        var meta = export.Metadata;
        _logger.LogInformation("Exported {Kind} {Name}: {VideoCount} videos, {ChannelCount} channels, {PlaylistCount} playlists, {TagCount} tags, {CollectionCount} collections, {ProfileCount} profiles (format {Version})",
            kind, name, meta.VideoCount, meta.ChannelCount, meta.PlaylistCount, meta.TagCount, meta.CollectionCount,
            export.DownloadProfiles.Count, CurrentVersion);
        return export;
    }

    /// <summary>The path of a library folder in an export ("Talks/2024"), or null when there is no such folder.</summary>
    private async Task<string?> LibraryFolderPathAsync(int folderId, CancellationToken cancellationToken)
    {
        if (_contextFactory == null)
            return null;
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var folders = await context.Folders.AsNoTracking()
            .Select(f => new { f.Id, f.Name, f.ParentFolderId })
            .ToDictionaryAsync(f => f.Id, cancellationToken);
        if (!folders.TryGetValue(folderId, out var folder))
            return null;

        var parts = new List<string> { folder.Name };
        var seen = new HashSet<int> { folder.Id };
        while (folder.ParentFolderId is int parent && folders.TryGetValue(parent, out var up) && seen.Add(up.Id))
        {
            parts.Insert(0, up.Name);
            folder = up;
        }

        return string.Join("/", parts);
    }

    /// <summary>The whole library as an export, not yet written.</summary>
    private async Task<LibraryExport> BuildExportAsync(bool includeSettings, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _logger.LogDebug("Gathering data for export");

        // Gather all data from repositories
        var videos = (await _videoRepository.GetAllAsync()).ToList();
        var channels = (await _channelRepository.GetAllAsync()).ToList();
        var playlists = (await _playlistRepository.GetAllAsync()).ToList();
        var tags = (await _tagRepository.GetAllAsync()).ToList();
        var collections = (await _collectionRepository.GetAllAsync()).ToList();
        var profiles = (await _profileRepository.GetAllAsync()).ToList();
        var extra = await ReadFoldersRulesAndSchedulesAsync(cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        // Build URL lookup maps for efficient reference resolution
        var videoUrlMap = videos.ToDictionary(v => v.Id, v => ExportVideo.ReferenceOf(v.Url, v.FilePath, v.UnlinkedFilePath, v.Title));
        var channelUrlMap = channels.ToDictionary(c => c.Id, c => c.Url);
        var playlistUrlMap = playlists.ToDictionary(p => p.Id, p => p.Url);
        var profileNameMap = profiles.ToDictionary(p => p.Id, p => p.Name);

        // Create export object
        var export = new LibraryExport
        {
            Metadata = new ExportMetadata
            {
                Version = CurrentVersion,
                ExportedAt = DateTime.UtcNow,
                ApplicationVersion = GetApplicationVersion(),
                VideoCount = videos.Count,
                ChannelCount = channels.Count,
                PlaylistCount = playlists.Count,
                TagCount = tags.Count,
                CollectionCount = collections.Count,
                FolderCount = extra.Folders.Count,
                DownloadRuleCount = extra.Rules.Count,
                ScheduledDownloadCount = extra.Schedules.Count
            },
            Settings = includeSettings ? _settings : null,
            Videos = videos.Select(v => MapVideoToExport(v, videoUrlMap, channelUrlMap, profileNameMap, extra.FolderPaths)).ToList(),
            Channels = channels.Select(c => MapChannelToExport(c, profileNameMap)).ToList(),
            Playlists = playlists.Select(p => MapPlaylistToExport(p, videoUrlMap, channelUrlMap, profileNameMap)).ToList(),
            Tags = tags.Select(MapTagToExport).ToList(),
            Collections = collections.Select(c => MapCollectionToExport(c, videoUrlMap)).ToList(),
            DownloadProfiles = profiles.Select(MapProfileToExport).ToList(),
            Folders = extra.Folders,
            DownloadRules = extra.Rules,
            ScheduledDownloads = extra.Schedules.Select(s => new ExportScheduledDownload
            {
                Name = s.Name,
                Url = s.Url,
                ChannelUrl = s.ChannelId is int id && channelUrlMap.TryGetValue(id, out var url) ? url : null,
                ScheduleType = s.ScheduleType.ToString(),
                CronExpression = s.CronExpression,
                NextRunTime = s.NextRunTime,
                IsEnabled = s.IsEnabled,
                DownloadProfileName = s.DownloadProfileId is int p && profileNameMap.TryGetValue(p, out var name) ? name : null,
                CreatedAt = s.CreatedAt,
                TargetKind = s.TargetKind.ToString(),
                TargetChannelUrls = s.Targets
                    .Where(t => t.ChannelId is int c && channelUrlMap.ContainsKey(c))
                    .Select(t => channelUrlMap[t.ChannelId!.Value]).ToList(),
                TargetPlaylistUrls = s.Targets
                    .Where(t => t.PlaylistId is int pl && playlistUrlMap.ContainsKey(pl))
                    .Select(t => playlistUrlMap[t.PlaylistId!.Value]).ToList(),
                TargetFolderPaths = s.ChosenFolders
                    .Where(extra.FolderPaths.ContainsKey).Select(f => extra.FolderPaths[f]).ToList(),
                Priority = s.Priority.ToString(),
                SpeedLimitKbps = s.SpeedLimitKbps,
                MaxDownloadsAtOnce = s.MaxDownloadsAtOnce,
                SkipWhenBusy = s.SkipWhenBusy,
                Exclusive = s.Exclusive,
                ReadWholeList = s.ReadWholeList,
                Mode = s.Mode.ToString(),
                CustomDownloadId = s.CustomDownloadId,
                CustomDownloadName = CustomDownloads.Find(_settings, s.CustomDownloadId)?.Name,
                IntervalMinutes = s.IntervalMinutes,
                Weekdays = s.Weekdays.ToString(),
                LimitVideos = s.LimitVideos,
                LimitMegabytes = s.LimitMegabytes,
                LimitMinutes = s.LimitMinutes,
                QuitWhenFinished = s.QuitWhenFinished,
                StartDelayMinutes = s.StartDelayMinutes
            }).ToList()
        };

        // The collection repository does not load which videos each collection has
        if (_contextFactory != null && export.Collections.Any(c => c.VideoUrls.Count == 0))
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var members = await context.Collections.AsNoTracking()
                .Select(c => new { c.Name, Ids = c.Videos.Select(v => v.Id).ToList() })
                .ToListAsync(cancellationToken);
            foreach (var collection in export.Collections.Where(c => c.VideoUrls.Count == 0))
                collection.VideoUrls = members.FirstOrDefault(m => m.Name == collection.Name)?.Ids
                    .Where(videoUrlMap.ContainsKey).Select(id => videoUrlMap[id]).ToList() ?? [];
        }

        // Channels and playlists in a library folder name it by its path, like videos do
        for (var i = 0; i < channels.Count; i++)
            export.Channels[i].LibraryFolderPath = PathOfFolder(channels[i].LibraryFolderId, extra.FolderPaths);
        for (var i = 0; i < playlists.Count; i++)
            export.Playlists[i].LibraryFolderPath = PathOfFolder(playlists[i].LibraryFolderId, extra.FolderPaths);

        // The repositories do not load which videos each playlist has
        foreach (var playlist in export.Playlists.Where(p => p.VideoUrls.Count == 0))
        {
            if (extra.PlaylistVideoUrls.TryGetValue(playlist.Url, out var urls))
                playlist.VideoUrls = urls;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return export;
    }

    public Task<ImportResult> ImportLibraryAsync(
        string filePath,
        ImportMergeStrategy mergeStrategy = ImportMergeStrategy.Skip,
        bool importSettings = false,
        CancellationToken cancellationToken = default) =>
        ImportFileAsync(filePath, mergeStrategy, importSettings, null, cancellationToken);

    public Task<ImportResult> ImportLibraryAsync(string filePath, ImportMergeStrategy mergeStrategy, ImportSelection selection,
        CancellationToken cancellationToken = default) =>
        ImportFileAsync(filePath, mergeStrategy, false, selection, cancellationToken);

    private async Task<ImportResult> ImportFileAsync(string filePath, ImportMergeStrategy mergeStrategy, bool importSettings,
        ImportSelection? selection, CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogInformation("Starting library import from {FilePath} with strategy {Strategy}", filePath, mergeStrategy);

            if (!File.Exists(filePath))
            {
                return new ImportResult
                {
                    Success = false,
                    ErrorMessage = $"File not found: {filePath}"
                };
            }

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read);
            var result = await ImportStreamAsync(stream, mergeStrategy, importSettings, selection, cancellationToken);

            _logger.LogInformation("Library import completed. Imported: {TotalImported}, Skipped: {TotalSkipped}, Updated: {TotalUpdated}",
                result.Statistics.TotalImported, result.Statistics.TotalSkipped, result.Statistics.TotalUpdated);

            return result;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Library import was cancelled");
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import library from {FilePath}", filePath);
            return new ImportResult
            {
                Success = false,
                ErrorMessage = ex.Message
            };
        }
    }

    public Task<ImportResult> ImportLibraryFromStreamAsync(
        Stream stream,
        ImportMergeStrategy mergeStrategy = ImportMergeStrategy.Skip,
        bool importSettings = false,
        CancellationToken cancellationToken = default) =>
        ImportStreamAsync(stream, mergeStrategy, importSettings, null, cancellationToken);

    private async Task<ImportResult> ImportStreamAsync(Stream stream, ImportMergeStrategy mergeStrategy, bool importSettings,
        ImportSelection? selection, CancellationToken cancellationToken)
    {
        var result = new ImportResult { Success = true };

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // This format (any version) or the old Export Data format
            var export = await ReadExportAsync(stream, cancellationToken);

            if (export == null || export.Metadata == null)
            {
                return new ImportResult
                {
                    Success = false,
                    ErrorMessage = "Invalid export file format"
                };
            }

            _logger.LogDebug("Importing library export version {Version} from {ExportDate}",
                export.Metadata.Version, export.Metadata.ExportedAt);

            if (selection != null)
            {
                selection.ApplyTo(export);
                _logger.LogInformation("Chosen to import: {Folders} library folders, {Channels} channels, {Playlists} playlists, {Videos} videos",
                    export.Folders.Count, export.Channels.Count, export.Playlists.Count, export.Videos.Count);
            }

            if (export.VideosWithoutAddress > 0 && selection?.Videos != false)
            {
                result.Warnings.Add($"{export.VideosWithoutAddress} video(s) of the file have no address and were left out.");
                _logger.LogWarning("Import left out {Count} videos without an address", export.VideosWithoutAddress);
            }

            if (export.NamesOnly && mergeStrategy == ImportMergeStrategy.Overwrite)
            {
                mergeStrategy = ImportMergeStrategy.Merge;
                result.Warnings.Add("This file holds little more than names and addresses, so what is in the library was added to and not replaced.");
            }

            // Such a file has nothing new to say about a channel or playlist the library has
            var sourceStrategy = export.NamesOnly ? ImportMergeStrategy.Skip : mergeStrategy;

            // Import in order: Tags -> Channels -> Profiles -> Playlists -> Videos -> Collections
            // This ensures dependencies exist before importing items that reference them

            // 1. Import tags (no dependencies)
            await ImportTagsAsync(export.Tags, mergeStrategy, result, cancellationToken);

            // 2. Import channels (no dependencies, but videos reference them). A channel is matched by any of its
            // addresses, so one known by an extra address is not added twice.
            var channels = await LoadChannelsByAddressAsync();
            await ImportChannelsAsync(export.Channels, sourceStrategy, result, channels, cancellationToken);

            // 3. Import download profiles (no dependencies)
            await ImportDownloadProfilesAsync(export.DownloadProfiles, mergeStrategy, result, cancellationToken);

            // 4. Import playlists (depend on channels)
            await ImportPlaylistsAsync(export.Playlists, sourceStrategy, result, channels, cancellationToken);
            await ImportProfileLinksAsync(export, mergeStrategy, channels, cancellationToken);

            // 5. Library folders, then videos (depend on channels, folders, tags, playlists)
            var folders = await ImportFoldersAsync(export.Folders, export.Videos, result, cancellationToken,
                export.Channels.Select(c => c.LibraryFolderPath).Concat(export.Playlists.Select(p => p.LibraryFolderPath)));
            await ImportChannelAndPlaylistFoldersAsync(export, mergeStrategy, folders, channels, cancellationToken);
            await ImportAutoDeleteAsync(export, mergeStrategy, folders, channels, result, cancellationToken);
            var videos = await LoadVideosByReferenceAsync(export.Videos, cancellationToken);
            var addedVideos = await ImportVideosAsync(export, mergeStrategy, result, channels, folders, videos, cancellationToken);
            await ImportClipLinksAsync(export.Videos, mergeStrategy, addedVideos, videos, cancellationToken);
            await ImportVideoTagsAsync(export.Videos, mergeStrategy, addedVideos, videos, cancellationToken);
            await ImportPlaylistVideosAsync(export, mergeStrategy, result, videos, cancellationToken);

            // 6. Import collections (depend on videos)
            await ImportCollectionsAsync(export.Collections, mergeStrategy, result, addedVideos, videos, cancellationToken);

            // 7. Download rules and schedules (depend on channels and profiles)
            await ImportRulesAndSchedulesAsync(export, mergeStrategy, result, channels, folders, cancellationToken);

            // 7. Import settings if requested
            if (importSettings && export.Settings != null)
            {
                _logger.LogInformation("Settings import requested but not implemented (requires settings service)");
                result.Warnings.Add("Settings import is not yet implemented");
            }

            result.Success = true;
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse import file - invalid JSON format");
            result.Success = false;
            result.ErrorMessage = $"Invalid JSON format: {ex.Message}";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Import failed with error");
            result.Success = false;
            result.ErrorMessage = ex.Message;
        }

        return result;
    }

    public async Task<bool> ValidateExportFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(filePath))
                return false;

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read);
            var export = await ReadExportAsync(stream, cancellationToken);

            return export != null && export.Metadata != null;
        }
        catch
        {
            return false;
        }
    }

    public async Task<ExportMetadata?> GetExportMetadataAsync(string filePath, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(filePath))
                return null;

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read);
            var export = await ReadExportAsync(stream, cancellationToken);

            if (export == null)
                return null;
            export.Metadata.Items = ImportSelection.ItemsOf(export);
            return export.Metadata;
        }
        catch
        {
            return null;
        }
    }

    #region Import Helper Methods

    private async Task ImportTagsAsync(List<ExportTag> exportTags, ImportMergeStrategy strategy, ImportResult result, CancellationToken cancellationToken)
    {
        foreach (var exportTag in exportTags)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var existing = await _tagRepository.GetByNameAsync(exportTag.Name);

            if (existing != null)
            {
                if (strategy == ImportMergeStrategy.Skip)
                {
                    result.Statistics.TagsSkipped++;
                    continue;
                }

                if (strategy == ImportMergeStrategy.Overwrite || strategy == ImportMergeStrategy.Merge)
                {
                    existing.Color = exportTag.Color;
                    await _tagRepository.UpdateAsync(existing);
                    result.Statistics.TagsUpdated++;
                }
            }
            else
            {
                var tag = new Tag
                {
                    Name = exportTag.Name,
                    Color = exportTag.Color,
                    CreatedAt = exportTag.CreatedAt
                };
                await _tagRepository.AddAsync(tag);
                result.Statistics.TagsImported++;
            }
        }

        _logger.LogDebug("Imported {Imported} tags, skipped {Skipped}, updated {Updated}",
            result.Statistics.TagsImported, result.Statistics.TagsSkipped, result.Statistics.TagsUpdated);
    }

    private async Task ImportChannelsAsync(List<ExportChannel> exportChannels, ImportMergeStrategy strategy, ImportResult result,
        ChannelsByAddress channels, CancellationToken cancellationToken)
    {
        foreach (var exportChannel in exportChannels)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var existing = channels.Find(exportChannel.Url, exportChannel.ExtraUrls)
                           ?? await _channelRepository.GetByUrlAsync(exportChannel.Url);

            if (existing != null)
            {
                if (strategy == ImportMergeStrategy.Skip)
                {
                    result.Statistics.ChannelsSkipped++;
                    continue;
                }

                if (strategy == ImportMergeStrategy.Overwrite)
                {
                    MapExportToChannel(exportChannel, existing);
                    await _channelRepository.UpdateAsync(existing);
                    result.Statistics.ChannelsUpdated++;
                }
                else if (strategy == ImportMergeStrategy.Merge)
                {
                    MergeChannelData(exportChannel, existing);
                    await _channelRepository.UpdateAsync(existing);
                    result.Statistics.ChannelsUpdated++;
                }
            }
            else
            {
                var channel = new Channel
                {
                    Url = exportChannel.Url,
                    Name = exportChannel.Name
                };
                MapExportToChannel(exportChannel, channel);
                channels.Add(await _channelRepository.AddAsync(channel));
                result.Statistics.ChannelsImported++;
            }
        }

        _logger.LogDebug("Imported {Imported} channels, skipped {Skipped}, updated {Updated}",
            result.Statistics.ChannelsImported, result.Statistics.ChannelsSkipped, result.Statistics.ChannelsUpdated);
    }

    private async Task ImportDownloadProfilesAsync(List<ExportDownloadProfile> exportProfiles, ImportMergeStrategy strategy, ImportResult result, CancellationToken cancellationToken)
    {
        foreach (var exportProfile in exportProfiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var existing = await _profileRepository.GetByNameAsync(exportProfile.Name);

            if (existing != null)
            {
                if (strategy == ImportMergeStrategy.Skip || existing.IsBuiltIn)
                {
                    result.Statistics.DownloadProfilesSkipped++;
                    continue;
                }

                if (strategy == ImportMergeStrategy.Overwrite || strategy == ImportMergeStrategy.Merge)
                {
                    MapExportToProfile(exportProfile, existing);
                    await _profileRepository.UpdateAsync(existing);
                    result.Statistics.DownloadProfilesUpdated++;
                }
            }
            else
            {
                var profile = new DownloadProfile
                {
                    Name = exportProfile.Name
                };
                MapExportToProfile(exportProfile, profile);
                await _profileRepository.AddAsync(profile);
                result.Statistics.DownloadProfilesImported++;
            }
        }

        _logger.LogDebug("Imported {Imported} profiles, skipped {Skipped}, updated {Updated}",
            result.Statistics.DownloadProfilesImported, result.Statistics.DownloadProfilesSkipped, result.Statistics.DownloadProfilesUpdated);
    }

    private async Task ImportPlaylistsAsync(List<ExportPlaylist> exportPlaylists, ImportMergeStrategy strategy, ImportResult result,
        ChannelsByAddress channels, CancellationToken cancellationToken)
    {
        foreach (var exportPlaylist in exportPlaylists)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var existing = await _playlistRepository.GetByUrlAsync(exportPlaylist.Url);

            if (existing != null)
            {
                if (strategy == ImportMergeStrategy.Skip)
                {
                    result.Statistics.PlaylistsSkipped++;
                    continue;
                }

                if (strategy == ImportMergeStrategy.Overwrite)
                {
                    MapExportToPlaylist(exportPlaylist, existing);
                    await _playlistRepository.UpdateAsync(existing);
                    result.Statistics.PlaylistsUpdated++;
                }
                else if (strategy == ImportMergeStrategy.Merge)
                {
                    MergePlaylistData(exportPlaylist, existing);
                    await _playlistRepository.UpdateAsync(existing);
                    result.Statistics.PlaylistsUpdated++;
                }
            }
            else
            {
                var playlist = new Playlist
                {
                    Url = exportPlaylist.Url,
                    Name = exportPlaylist.Name
                };
                MapExportToPlaylist(exportPlaylist, playlist);

                // Resolve channel reference
                if (!string.IsNullOrEmpty(exportPlaylist.ChannelUrl))
                {
                    var channel = channels.Find(exportPlaylist.ChannelUrl) ?? await _channelRepository.GetByUrlAsync(exportPlaylist.ChannelUrl);
                    if (channel != null)
                    {
                        playlist.ChannelId = channel.Id;
                    }
                }

                await _playlistRepository.AddAsync(playlist);
                result.Statistics.PlaylistsImported++;
            }
        }

        _logger.LogDebug("Imported {Imported} playlists, skipped {Skipped}, updated {Updated}",
            result.Statistics.PlaylistsImported, result.Statistics.PlaylistsSkipped, result.Statistics.PlaylistsUpdated);
    }

    /// <summary>
    /// The videos of the library by what the file calls them (<see cref="ExportVideo.Reference"/>). One without a known
    /// address is found by its file, or by its title when the file does not name one.
    /// </summary>
    private sealed class VideosByReference(IVideoRepository videos)
    {
        private readonly Dictionary<string, int> _byFile = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _byTitle = new(StringComparer.Ordinal);

        public void Add(int id, string url, string? filePath, string? unlinkedFilePath, string title)
        {
            foreach (var file in new[] { filePath, unlinkedFilePath }.Where(f => !string.IsNullOrEmpty(f)))
                _byFile.TryAdd(AppPaths.StoredPathKey(file!), id);
            if (string.IsNullOrWhiteSpace(url))
                _byTitle.TryAdd(title, id);
        }

        public async Task<Video?> FindAsync(string reference)
        {
            if (!IsWithoutAddress(reference))
                return await videos.GetByUrlAsync(reference);
            return IdWithoutAddress(reference) is int id ? await videos.GetByIdAsync(id) : null;
        }

        /// <summary>The video of a reference that is no address; null when there is none (or it is an address).</summary>
        public int? IdWithoutAddress(string reference)
        {
            if (reference.StartsWith(ExportVideo.FileReference, StringComparison.Ordinal))
            {
                var file = AppPaths.MapLegacy(reference[ExportVideo.FileReference.Length..]) ?? "";
                return _byFile.TryGetValue(AppPaths.StoredPathKey(file), out var id) ? id : null;
            }

            return reference.StartsWith(ExportVideo.TitleReference, StringComparison.Ordinal)
                   && _byTitle.TryGetValue(reference[ExportVideo.TitleReference.Length..], out var titled) ? titled : null;
        }

        public static bool IsWithoutAddress(string reference) =>
            reference.StartsWith(ExportVideo.FileReference, StringComparison.Ordinal)
            || reference.StartsWith(ExportVideo.TitleReference, StringComparison.Ordinal);
    }

    private async Task<VideosByReference> LoadVideosByReferenceAsync(List<ExportVideo> exportVideos, CancellationToken cancellationToken)
    {
        var videos = new VideosByReference(_videoRepository);
        if (_contextFactory == null || exportVideos.All(v => !string.IsNullOrWhiteSpace(v.Url)))
            return videos;

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        foreach (var video in await context.Videos.AsNoTracking()
                     .Select(v => new { v.Id, v.Url, v.FilePath, v.UnlinkedFilePath, v.Title }).ToListAsync(cancellationToken))
            videos.Add(video.Id, video.Url, video.FilePath, video.UnlinkedFilePath, video.Title);
        return videos;
    }

    /// <summary>
    /// Links the clips of the file to the video they were cut from, once every video is there. A clip whose video is
    /// not in the library stays a clip.
    /// </summary>
    private async Task ImportClipLinksAsync(List<ExportVideo> exportVideos, ImportMergeStrategy strategy, IReadOnlySet<string> addedVideos,
        VideosByReference videos, CancellationToken cancellationToken)
    {
        foreach (var exportVideo in exportVideos.Where(v => v.ClipOf != null
                     && (strategy != ImportMergeStrategy.Skip || addedVideos.Contains(v.Reference))))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var clip = await videos.FindAsync(exportVideo.Reference);
            if (clip == null || (clip.IsClip && strategy == ImportMergeStrategy.Merge))
                continue;
            var original = string.IsNullOrEmpty(exportVideo.ClipOf) ? null : await videos.FindAsync(exportVideo.ClipOf);
            clip.ClipOfVideoId = original?.Id ?? RemovedVideoId;
            await _videoRepository.UpdateAsync(clip);
        }
    }

    /// <summary>No video has this ID: what a clip whose video is not in the library points to.</summary>
    private const int RemovedVideoId = 0;

    /// <returns>The references of the videos that were added (not those that were already there).</returns>
    private async Task<HashSet<string>> ImportVideosAsync(LibraryExport export, ImportMergeStrategy strategy, ImportResult result,
        ChannelsByAddress channels, IReadOnlyDictionary<string, int> folders, VideosByReference videos, CancellationToken cancellationToken)
    {
        var added = new HashSet<string>(StringComparer.Ordinal);
        foreach (var exportVideo in export.Videos)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var existing = await videos.FindAsync(exportVideo.Reference);

            if (existing != null)
            {
                if (strategy == ImportMergeStrategy.Skip)
                {
                    result.Statistics.VideosSkipped++;
                    continue;
                }

                if (strategy == ImportMergeStrategy.Overwrite)
                {
                    MapExportToVideo(exportVideo, existing);
                    existing.FolderId = FolderIdOf(exportVideo.FolderPath, folders) ?? existing.FolderId;
                    await _videoRepository.UpdateAsync(existing);
                    result.Statistics.VideosUpdated++;
                }
                else if (strategy == ImportMergeStrategy.Merge)
                {
                    MergeVideoData(exportVideo, existing);
                    // A list of names says nothing certain about files
                    if (!export.NamesOnly)
                        MergeFile(exportVideo, existing);
                    existing.FolderId ??= FolderIdOf(exportVideo.FolderPath, folders);
                    await _videoRepository.UpdateAsync(existing);
                    result.Statistics.VideosUpdated++;
                }
            }
            else
            {
                var video = new Video
                {
                    Url = exportVideo.Url,
                    Title = exportVideo.Title
                };
                MapExportToVideo(exportVideo, video);
                video.FolderId = FolderIdOf(exportVideo.FolderPath, folders);

                // Resolve channel reference
                if (!string.IsNullOrEmpty(exportVideo.ChannelUrl))
                {
                    var channel = channels.Find(exportVideo.ChannelUrl) ?? await _channelRepository.GetByUrlAsync(exportVideo.ChannelUrl);
                    if (channel != null)
                    {
                        video.ChannelId = channel.Id;
                    }
                }

                await _videoRepository.AddAsync(video);
                videos.Add(video.Id, video.Url, video.FilePath, video.UnlinkedFilePath, video.Title);
                added.Add(exportVideo.Reference);
                result.Statistics.VideosImported++;
            }
        }

        _logger.LogDebug("Imported {Imported} videos, skipped {Skipped}, updated {Updated}",
            result.Statistics.VideosImported, result.Statistics.VideosSkipped, result.Statistics.VideosUpdated);
        return added;
    }

    /// <summary>
    /// Gives the videos their tags back, by name. Tags are only added; with Skip, videos that were already in the
    /// library are left as they are.
    /// </summary>
    private async Task ImportVideoTagsAsync(List<ExportVideo> exportVideos, ImportMergeStrategy strategy, IReadOnlySet<string> addedVideos,
        VideosByReference videos, CancellationToken cancellationToken)
    {
        var tagged = exportVideos
            .Where(v => v.TagNames.Count > 0 && (strategy != ImportMergeStrategy.Skip || addedVideos.Contains(v.Reference)))
            .ToList();
        if (tagged.Count == 0 || _contextFactory == null)
            return;

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var tags = (await context.Tags.ToListAsync(cancellationToken))
            .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var links = 0;
        foreach (var exportVideo in tagged)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var known = videos.IdWithoutAddress(exportVideo.Reference);
            var video = VideosByReference.IsWithoutAddress(exportVideo.Reference)
                ? await context.Videos.Include(v => v.Tags).FirstOrDefaultAsync(v => v.Id == known, cancellationToken)
                : await context.Videos.Include(v => v.Tags).FirstOrDefaultAsync(v => v.Url == exportVideo.Url, cancellationToken);
            if (video == null)
                continue;

            foreach (var name in exportVideo.TagNames)
            {
                if (!tags.TryGetValue(name, out var tag))
                {
                    tag = new Tag { Name = name, CreatedAt = DateTime.UtcNow };
                    context.Tags.Add(tag);
                    tags[name] = tag;
                }

                if (video.Tags.All(t => !string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    video.Tags.Add(tag);
                    links++;
                }
            }
        }

        await context.SaveChangesAsync(cancellationToken);
        _logger.LogDebug("Import tagged videos: {Count} tags added to videos", links);
    }

    private async Task ImportCollectionsAsync(List<ExportCollection> exportCollections, ImportMergeStrategy strategy, ImportResult result,
        IReadOnlySet<string> addedVideos, VideosByReference videos, CancellationToken cancellationToken)
    {
        foreach (var exportCollection in exportCollections)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Collections are identified by name
            var allCollections = await _collectionRepository.GetAllAsync();
            var existing = allCollections.FirstOrDefault(c => c.Name.Equals(exportCollection.Name, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                if (strategy == ImportMergeStrategy.Skip)
                {
                    result.Statistics.CollectionsSkipped++;
                    continue;
                }

                // For collections, we always merge video references
                existing.Description = exportCollection.Description;
                existing.Color = exportCollection.Color;
                existing.UpdatedAt = DateTime.UtcNow;

                await _collectionRepository.UpdateAsync(existing);
                result.Statistics.CollectionsUpdated++;
            }
            else
            {
                var collection = await _collectionRepository.CreateAsync(
                    exportCollection.Name,
                    exportCollection.Description,
                    exportCollection.Color);

                result.Statistics.CollectionsImported++;
            }

            // Add video references: to a new collection always; to one that was there unless existing things are
            // skipped, though videos that were added now still go in
            var videoUrls = existing == null || strategy != ImportMergeStrategy.Skip
                ? exportCollection.VideoUrls
                : exportCollection.VideoUrls.Where(addedVideos.Contains).ToList();
            if (videoUrls.Count > 0)
            {
                var collectionId = existing?.Id ?? (await _collectionRepository.GetAllAsync())
                    .First(c => c.Name.Equals(exportCollection.Name, StringComparison.OrdinalIgnoreCase)).Id;

                foreach (var videoUrl in videoUrls)
                {
                    var video = await videos.FindAsync(videoUrl);
                    if (video != null)
                    {
                        try
                        {
                            await _collectionRepository.AddVideoToCollectionAsync(collectionId, video.Id);
                        }
                        catch
                        {
                            // Video might already be in collection, ignore
                        }
                    }
                }
            }
        }

        _logger.LogDebug("Imported {Imported} collections, skipped {Skipped}, updated {Updated}",
            result.Statistics.CollectionsImported, result.Statistics.CollectionsSkipped, result.Statistics.CollectionsUpdated);
    }

    #endregion

    #region Mapping Methods

    private ExportVideo MapVideoToExport(Video video, Dictionary<int, string> videoUrlMap, Dictionary<int, string> channelUrlMap,
        Dictionary<int, string> profileNameMap, IReadOnlyDictionary<int, string> folderPaths)
    {
        return new ExportVideo
        {
            Url = video.Url,
            Title = video.Title,
            Description = video.Description,
            ThumbnailUrl = video.ThumbnailUrl,
            FilePath = video.FilePath,
            UnlinkedFilePath = video.UnlinkedFilePath,
            PartialFilePath = video.PartialFilePath,
            FileSizeBytes = video.FileSizeBytes,
            Duration = video.Duration,
            Format = video.Format,
            Quality = video.Quality,
            ThumbnailFilePath = video.ThumbnailFilePath,
            InfoJsonPath = video.InfoJsonPath,
            SeparateFiles = video.SeparateFiles,
            FileHash = video.FileHash,
            Uploader = video.Uploader,
            UploadDate = video.UploadDate,
            UploadDateFromFile = video.UploadDateFromFile,
            ListedDate = video.ListedDate,
            ListRank = video.ListRank,
            ViewCount = video.ViewCount,
            LikeCount = video.LikeCount,
            Status = (Models.Data.DownloadStatus)(int)video.Status, // Cast from Data.DownloadStatus to Models.DownloadStatus
            CreatedAt = video.CreatedAt,
            DownloadedAt = video.DownloadedAt,
            FileAddedAt = video.FileAddedAt,
            TartubeMarksAt = video.TartubeMarksAt,
            OtherTitle = video.OtherTitle,
            MarkedNotDownloadedAt = video.MarkedNotDownloadedAt,
            ErrorMessage = video.ErrorMessage,
            WarningMessage = video.WarningMessage,
            DontCheck = video.DontCheck,
            DontDownload = video.DontDownload,
            AlwaysSimulate = video.AlwaysSimulate,
            IsFavorite = video.IsFavorite,
            FavoriteChangedAt = video.FavoriteChangedAt,
            IsArchived = video.IsArchived,
            ArchivedAt = video.ArchivedAt,
            IsNew = video.IsNew,
            NewSince = video.NewSince,
            IsWatchLater = video.IsWatchLater,
            WatchLaterSince = video.WatchLaterSince,
            IsBookmarked = video.IsBookmarked,
            BookmarkedAt = video.BookmarkedAt,
            Timestamps = video.Timestamps,
            Slices = video.Slices,
            ClipOf = video.ClipOfVideoId is int original ? videoUrlMap.GetValueOrDefault(original, "") : null,
            Livestream = new ExportLivestream
            {
                Status = video.LiveStatus,
                StartsAt = video.LiveStartsAt,
                ChangedAt = video.LiveStatusChangedAt,
                Recording = video.LiveRecording,
                IsCorrected = video.IsLiveStatusCorrected,
                Alarm = video.LiveAlarmOverride,
                Notify = video.LiveNotifyOverride,
                Open = video.LiveOpenOverride,
                Record = video.LiveRecordOverride,
                Download = video.LiveDownloadOverride
            },
            IsMissing = video.IsMissing,
            MissingDetectedAt = video.MissingDetectedAt,
            MissingReason = video.MissingReason,
            FileRemovedAt = video.FileRemovedAt,
            VpnRoute = video.VpnRoute,
            ChannelUrl = video.ChannelId.HasValue && channelUrlMap.ContainsKey(video.ChannelId.Value)
                ? channelUrlMap[video.ChannelId.Value]
                : null,
            DownloadProfileName = video.DownloadProfileId.HasValue && profileNameMap.ContainsKey(video.DownloadProfileId.Value)
                ? profileNameMap[video.DownloadProfileId.Value]
                : null,
            FolderPath = video.FolderId is int folderId && folderPaths.TryGetValue(folderId, out var folderPath)
                ? folderPath
                : video.Folder?.GetFullPath(),
            TagNames = video.Tags.Select(t => t.Name).ToList(),
            CollectionNames = video.Collections.Select(c => c.Name).ToList(),
            PlaylistUrls = video.PlaylistVideos.Where(pv => pv.Playlist != null).Select(pv => pv.Playlist.Url).ToList()
        };
    }

    private ExportChannel MapChannelToExport(Channel channel, Dictionary<int, string> profileNameMap)
    {
        return new ExportChannel
        {
            Url = channel.Url,
            Name = channel.Name,
            ChannelId = channel.ChannelId,
            Description = channel.Description,
            ThumbnailUrl = channel.ThumbnailUrl,
            SubscriberCount = channel.SubscriberCount,
            ThumbnailFilePath = channel.ThumbnailFilePath,
            IsSubscribed = channel.IsSubscribed,
            AutoDownload = channel.AutoDownload,
            DontCheck = channel.DontCheck,
            DontDownload = channel.DontDownload,
            AlwaysSimulate = channel.AlwaysSimulate,
            DontAddVideos = channel.DontAddVideos,
            LastChecked = channel.LastChecked,
            CreatedAt = channel.CreatedAt,
            // Channels are read without their profile, so its name comes from the id
            DownloadProfileName = channel.DownloadProfileId is int profileId && profileNameMap.TryGetValue(profileId, out var profileName)
                ? profileName
                : channel.DownloadProfile?.Name,
            FeedUrl = channel.FeedUrl,
            DownloadFolder = channel.DownloadFolder,
            ExtraUrls = channel.ExtraUrls,
            VpnRoute = channel.VpnRoute,
            FileNames = channel.FileNames,
            AutoDelete = channel.AutoDelete,
            AutoDeleteOlderThanDays = channel.AutoDeleteOlderThanDays
        };
    }

    private ExportPlaylist MapPlaylistToExport(Playlist playlist, Dictionary<int, string> videoUrlMap, Dictionary<int, string> channelUrlMap, Dictionary<int, string> profileNameMap)
    {
        return new ExportPlaylist
        {
            Url = playlist.Url,
            Name = playlist.Name,
            PlaylistId = playlist.PlaylistId,
            Description = playlist.Description,
            ThumbnailUrl = playlist.ThumbnailUrl,
            IsSubscribed = playlist.IsSubscribed,
            AutoDownload = playlist.AutoDownload,
            DontCheck = playlist.DontCheck,
            DontDownload = playlist.DontDownload,
            AlwaysSimulate = playlist.AlwaysSimulate,
            DontAddVideos = playlist.DontAddVideos,
            LastChecked = playlist.LastChecked,
            CreatedAt = playlist.CreatedAt,
            ChannelUrl = playlist.ChannelId.HasValue && channelUrlMap.ContainsKey(playlist.ChannelId.Value)
                ? channelUrlMap[playlist.ChannelId.Value]
                : null,
            DownloadProfileName = playlist.DownloadProfileId.HasValue && profileNameMap.ContainsKey(playlist.DownloadProfileId.Value)
                ? profileNameMap[playlist.DownloadProfileId.Value]
                : null,
            VideoUrls = playlist.PlaylistVideos
                .Where(pv => videoUrlMap.ContainsKey(pv.VideoId))
                .Select(pv => videoUrlMap[pv.VideoId])
                .ToList(),
            FeedUrl = playlist.FeedUrl,
            DownloadFolder = playlist.DownloadFolder,
            VpnRoute = playlist.VpnRoute,
            FileNames = playlist.FileNames,
            AutoDelete = playlist.AutoDelete,
            AutoDeleteOlderThanDays = playlist.AutoDeleteOlderThanDays
        };
    }

    private ExportTag MapTagToExport(Tag tag)
    {
        return new ExportTag
        {
            Name = tag.Name,
            Color = tag.Color,
            CreatedAt = tag.CreatedAt
        };
    }

    private ExportCollection MapCollectionToExport(Collection collection, Dictionary<int, string> videoUrlMap)
    {
        return new ExportCollection
        {
            Name = collection.Name,
            Description = collection.Description,
            Color = collection.Color,
            CreatedAt = collection.CreatedAt,
            UpdatedAt = collection.UpdatedAt,
            VideoUrls = collection.Videos
                .Where(v => videoUrlMap.ContainsKey(v.Id))
                .Select(v => videoUrlMap[v.Id])
                .ToList()
        };
    }

    private ExportDownloadProfile MapProfileToExport(DownloadProfile profile)
    {
        return new ExportDownloadProfile
        {
            Name = profile.Name,
            Format = profile.Format,
            VideoQuality = profile.VideoQuality,
            AudioQuality = profile.AudioQuality,
            AudioOnly = profile.AudioOnly,
            AudioFormat = profile.AudioFormat,
            EmbedSubtitles = profile.EmbedSubtitles,
            SubtitleLanguages = profile.SubtitleLanguages,
            IncludeAutoGeneratedSubtitles = profile.IncludeAutoGeneratedSubtitles,
            DownloadAllSubtitles = profile.DownloadAllSubtitles,
            SubtitleMode = profile.SubtitleMode,
            SubtitleFormat = profile.SubtitleFormat,
            SubtitleFormatList = profile.SubtitleFormatList,
            SponsorBlockMode = profile.SponsorBlockMode,
            SplitChapters = profile.SplitChapters,
            RemoveChapters = profile.RemoveChapters,
            FormatString = profile.FormatString,
            RemuxVideo = profile.RemuxVideo,
            RecodeVideo = profile.RecodeVideo,
            ConvertThumbnails = profile.ConvertThumbnails,
            ConcurrentFragments = profile.ConcurrentFragments,
            KeepVideo = profile.KeepVideo,
            FixupPolicy = profile.FixupPolicy,
            PostProcessorArguments = profile.PostProcessorArguments,
            SocketTimeoutSeconds = profile.SocketTimeoutSeconds,
            Retries = profile.Retries,
            ExtractorRetries = profile.ExtractorRetries,
            SourceAddress = profile.SourceAddress,
            IpVersion = profile.IpVersion,
            PlaylistStart = profile.PlaylistStart,
            PlaylistEnd = profile.PlaylistEnd,
            MaxNewDownloads = profile.MaxNewDownloads,
            PlaylistItems = profile.PlaylistItems,
            PlaylistOrder = profile.PlaylistOrder,
            BreakOnExisting = profile.BreakOnExisting,
            BreakOnReject = profile.BreakOnReject,
            SkipPlaylistAfterErrors = profile.SkipPlaylistAfterErrors,
            WritePlaylistMetafiles = profile.WritePlaylistMetafiles,
            ThrottledRate = profile.ThrottledRate,
            VideoMultistreams = profile.VideoMultistreams,
            PreferFreeFormats = profile.PreferFreeFormats,
            AllowUnplayableFormats = profile.AllowUnplayableFormats,
            KeepFullInfoJson = profile.KeepFullInfoJson,
            HlsSplitDiscontinuity = profile.HlsSplitDiscontinuity,
            ForceWriteArchive = profile.ForceWriteArchive,
            ExtractorArguments = profile.ExtractorArguments,
            ThumbnailPlacement = profile.ThumbnailPlacement,
            DescriptionPlacement = profile.DescriptionPlacement,
            InfoJsonPlacement = profile.InfoJsonPlacement,
            SubtitlePlacement = profile.SubtitlePlacement,
            OnlyCustomArguments = profile.OnlyCustomArguments,
            EmbedThumbnail = profile.EmbedThumbnail,
            EmbedMetadata = profile.EmbedMetadata,
            IsBuiltIn = profile.IsBuiltIn,
            IsDefault = profile.IsDefault,
            OutputTemplate = profile.OutputTemplate,
            RestrictFileNames = profile.RestrictFileNames,
            WindowsFileNames = profile.WindowsFileNames,
            MaxFileNameLength = profile.MaxFileNameLength,
            ReplaceCharacters = profile.ReplaceCharacters,
            ReplaceCharactersWith = profile.ReplaceCharactersWith,
            FileTypeTemplates = profile.FileTypeTemplates,
            FileTypeFolders = profile.FileTypeFolders,
            ExactFileTypeNames = profile.ExactFileTypeNames,
            CustomArguments = profile.CustomArguments,
            Description = profile.Description,
            CreatedAt = profile.CreatedAt,
            UpdatedAt = profile.UpdatedAt
        };
    }

    private void MapExportToVideo(ExportVideo export, Video video)
    {
        video.Title = export.Title;
        video.Description = export.Description;
        video.ThumbnailUrl = export.ThumbnailUrl;
        video.FilePath = export.FilePath;
        video.PartialFilePath = export.PartialFilePath;
        video.FileSizeBytes = export.FileSizeBytes;
        video.Duration = export.Duration;
        video.Format = export.Format;
        video.Quality = export.Quality;
        video.ThumbnailFilePath = export.ThumbnailFilePath;
        video.InfoJsonPath = export.InfoJsonPath;
        video.SeparateFiles = export.SeparateFiles;
        video.FileHash = export.FileHash;
        video.Uploader = export.Uploader;
        video.UploadDate = export.UploadDate;
        video.UploadDateFromFile = export.UploadDateFromFile;
        video.ListedDate = export.ListedDate;
        video.ListRank = export.ListRank;
        video.ViewCount = export.ViewCount;
        video.LikeCount = export.LikeCount;
        video.Status = (Models.Data.DownloadStatus)(int)export.Status; // Cast from Models.DownloadStatus to Data.DownloadStatus
        video.CreatedAt = export.CreatedAt;
        video.DownloadedAt = export.DownloadedAt;
        video.FileAddedAt = export.FileAddedAt;
        video.ErrorMessage = export.ErrorMessage;
        video.DontCheck = export.DontCheck;
        video.DontDownload = export.DontDownload;
        video.AlwaysSimulate = export.AlwaysSimulate;
        video.IsFavorite = export.IsFavorite;
        video.FavoriteChangedAt = export.FavoriteChangedAt;
        video.IsArchived = export.IsArchived;
        video.ArchivedAt = export.ArchivedAt;
        video.IsNew = export.IsNew;
        video.NewSince = export.NewSince;
        video.IsWatchLater = export.IsWatchLater;
        video.WatchLaterSince = export.WatchLaterSince;
        video.IsBookmarked = export.IsBookmarked;
        video.BookmarkedAt = export.BookmarkedAt;

        // What older files do not hold stays as it is
        video.UnlinkedFilePath = export.UnlinkedFilePath ?? video.UnlinkedFilePath;
        video.MarkedNotDownloadedAt = export.MarkedNotDownloadedAt ?? video.MarkedNotDownloadedAt;
        video.TartubeMarksAt = export.TartubeMarksAt ?? video.TartubeMarksAt;
        video.OtherTitle = export.OtherTitle ?? video.OtherTitle;
        video.WarningMessage = export.WarningMessage ?? video.WarningMessage;
        video.Timestamps = export.Timestamps ?? video.Timestamps;
        video.Slices = export.Slices ?? video.Slices;
        video.VpnRoute = export.VpnRoute ?? video.VpnRoute;
        if (export.Livestream is { } live)
            ApplyLivestream(live, video);
        if (export.IsMissing is bool missing)
        {
            video.IsMissing = missing;
            video.MissingDetectedAt = export.MissingDetectedAt;
            video.MissingReason = export.MissingReason;
            video.FileRemovedAt = export.FileRemovedAt;
        }
    }

    private static void ApplyLivestream(ExportLivestream live, Video video)
    {
        video.LiveStatus = live.Status;
        video.LiveStartsAt = live.StartsAt;
        video.LiveStatusChangedAt = live.ChangedAt;
        video.LiveRecording = live.Recording;
        video.IsLiveStatusCorrected = live.IsCorrected;
        video.LiveAlarmOverride = live.Alarm;
        video.LiveNotifyOverride = live.Notify;
        video.LiveOpenOverride = live.Open;
        video.LiveRecordOverride = live.Record;
        video.LiveDownloadOverride = live.Download;
    }

    /// <summary>Fills in the timestamps, slices, route, livestream and missing state a video does not have yet.</summary>
    private static void MergeDetails(ExportVideo export, Video existing)
    {
        existing.Timestamps ??= export.Timestamps;
        existing.Slices ??= export.Slices;
        existing.VpnRoute ??= export.VpnRoute;
        existing.WarningMessage ??= export.WarningMessage;
        existing.TartubeMarksAt ??= export.TartubeMarksAt;
        if (export.Livestream is { } live && existing.LiveStatus == VideoLiveStatus.NotLive && existing.LiveStatusChangedAt == null)
            ApplyLivestream(live, existing);
        if (string.IsNullOrEmpty(existing.FilePath) && export.IsMissing == true && !existing.IsMissing)
        {
            existing.IsMissing = true;
            existing.MissingDetectedAt = export.MissingDetectedAt;
            existing.MissingReason = export.MissingReason;
        }
    }

    /// <summary>
    /// The file and the status together, so that they always agree. What the library knows of a file stays: one that is
    /// there, one that auto-delete removed, and one the video had when it was marked as not downloaded.
    /// </summary>
    private static void MergeFile(ExportVideo export, Video existing)
    {
        if (!string.IsNullOrEmpty(existing.FilePath) || !string.IsNullOrEmpty(existing.UnlinkedFilePath) ||
            existing.MarkedNotDownloadedAt != null || existing.FileRemovedAt != null ||
            existing.Status is Models.Data.DownloadStatus.Complete or Models.Data.DownloadStatus.Downloading)
        {
            return;
        }

        if (!string.IsNullOrEmpty(export.FilePath))
        {
            existing.FilePath = export.FilePath;
            existing.FileSizeBytes = export.FileSizeBytes ?? existing.FileSizeBytes;
            existing.Format = export.Format ?? existing.Format;
            existing.Quality = export.Quality ?? existing.Quality;
            existing.ThumbnailFilePath = export.ThumbnailFilePath ?? existing.ThumbnailFilePath;
            existing.InfoJsonPath = export.InfoJsonPath ?? existing.InfoJsonPath;
            existing.SeparateFiles = export.SeparateFiles ?? existing.SeparateFiles;
            existing.FileHash = export.FileHash;
        }

        if (!string.IsNullOrEmpty(export.FilePath) || export.Status == Models.Data.DownloadStatus.Complete)
        {
            existing.Status = Models.Data.DownloadStatus.Complete;
            existing.ErrorMessage = null;
            existing.DownloadedAt = export.DownloadedAt;
            existing.FileAddedAt = export.FileAddedAt;
            existing.FileRemovedAt = export.FileRemovedAt;
            return;
        }

        existing.UnlinkedFilePath = export.UnlinkedFilePath;
        existing.MarkedNotDownloadedAt = export.MarkedNotDownloadedAt;
        // A download that ran in the other library does not run here
        if (export.Status != Models.Data.DownloadStatus.Downloading)
            existing.Status = export.Status;
    }

    /// <summary>Marks of the file are added; a merge never takes a mark away.</summary>
    private static void MergeMarks(ExportVideo export, Video existing)
    {
        if (export.IsArchived && !existing.IsArchived)
        {
            existing.IsArchived = true;
            existing.ArchivedAt = export.ArchivedAt;
        }

        if (export.IsNew && !existing.IsNew)
        {
            existing.IsNew = true;
            existing.NewSince = export.NewSince;
        }

        if (export.IsWatchLater && !existing.IsWatchLater)
        {
            existing.IsWatchLater = true;
            existing.WatchLaterSince = export.WatchLaterSince;
        }

        if (export.IsBookmarked && !existing.IsBookmarked)
        {
            existing.IsBookmarked = true;
            existing.BookmarkedAt = export.BookmarkedAt;
        }
    }

    private void MergeVideoData(ExportVideo export, Video existing)
    {
        // Merge strategy: keep newer data, preserve favorites and status
        if (export.DownloadedAt > existing.DownloadedAt)
        {
            existing.Title = export.Title;
            existing.Description = export.Description;
        }

        // Always update metadata that might have changed
        existing.ViewCount = export.ViewCount ?? existing.ViewCount;
        existing.LikeCount = export.LikeCount ?? existing.LikeCount;

        // Preserve favorite status (don't overwrite)
        if (export.IsFavorite && !existing.IsFavorite)
        {
            existing.IsFavorite = true;
            existing.FavoriteChangedAt = export.FavoriteChangedAt;
        }

        existing.DontCheck |= export.DontCheck;
        existing.DontDownload |= export.DontDownload;
        existing.AlwaysSimulate |= export.AlwaysSimulate;
        MergeMarks(export, existing);
        MergeDetails(export, existing);
    }

    private void MapExportToChannel(ExportChannel export, Channel channel)
    {
        channel.Name = export.Name;
        channel.ChannelId = export.ChannelId;
        channel.Description = export.Description;
        channel.ThumbnailUrl = export.ThumbnailUrl;
        channel.SubscriberCount = export.SubscriberCount;
        channel.ThumbnailFilePath = export.ThumbnailFilePath;
        channel.IsSubscribed = export.IsSubscribed;
        channel.AutoDownload = export.AutoDownload;
        channel.DontCheck = export.DontCheck;
        channel.DontDownload = export.DontDownload;
        channel.AlwaysSimulate = export.AlwaysSimulate;
        channel.DontAddVideos = export.DontAddVideos;
        channel.LastChecked = export.LastChecked;
        channel.WholeListRead = export.LastChecked == null; // the file does not say; its next check finds out
        channel.CreatedAt = export.CreatedAt;
        channel.FeedUrl = export.FeedUrl ?? channel.FeedUrl;
        ApplyFolderUrlsAndRoute(export, channel, replace: true);
    }

    /// <summary>
    /// The channel's folder, extra addresses and route. A folder that is set is never blanked by an empty one;
    /// extra addresses are added to the ones it has.
    /// </summary>
    private static void ApplyFolderUrlsAndRoute(ExportChannel export, Channel channel, bool replace)
    {
        if (!string.IsNullOrWhiteSpace(export.DownloadFolder) && (replace || string.IsNullOrWhiteSpace(channel.DownloadFolder)))
            channel.DownloadFolder = export.DownloadFolder;
        if (!string.IsNullOrWhiteSpace(export.ExtraUrls))
        {
            var known = channel.AllUrls.Select(SubscriptionUrls.Key).ToHashSet();
            var added = Channel.ParseUrls(export.ExtraUrls).Where(u => !known.Contains(SubscriptionUrls.Key(u))).ToList();
            if (added.Count > 0)
                channel.ExtraUrls = string.Join("\n", Channel.ParseUrls(channel.ExtraUrls).Concat(added));
        }

        if (!string.IsNullOrWhiteSpace(export.VpnRoute) && (replace || string.IsNullOrWhiteSpace(channel.VpnRoute)))
            channel.VpnRoute = export.VpnRoute;
        if (FileNameRules.FromJson(export.FileNames) is { } channelNames && (replace || channel.FileNames == null))
            channel.FileNames = channelNames.ToJson();
    }

    private void MergeChannelData(ExportChannel export, Channel existing)
    {
        // Merge: update metadata but preserve subscription settings
        existing.Description = export.Description;
        existing.SubscriberCount = export.SubscriberCount;

        // Only update subscription if import has it enabled
        if (export.IsSubscribed)
        {
            existing.IsSubscribed = true;
            existing.AutoDownload = export.AutoDownload;
            existing.DontCheck = export.DontCheck;
            existing.DontDownload = export.DontDownload;
            existing.AlwaysSimulate = export.AlwaysSimulate;
            existing.DontAddVideos = export.DontAddVideos;
        }

        ApplyFolderUrlsAndRoute(export, existing, replace: false);
    }

    private void MapExportToPlaylist(ExportPlaylist export, Playlist playlist)
    {
        playlist.Name = export.Name;
        playlist.PlaylistId = export.PlaylistId;
        playlist.Description = export.Description;
        playlist.ThumbnailUrl = export.ThumbnailUrl;
        playlist.IsSubscribed = export.IsSubscribed;
        playlist.AutoDownload = export.AutoDownload;
        playlist.DontCheck = export.DontCheck;
        playlist.DontDownload = export.DontDownload;
        playlist.AlwaysSimulate = export.AlwaysSimulate;
        playlist.DontAddVideos = export.DontAddVideos;
        playlist.LastChecked = export.LastChecked;
        playlist.WholeListRead = export.LastChecked == null; // the file does not say; its next check finds out
        playlist.CreatedAt = export.CreatedAt;
        playlist.FeedUrl = export.FeedUrl ?? playlist.FeedUrl;
        if (!string.IsNullOrWhiteSpace(export.DownloadFolder))
            playlist.DownloadFolder = export.DownloadFolder;
        if (!string.IsNullOrWhiteSpace(export.VpnRoute))
            playlist.VpnRoute = export.VpnRoute;
        if (FileNameRules.FromJson(export.FileNames) is { } playlistNames)
            playlist.FileNames = playlistNames.ToJson();
    }

    private void MergePlaylistData(ExportPlaylist export, Playlist existing)
    {
        existing.Description = export.Description;

        if (export.IsSubscribed)
        {
            existing.IsSubscribed = true;
            existing.AutoDownload = export.AutoDownload;
            existing.DontCheck = export.DontCheck;
            existing.DontDownload = export.DontDownload;
            existing.AlwaysSimulate = export.AlwaysSimulate;
            existing.DontAddVideos = export.DontAddVideos;
        }

        if (!string.IsNullOrWhiteSpace(export.DownloadFolder) && string.IsNullOrWhiteSpace(existing.DownloadFolder))
            existing.DownloadFolder = export.DownloadFolder;
    }

    private void MapExportToProfile(ExportDownloadProfile export, DownloadProfile profile)
    {
        profile.Format = export.Format;
        profile.VideoQuality = export.VideoQuality;
        profile.AudioQuality = export.AudioQuality;
        profile.AudioOnly = export.AudioOnly;
        profile.AudioFormat = export.AudioFormat;
        profile.EmbedSubtitles = export.EmbedSubtitles;
        profile.SubtitleLanguages = export.SubtitleLanguages;
        profile.IncludeAutoGeneratedSubtitles = export.IncludeAutoGeneratedSubtitles;
        profile.DownloadAllSubtitles = export.DownloadAllSubtitles;
        profile.SubtitleMode = export.SubtitleMode;
        profile.SubtitleFormat = export.SubtitleFormat;
        profile.SubtitleFormatList = export.SubtitleFormatList;
        profile.SponsorBlockMode = export.SponsorBlockMode;
        profile.SplitChapters = export.SplitChapters;
        profile.RemoveChapters = export.RemoveChapters;
        profile.FormatString = export.FormatString;
        profile.RemuxVideo = export.RemuxVideo;
        profile.RecodeVideo = export.RecodeVideo;
        profile.ConvertThumbnails = export.ConvertThumbnails;
        profile.ConcurrentFragments = export.ConcurrentFragments;
        profile.KeepVideo = export.KeepVideo;
        profile.FixupPolicy = export.FixupPolicy;
        profile.PostProcessorArguments = export.PostProcessorArguments;
        profile.SocketTimeoutSeconds = export.SocketTimeoutSeconds;
        profile.Retries = export.Retries;
        profile.ExtractorRetries = export.ExtractorRetries;
        profile.SourceAddress = export.SourceAddress;
        profile.IpVersion = export.IpVersion;
        profile.PlaylistStart = export.PlaylistStart;
        profile.PlaylistEnd = export.PlaylistEnd;
        profile.MaxNewDownloads = export.MaxNewDownloads;
        profile.PlaylistItems = PlaylistRange.ImportedItems(export.PlaylistStart, export.PlaylistEnd, export.PlaylistItems);
        profile.PlaylistOrder = Enum.IsDefined(export.PlaylistOrder) ? export.PlaylistOrder : PlaylistOrder.Normal;
        profile.BreakOnExisting = export.BreakOnExisting;
        profile.BreakOnReject = export.BreakOnReject;
        profile.SkipPlaylistAfterErrors = export.SkipPlaylistAfterErrors;
        profile.WritePlaylistMetafiles = export.WritePlaylistMetafiles;
        profile.ThrottledRate = export.ThrottledRate;
        profile.VideoMultistreams = export.VideoMultistreams;
        profile.PreferFreeFormats = export.PreferFreeFormats;
        profile.AllowUnplayableFormats = export.AllowUnplayableFormats;
        profile.KeepFullInfoJson = export.KeepFullInfoJson;
        profile.HlsSplitDiscontinuity = export.HlsSplitDiscontinuity;
        profile.ForceWriteArchive = export.ForceWriteArchive;
        profile.ExtractorArguments = export.ExtractorArguments;
        profile.ThumbnailPlacement = export.ThumbnailPlacement;
        profile.DescriptionPlacement = export.DescriptionPlacement;
        profile.InfoJsonPlacement = export.InfoJsonPlacement;
        profile.SubtitlePlacement = export.SubtitlePlacement;
        profile.OnlyCustomArguments = export.OnlyCustomArguments;
        profile.EmbedThumbnail = export.EmbedThumbnail;
        profile.EmbedMetadata = export.EmbedMetadata;
        profile.IsBuiltIn = export.IsBuiltIn;
        profile.IsDefault = export.IsDefault;
        profile.OutputTemplate = export.OutputTemplate;
        profile.RestrictFileNames = export.RestrictFileNames;
        profile.WindowsFileNames = export.WindowsFileNames;
        profile.MaxFileNameLength = export.MaxFileNameLength;
        profile.ReplaceCharacters = export.ReplaceCharacters;
        profile.ReplaceCharactersWith = export.ReplaceCharactersWith;
        profile.FileTypeTemplates = export.FileTypeTemplates;
        profile.FileTypeFolders = FileNameRules.ImportedFolders(export.FileTypeFolders, out var foldersRemoved);
        profile.ExactFileTypeNames = export.ExactFileTypeNames;
        if (foldersRemoved)
            _logger.LogWarning("File type folders of imported profile {Profile} left out: they name a place on the disk", export.Name);
        profile.CustomArguments = export.CustomArguments;
        // What a download would not use anyway is not kept, and neither is a file place FFmpeg would write to
        if (ProfileValidator.ValidateCustomArguments(profile.CustomArguments) is { } argumentsProblem)
        {
            _logger.LogWarning("Extra arguments of imported profile {Profile} left out: {Problem}", export.Name, argumentsProblem);
            profile.CustomArguments = null;
        }
        if (ProfileValidator.NamesAFilePlace(profile.PostProcessorArguments))
        {
            _logger.LogWarning("Post-processor arguments of imported profile {Profile} left out: they name a place on the disk", export.Name);
            profile.PostProcessorArguments = null;
        }
        profile.Description = export.Description;
        profile.CreatedAt = export.CreatedAt;
        profile.UpdatedAt = export.UpdatedAt;
    }

    #endregion

    #region Folders, rules, schedules, playlist videos (format 2.0)

    private sealed record FoldersRulesAndSchedules(
        List<ExportFolder> Folders,
        IReadOnlyDictionary<int, string> FolderPaths,
        List<ExportDownloadRule> Rules,
        List<ScheduledDownload> Schedules,
        IReadOnlyDictionary<string, List<string>> PlaylistVideoUrls);

    private async Task<FoldersRulesAndSchedules> ReadFoldersRulesAndSchedulesAsync(CancellationToken cancellationToken)
    {
        if (_contextFactory == null)
            return new FoldersRulesAndSchedules([], new Dictionary<int, string>(), [], [], new Dictionary<string, List<string>>());

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var folders = await context.Folders.AsNoTracking().ToListAsync(cancellationToken);
        var byId = folders.ToDictionary(f => f.Id);
        string PathOf(Folder folder)
        {
            var parts = new List<string> { folder.Name };
            var seen = new HashSet<int> { folder.Id };
            while (folder.ParentFolderId is int parent && byId.TryGetValue(parent, out var up) && seen.Add(up.Id))
            {
                parts.Insert(0, up.Name);
                folder = up;
            }

            return string.Join("/", parts);
        }

        var paths = folders.ToDictionary(f => f.Id, PathOf);
        var exportFolders = folders
            .Select(f => new ExportFolder
            {
                Path = paths[f.Id],
                DontCheck = f.DontCheck,
                DontDownload = f.DontDownload,
                AlwaysSimulate = f.AlwaysSimulate,
                DontAddVideos = f.DontAddVideos,
                Name = f.Name,
                Description = f.Description,
                Color = f.Color,
                Icon = f.Icon,
                SortOrder = f.SortOrder,
                CreatedAt = f.CreatedAt,
                AutoDelete = f.AutoDelete,
                AutoDeleteOlderThanDays = f.AutoDeleteOlderThanDays
            })
            .OrderBy(f => f.Path.Count(c => c == '/'))
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var rules = (await context.DownloadRules.AsNoTracking().ToListAsync(cancellationToken))
            .Select(r => new ExportDownloadRule
            {
                Name = r.Name,
                Description = r.Description,
                IsEnabled = r.IsEnabled,
                Priority = r.Priority,
                LogicOperator = r.LogicOperator.ToString(),
                ConditionsJson = r.ConditionsJson,
                ActionsJson = r.ActionsJson,
                CreatedAt = r.CreatedAt
            })
            .ToList();
        var schedules = await context.ScheduledDownloads.AsNoTracking().Include(s => s.Targets).ToListAsync(cancellationToken);
        var members = await context.Set<PlaylistVideo>().AsNoTracking()
            .OrderBy(pv => pv.Position)
            .Select(pv => new { Playlist = pv.Playlist.Url, pv.Video.Url, pv.Video.FilePath, pv.Video.UnlinkedFilePath, pv.Video.Title })
            .ToListAsync(cancellationToken);
        var playlistVideos = members.GroupBy(m => m.Playlist).ToDictionary(g => g.Key, g => g.Select(m => ExportVideo.ReferenceOf(m.Url, m.FilePath, m.UnlinkedFilePath, m.Title)).ToList());
        return new FoldersRulesAndSchedules(exportFolders, paths, rules, schedules, playlistVideos);
    }

    /// <summary>Channels by every one of their addresses, so a channel known by an extra address is found.</summary>
    private sealed class ChannelsByAddress
    {
        private readonly Dictionary<string, Channel> _byKey = new(StringComparer.Ordinal);

        public void Add(Channel channel)
        {
            foreach (var url in channel.AllUrls)
                _byKey.TryAdd(SubscriptionUrls.Key(SubscriptionUrls.NormalizeChannelUrl(url)), channel);
        }

        public Channel? Find(string url, string? extraUrls = null) =>
            Channel.ParseUrls(url + "\n" + extraUrls)
                .Select(u => _byKey.GetValueOrDefault(SubscriptionUrls.Key(SubscriptionUrls.NormalizeChannelUrl(u))))
                .FirstOrDefault(c => c != null);
    }

    private async Task<ChannelsByAddress> LoadChannelsByAddressAsync()
    {
        var channels = new ChannelsByAddress();
        foreach (var channel in await _channelRepository.GetAllAsync() ?? [])
            channels.Add(channel);
        return channels;
    }

    private static string? PathOfFolder(int? folderId, IReadOnlyDictionary<int, string> folderPaths) =>
        folderId is int id && folderPaths.TryGetValue(id, out var path) ? path : null;

    /// <summary>
    /// Links the channels and playlists of the file back to their download profiles, found by name (the profiles are
    /// imported first). One that already has a profile keeps it, unless the file overwrites; a profile the library
    /// doesn't have is left out.
    /// </summary>
    private async Task ImportProfileLinksAsync(LibraryExport export, ImportMergeStrategy strategy, ChannelsByAddress channels,
        CancellationToken cancellationToken)
    {
        if (_contextFactory == null
            || (!export.Channels.Any(c => !string.IsNullOrWhiteSpace(c.DownloadProfileName))
                && !export.Playlists.Any(p => !string.IsNullOrWhiteSpace(p.DownloadProfileName))))
            return;

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var profiles = await context.DownloadProfiles.AsNoTracking().ToDictionaryAsync(p => p.Name, p => p.Id, cancellationToken);
        bool ShouldLink(int? current, int profileId) =>
            current != profileId && (current == null || strategy == ImportMergeStrategy.Overwrite);

        var linked = 0;
        var missing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var exportChannel in export.Channels)
        {
            if (string.IsNullOrWhiteSpace(exportChannel.DownloadProfileName)
                || channels.Find(exportChannel.Url, exportChannel.ExtraUrls) is not { } known)
                continue;
            if (!profiles.TryGetValue(exportChannel.DownloadProfileName, out var profileId))
            {
                missing.Add(exportChannel.DownloadProfileName);
                continue;
            }

            var channel = await context.Channels.FirstOrDefaultAsync(c => c.Id == known.Id, cancellationToken);
            if (channel != null && ShouldLink(channel.DownloadProfileId, profileId))
            {
                channel.DownloadProfileId = profileId;
                linked++;
            }
        }

        foreach (var exportPlaylist in export.Playlists)
        {
            if (string.IsNullOrWhiteSpace(exportPlaylist.DownloadProfileName))
                continue;
            if (!profiles.TryGetValue(exportPlaylist.DownloadProfileName, out var profileId))
            {
                missing.Add(exportPlaylist.DownloadProfileName);
                continue;
            }

            var playlist = await context.Playlists.FirstOrDefaultAsync(p => p.Url == exportPlaylist.Url, cancellationToken);
            if (playlist != null && ShouldLink(playlist.DownloadProfileId, profileId))
            {
                playlist.DownloadProfileId = profileId;
                linked++;
            }
        }

        await context.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Import linked {Count} channels and playlists to their download profiles", linked);
        if (missing.Count > 0)
            _logger.LogWarning("Import found no download profile named {Profiles}; those channels and playlists keep the default",
                string.Join(", ", missing));
    }

    /// <summary>
    /// Puts the channels and playlists of the file in their library folders. One already in a folder keeps it, unless
    /// the file overwrites; a folder is never taken away.
    /// </summary>
    private async Task ImportChannelAndPlaylistFoldersAsync(LibraryExport export, ImportMergeStrategy strategy,
        IReadOnlyDictionary<string, int> folders, ChannelsByAddress channels, CancellationToken cancellationToken)
    {
        if (_contextFactory == null)
            return;

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var placed = 0;
        foreach (var exportChannel in export.Channels)
        {
            if (FolderIdOf(exportChannel.LibraryFolderPath, folders) is not int folderId
                || channels.Find(exportChannel.Url, exportChannel.ExtraUrls) is not { } known)
                continue;
            var channel = await context.Channels.FirstOrDefaultAsync(c => c.Id == known.Id, cancellationToken);
            if (channel != null && channel.LibraryFolderId != folderId
                && (channel.LibraryFolderId == null || strategy == ImportMergeStrategy.Overwrite))
            {
                channel.LibraryFolderId = folderId;
                placed++;
            }
        }

        foreach (var exportPlaylist in export.Playlists)
        {
            if (FolderIdOf(exportPlaylist.LibraryFolderPath, folders) is not int folderId)
                continue;
            var playlist = await context.Playlists.FirstOrDefaultAsync(p => p.Url == exportPlaylist.Url, cancellationToken);
            if (playlist != null && playlist.LibraryFolderId != folderId
                && (playlist.LibraryFolderId == null || strategy == ImportMergeStrategy.Overwrite))
            {
                playlist.LibraryFolderId = folderId;
                placed++;
            }
        }

        await context.SaveChangesAsync(cancellationToken);
        if (placed > 0)
            _logger.LogInformation("Import put {Count} channels and playlists in their library folders", placed);
    }

    /// <summary>
    /// Restores auto-delete of the channels, playlists and library folders of the file (new ones, or any with
    /// Overwrite). It is turned on only while auto-delete is off in Settings: then nothing is deleted until the user
    /// turns it on there, which asks first. While it is on, an import would start deleting without asking, so those
    /// items stay off with a warning; their own days are still restored.
    /// </summary>
    private async Task ImportAutoDeleteAsync(LibraryExport export, ImportMergeStrategy strategy, IReadOnlyDictionary<string, int> folders,
        ChannelsByAddress channels, ImportResult result, CancellationToken cancellationToken)
    {
        if (_contextFactory == null)
            return;

        var masterOn = _settings.AutoDeleteEnabled;
        var restored = 0;
        var leftOff = new List<string>();
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        bool Apply(string name, bool fileOn, int? fileDays, bool isOn, int? days, Action<bool, int?> set)
        {
            if (isOn && strategy != ImportMergeStrategy.Overwrite)
                return false;
            if (!isOn && !fileOn && fileDays == null)
                return false;
            // Never newly on while the master switch is on; one already on stays on
            var on = fileOn && (!masterOn || isOn);
            if (fileOn && masterOn && !isOn)
                leftOff.Add(name);
            var newDays = fileDays ?? days;
            if (on == isOn && newDays == days)
                return false;
            set(on, newDays);
            return true;
        }

        foreach (var exportChannel in export.Channels)
        {
            if (channels.Find(exportChannel.Url, exportChannel.ExtraUrls) is not { } known)
                continue;
            var channel = await context.Channels.FirstOrDefaultAsync(c => c.Id == known.Id, cancellationToken);
            if (channel != null && Apply($"channel {channel.Name}", exportChannel.AutoDelete, exportChannel.AutoDeleteOlderThanDays,
                    channel.AutoDelete, channel.AutoDeleteOlderThanDays, (on, days) => (channel.AutoDelete, channel.AutoDeleteOlderThanDays) = (on, days)))
                restored++;
        }

        foreach (var exportPlaylist in export.Playlists)
        {
            var playlist = await context.Playlists.FirstOrDefaultAsync(p => p.Url == exportPlaylist.Url, cancellationToken);
            if (playlist != null && Apply($"playlist {playlist.Name}", exportPlaylist.AutoDelete, exportPlaylist.AutoDeleteOlderThanDays,
                    playlist.AutoDelete, playlist.AutoDeleteOlderThanDays, (on, days) => (playlist.AutoDelete, playlist.AutoDeleteOlderThanDays) = (on, days)))
                restored++;
        }

        // Of folders whose paths differ only in case, the first counts, as when they were made
        foreach (var exportFolder in export.Folders.DistinctBy(f => f.Path.Trim('/'), StringComparer.OrdinalIgnoreCase))
        {
            if (FolderIdOf(exportFolder.Path, folders) is not int folderId)
                continue;
            var folder = await context.Folders.FirstOrDefaultAsync(f => f.Id == folderId, cancellationToken);
            if (folder != null && Apply($"library folder {exportFolder.Path}", exportFolder.AutoDelete, exportFolder.AutoDeleteOlderThanDays,
                    folder.AutoDelete, folder.AutoDeleteOlderThanDays, (on, days) => (folder.AutoDelete, folder.AutoDeleteOlderThanDays) = (on, days)))
                restored++;
        }

        await context.SaveChangesAsync(cancellationToken);
        if (restored > 0)
            _logger.LogInformation("Import restored auto-delete of {Count} channels, playlists and library folders (master switch {Master})",
                restored, masterOn ? "on" : "off");
        if (leftOff.Count > 0)
        {
            _logger.LogWarning("Import left auto-delete off for {Count} items because auto-delete is on in Settings: {Items}",
                leftOff.Count, string.Join(", ", leftOff));
            result.Warnings.Add($"Auto-delete was not turned on for {leftOff.Count} item(s) ({string.Join(", ", leftOff.Take(5))}{(leftOff.Count > 5 ? ", …" : "")}) " +
                                "because auto-delete is on in Settings and would start deleting without asking. Turn it on for each in its menu (Auto-delete…).");
        }
    }

    private static int? FolderIdOf(string? path, IReadOnlyDictionary<string, int> folders) =>
        !string.IsNullOrWhiteSpace(path) && folders.TryGetValue(path.Trim('/'), out var id) ? id : null;

    /// <summary>
    /// Makes the library folders of the file that are missing (and those videos are filed in), and returns every
    /// folder by its path. Folders are matched by path, so importing twice adds none.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, int>> ImportFoldersAsync(List<ExportFolder> exportFolders, List<ExportVideo> videos,
        ImportResult result, CancellationToken cancellationToken, IEnumerable<string?>? otherPaths = null)
    {
        var byPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (_contextFactory == null)
        {
            if (exportFolders.Count > 0)
                result.Warnings.Add("Library folders were not imported (no database).");
            return byPath;
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var existing = await context.Folders.ToListAsync(cancellationToken);
        var byId = existing.ToDictionary(f => f.Id);
        foreach (var folder in existing)
        {
            var parts = new List<string> { folder.Name };
            var current = folder;
            var seen = new HashSet<int> { folder.Id };
            while (current.ParentFolderId is int parent && byId.TryGetValue(parent, out var up) && seen.Add(up.Id))
            {
                parts.Insert(0, up.Name);
                current = up;
            }

            byPath.TryAdd(string.Join("/", parts), folder.Id);
        }

        // Folders whose paths differ only in case are one here; the first says what it is like
        var described = new Dictionary<string, ExportFolder>(StringComparer.OrdinalIgnoreCase);
        foreach (var exportFolder in exportFolders)
            described.TryAdd(exportFolder.Path.Trim('/'), exportFolder);
        var wanted = described.Keys
            .Concat(videos.Select(v => v.FolderPath).Concat(otherPaths ?? []).Select(p => p?.Trim('/'))
                .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p.Count(c => c == '/'));
        foreach (var path in wanted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            int? parentId = null;
            for (var depth = 1; depth <= parts.Length; depth++)
            {
                var partial = string.Join("/", parts.Take(depth));
                if (byPath.TryGetValue(partial, out var id))
                {
                    if (depth == parts.Length && described.ContainsKey(partial))
                        result.Statistics.FoldersSkipped++;
                    parentId = id;
                    continue;
                }

                described.TryGetValue(partial, out var info);
                var folder = new Folder
                {
                    Name = parts[depth - 1],
                    ParentFolderId = parentId,
                    Description = info?.Description,
                    Color = info?.Color,
                    Icon = info?.Icon,
                    DontCheck = info?.DontCheck ?? false,
                    DontDownload = info?.DontDownload ?? false,
                    AlwaysSimulate = info?.AlwaysSimulate ?? false,
                    DontAddVideos = info?.DontAddVideos ?? false,
                    SortOrder = info?.SortOrder ?? 0,
                    CreatedAt = info?.CreatedAt is { } created && created != default ? created : DateTime.UtcNow
                };
                context.Folders.Add(folder);
                await context.SaveChangesAsync(cancellationToken);
                byPath[partial] = folder.Id;
                parentId = folder.Id;
                result.Statistics.FoldersImported++;
            }
        }

        _logger.LogDebug("Library folders: {Imported} made, {Skipped} already there", result.Statistics.FoldersImported, result.Statistics.FoldersSkipped);
        return byPath;
    }

    /// <summary>Puts the videos of each playlist back in it (new playlists, or any with Update or Replace).</summary>
    private async Task ImportPlaylistVideosAsync(LibraryExport export, ImportMergeStrategy strategy, ImportResult result,
        VideosByReference videos, CancellationToken cancellationToken)
    {
        if (_contextFactory == null)
            return;
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        foreach (var exportPlaylist in export.Playlists.Where(p => p.VideoUrls.Count > 0))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var playlist = await context.Playlists.AsNoTracking().FirstOrDefaultAsync(p => p.Url == exportPlaylist.Url, cancellationToken);
            if (playlist == null)
                continue;
            var member = await context.Set<PlaylistVideo>().AnyAsync(pv => pv.PlaylistId == playlist.Id, cancellationToken);
            // A list of names changes nothing of a playlist it knows, but the videos it misses are added
            if (member && strategy == ImportMergeStrategy.Skip && !export.NamesOnly)
                continue;
            var byAddress = (await context.Videos.AsNoTracking().Where(v => exportPlaylist.VideoUrls.Contains(v.Url))
                    .Select(v => new { v.Id, v.Url }).ToListAsync(cancellationToken))
                .ToLookup(v => v.Url, v => v.Id, StringComparer.Ordinal);
            // In the order of the file, which is the playlist's
            var ids = exportPlaylist.VideoUrls.SelectMany(reference =>
                videos.IdWithoutAddress(reference) is int id ? [id] : byAddress[reference]).ToList();
            try
            {
                await _playlistRepository.AddVideosAsync(playlist.Id, ids);
            }
            catch (Exception ex)
            {
                result.Statistics.Failed++;
                result.Warnings.Add($"The videos of playlist {exportPlaylist.Name} could not be added: {ex.Message}");
                _logger.LogWarning("Could not add the videos of playlist {Playlist}: {Error}", exportPlaylist.Name, ex.Message);
            }
        }
    }

    /// <summary>Download rules (by name) and schedules (by name), with their channel by any of its addresses.</summary>
    private async Task ImportRulesAndSchedulesAsync(LibraryExport export, ImportMergeStrategy strategy, ImportResult result,
        ChannelsByAddress channels, IReadOnlyDictionary<string, int> folders, CancellationToken cancellationToken)
    {
        if (_contextFactory == null || (export.DownloadRules.Count == 0 && export.ScheduledDownloads.Count == 0))
            return;

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        foreach (var rule in export.DownloadRules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var existing = await context.DownloadRules.FirstOrDefaultAsync(r => r.Name == rule.Name, cancellationToken);
            if (existing != null && strategy == ImportMergeStrategy.Skip)
            {
                result.Statistics.DownloadRulesSkipped++;
                continue;
            }

            var target = existing ?? new DownloadRule { Name = rule.Name, ConditionsJson = rule.ConditionsJson, ActionsJson = rule.ActionsJson };
            target.Description = rule.Description;
            target.IsEnabled = rule.IsEnabled;
            target.Priority = rule.Priority;
            target.LogicOperator = Enum.TryParse<RuleLogicOperator>(rule.LogicOperator, true, out var logic) ? logic : RuleLogicOperator.All;
            target.ConditionsJson = rule.ConditionsJson;
            target.ActionsJson = rule.ActionsJson;
            if (existing == null)
            {
                target.CreatedAt = rule.CreatedAt == default ? DateTime.UtcNow : rule.CreatedAt;
                context.DownloadRules.Add(target);
                result.Statistics.DownloadRulesImported++;
            }
            else
            {
                target.UpdatedAt = DateTime.UtcNow;
                result.Statistics.DownloadRulesUpdated++;
            }
        }

        var profiles = await context.DownloadProfiles.AsNoTracking().ToDictionaryAsync(p => p.Name, p => p.Id, cancellationToken);
        foreach (var schedule in export.ScheduledDownloads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var existing = await context.ScheduledDownloads.Include(s => s.Targets)
                .FirstOrDefaultAsync(s => s.Name == schedule.Name, cancellationToken);
            if (existing != null && strategy == ImportMergeStrategy.Skip)
            {
                result.Statistics.SchedulesSkipped++;
                continue;
            }

            var channel = string.IsNullOrWhiteSpace(schedule.ChannelUrl) ? null : channels.Find(schedule.ChannelUrl);
            if (!string.IsNullOrWhiteSpace(schedule.ChannelUrl) && channel == null && string.IsNullOrWhiteSpace(schedule.Url))
            {
                result.Statistics.Failed++;
                result.Warnings.Add($"Schedule {schedule.Name} was not imported: its channel {schedule.ChannelUrl} is not in the library.");
                continue;
            }

            var target = existing ?? new ScheduledDownload { Name = schedule.Name };
            target.Url = schedule.Url;
            target.ChannelId = channel?.Id;
            target.ScheduleType = Enum.TryParse<ScheduleType>(schedule.ScheduleType, true, out var type) ? type : ScheduleType.Daily;
            target.CronExpression = schedule.CronExpression;
            target.NextRunTime = schedule.NextRunTime == default ? DateTime.UtcNow.AddDays(1) : schedule.NextRunTime;
            target.IsEnabled = schedule.IsEnabled;
            target.DownloadProfileId = schedule.DownloadProfileName != null && profiles.TryGetValue(schedule.DownloadProfileName, out var profileId) ? profileId : null;
            target.TargetKind = Enum.TryParse<ScheduleTargetKind>(schedule.TargetKind, true, out var kind) ? kind : ScheduleTargetKind.Chosen;
            target.Mode = Enum.TryParse<ScheduleMode>(schedule.Mode, true, out var mode) ? mode : ScheduleMode.CheckAndDownload;
            target.CustomDownloadId = target.Mode == ScheduleMode.CustomDownload ? FindCustomDownloadId(schedule, result) : null;
            target.IntervalMinutes = schedule.IntervalMinutes;
            target.Weekdays = Enum.TryParse<ScheduleWeekdays>(schedule.Weekdays, true, out var days) ? days : ScheduleWeekdays.None;
            target.LimitVideos = schedule.LimitVideos;
            target.LimitMegabytes = schedule.LimitMegabytes;
            target.LimitMinutes = schedule.LimitMinutes;
            target.QuitWhenFinished = schedule.QuitWhenFinished;
            target.StartDelayMinutes = Math.Clamp(schedule.StartDelayMinutes, 0, 1440);
            target.Priority = Enum.TryParse<SchedulePriority>(schedule.Priority, true, out var priority) ? priority : SchedulePriority.Normal;
            target.SpeedLimitKbps = schedule.SpeedLimitKbps;
            target.MaxDownloadsAtOnce = schedule.MaxDownloadsAtOnce;
            target.SkipWhenBusy = schedule.SkipWhenBusy;
            target.Exclusive = schedule.Exclusive;
            target.ReadWholeList = schedule.ReadWholeList;
            await SetScheduleTargetsAsync(context, target, schedule, channels, folders, export.IsPart, result, cancellationToken);
            if (existing == null)
            {
                target.CreatedAt = schedule.CreatedAt == default ? DateTime.UtcNow : schedule.CreatedAt;
                context.ScheduledDownloads.Add(target);
                result.Statistics.SchedulesImported++;
            }
            else
            {
                target.UpdatedAt = DateTime.UtcNow;
                result.Statistics.SchedulesUpdated++;
            }
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// The custom download of Settings the file's schedule runs: the one with its id, else the only one with its name.
    /// Neither: the file's id is kept with a warning, and the schedule checks and downloads as usual.
    /// </summary>
    private string? FindCustomDownloadId(ExportScheduledDownload schedule, ImportResult result)
    {
        if (CustomDownloads.Find(_settings, schedule.CustomDownloadId) is { } same)
            return same.Id;

        var named = string.IsNullOrWhiteSpace(schedule.CustomDownloadName) ? []
            : (_settings.CustomDownloads ?? []).Where(c => string.Equals(ArabicMarks.Without(c.Name), ArabicMarks.Without(schedule.CustomDownloadName), StringComparison.InvariantCultureIgnoreCase)).ToList();
        if (named.Count == 1)
            return named[0].Id;

        result.Warnings.Add($"Schedule {schedule.Name}: its custom download {schedule.CustomDownloadName ?? "(removed)"} is not in Settings. " +
            "It checks and downloads as usual until you choose another one.");
        _logger.LogWarning("Schedule {Schedule}: custom download {Name} ({Id}) is not in Settings ({Count} with its name)",
            schedule.Name, schedule.CustomDownloadName ?? "(none)", schedule.CustomDownloadId ?? "(none)", named.Count);
        return schedule.CustomDownloadId;
    }

    /// <summary>
    /// Gives a schedule the channels, playlists and library folders of the file, found by address or path. One that is not in the library is
    /// left out with a warning. When only a part of the file is imported (<paramref name="addOnly"/>), the targets it has stay.
    /// </summary>
    private static async Task SetScheduleTargetsAsync(MakeItOfflineDbContext context, ScheduledDownload target, ExportScheduledDownload schedule,
        ChannelsByAddress channels, IReadOnlyDictionary<string, int> folders, bool addOnly, ImportResult result, CancellationToken cancellationToken)
    {
        if (schedule.TargetChannelUrls.Count == 0 && schedule.TargetPlaylistUrls.Count == 0 && schedule.TargetFolderPaths.Count == 0)
            return;

        if (!addOnly)
            target.Targets.Clear();
        void Add(ScheduledDownloadTarget added)
        {
            if (!target.Targets.Any(t => (t.ChannelId, t.PlaylistId, t.FolderId) == (added.ChannelId, added.PlaylistId, added.FolderId)))
                target.Targets.Add(added);
        }

        foreach (var url in schedule.TargetChannelUrls)
        {
            if (channels.Find(url) is { } channel)
                Add(new ScheduledDownloadTarget { ChannelId = channel.Id });
            else
                result.Warnings.Add($"Schedule {schedule.Name}: its channel {url} is not in the library.");
        }

        foreach (var url in schedule.TargetPlaylistUrls)
        {
            var playlist = await context.Playlists.AsNoTracking().FirstOrDefaultAsync(p => p.Url == url, cancellationToken);
            if (playlist != null)
                Add(new ScheduledDownloadTarget { PlaylistId = playlist.Id });
            else
                result.Warnings.Add($"Schedule {schedule.Name}: its playlist {url} is not in the library.");
        }

        foreach (var path in schedule.TargetFolderPaths)
        {
            if (FolderIdOf(path, folders) is int folderId)
                Add(new ScheduledDownloadTarget { FolderId = folderId });
            else
                result.Warnings.Add($"Schedule {schedule.Name}: its library folder {path} is not in the library.");
        }
    }

    /// <summary>
    /// Reads an export of this format (any version) or a file written by the old Export Data button, which had no
    /// metadata block and its own field names; or a CSV or text export, or an export of Tartube.
    /// </summary>
    internal static async Task<LibraryExport?> ReadExportAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        buffer.Position = 0;
        if (FirstCharacter(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)) is not ('{' or '['))
        {
            var text = DecodeText(buffer.ToArray());
            return LibraryListFormat.TryRead(text) ?? TartubeExportFormat.TryReadText(text);
        }

        using var document = await JsonDocument.ParseAsync(buffer, cancellationToken: cancellationToken);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        if (root.EnumerateObject().Any(p => p.Name.Equals("Metadata", StringComparison.OrdinalIgnoreCase)))
            return root.Deserialize<LibraryExport>(JsonOptions);
        return TartubeExportFormat.TryReadJson(root) ?? LegacyExportFormat.TryRead(root);
    }

    private static char FirstCharacter(ReadOnlySpan<byte> text)
    {
        if (text.StartsWith(Encoding.UTF8.Preamble))
            text = text[Encoding.UTF8.Preamble.Length..];
        text = text.TrimStart(" \t\r\n"u8);
        return text.IsEmpty ? '{' : (char)text[0]; // an empty file is refused as JSON
    }

    /// <summary>UTF-8, or the system's older encoding: Tartube on Windows writes its CSV and text files in that.</summary>
    private static string DecodeText(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            var encoding = CodePagesEncodingProvider.Instance.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage) ?? Encoding.Latin1;
            return encoding.GetString(bytes);
        }
    }

    #endregion

    private string GetApplicationVersion()
    {
        var version = typeof(LibraryExportService).Assembly.GetName().Version;
        return version?.ToString() ?? "0.1.0";
    }
}
