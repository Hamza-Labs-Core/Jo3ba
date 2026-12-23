using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for storage management operations
/// Provides functionality for analyzing disk usage, finding duplicates, and cleaning up orphaned files
/// </summary>
public class StorageService : IStorageService
{
    private readonly IVideoRepository _videoRepository;
    private readonly AppSettings _settings;
    private readonly ILoggerService _logger;

    private string DownloadFolder => string.IsNullOrWhiteSpace(_settings.DownloadFolder)
        ? AppPaths.DefaultDownloadFolder
        : _settings.DownloadFolder;

    /// <summary>A path of the library: one that is not a full path is in the download folder.</summary>
    private string FullPath(string? stored) => LibraryVideoRemover.FullPath(stored, DownloadFolder) ?? stored ?? string.Empty;

    public StorageService(
        IVideoRepository videoRepository,
        AppSettings settings,
        ILoggerService logger)
    {
        _videoRepository = videoRepository ?? throw new ArgumentNullException(nameof(videoRepository));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _logger.LogInformation("StorageService initialized: DownloadFolder={DownloadFolder}", DownloadFolder);
    }

    /// <inheritdoc/>
    public async Task<StorageStatistics> GetStorageStatisticsAsync()
    {
        _logger.LogInformation("GetStorageStatisticsAsync: Starting storage analysis");

        var stats = new StorageStatistics();

        try
        {
            // Get drive information
            var downloadFolder = DownloadFolder;
            var driveInfo = new DriveInfo(Path.GetPathRoot(downloadFolder) ?? downloadFolder);
            stats.TotalSpaceBytes = driveInfo.TotalSize;
            stats.FreeSpaceBytes = driveInfo.AvailableFreeSpace;
            stats.UsedSpaceBytes = stats.TotalSpaceBytes - stats.FreeSpaceBytes;

            _logger.LogDebug("Drive statistics: Total={TotalGB}GB, Free={FreeGB}GB, Used={UsedGB}GB",
                stats.TotalSpaceBytes / 1024.0 / 1024.0 / 1024.0,
                stats.FreeSpaceBytes / 1024.0 / 1024.0 / 1024.0,
                stats.UsedSpaceBytes / 1024.0 / 1024.0 / 1024.0);

            // Get all videos
            var allVideos = await _videoRepository.GetAllAsync();
            var videosList = allVideos.ToList();

            // Calculate video statistics
            var videosWithFiles = videosList.Where(v => !string.IsNullOrEmpty(v.FilePath) && v.FileSizeBytes.HasValue).ToList();
            stats.VideoCount = videosWithFiles.Count;
            stats.TotalVideoSizeBytes = videosWithFiles.Sum(v => v.FileSizeBytes ?? 0);

            _logger.LogDebug("Video statistics: Count={Count}, TotalSize={TotalMB}MB",
                stats.VideoCount,
                stats.TotalVideoSizeBytes / 1024.0 / 1024.0);

            // Count thumbnail files
            var thumbnailsFolder = Path.Combine(downloadFolder, ".thumbs");
            if (Directory.Exists(thumbnailsFolder))
            {
                var thumbnailFiles = Directory.GetFiles(thumbnailsFolder, "*.*", SearchOption.AllDirectories);
                stats.ThumbnailCount = thumbnailFiles.Length;
                stats.TotalThumbnailSizeBytes = thumbnailFiles.Sum(f => new FileInfo(f).Length);

                _logger.LogDebug("Thumbnail statistics: Count={Count}, TotalSize={TotalKB}KB",
                    stats.ThumbnailCount,
                    stats.TotalThumbnailSizeBytes / 1024.0);
            }

            // Count subtitle files from database
            var videosWithSubtitles = videosList.Where(v => v.SubtitleFiles.Any()).ToList();
            stats.SubtitleCount = videosWithSubtitles.Sum(v => v.SubtitleFiles.Count);
            stats.TotalSubtitleSizeBytes = videosWithSubtitles
                .SelectMany(v => v.SubtitleFiles)
                .Sum(s => s.FileSizeBytes);

            _logger.LogDebug("Subtitle statistics: Count={Count}, TotalSize={TotalKB}KB",
                stats.SubtitleCount,
                stats.TotalSubtitleSizeBytes / 1024.0);

            // Detect orphaned files
            var orphanedInfo = await GetOrphanedFilesInfoAsync(videosList);
            stats.OrphanedFileCount = orphanedInfo.Count;
            stats.OrphanedFileSizeBytes = orphanedInfo.TotalSize;

            _logger.LogDebug("Orphaned files: Count={Count}, TotalSize={TotalMB}MB",
                stats.OrphanedFileCount,
                stats.OrphanedFileSizeBytes / 1024.0 / 1024.0);

            // Detect missing files
            stats.MissingFileCount = videosList.Count(v =>
                !string.IsNullOrEmpty(v.FilePath) &&
                !File.Exists(FullPath(v.FilePath)));

            _logger.LogInformation("GetStorageStatisticsAsync: Analysis complete. Videos={VideoCount}, Orphaned={OrphanedCount}, Missing={MissingCount}",
                stats.VideoCount,
                stats.OrphanedFileCount,
                stats.MissingFileCount);

            return stats;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GetStorageStatisticsAsync: Failed to get storage statistics");
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<Dictionary<string, long>> GetVideoSizesByFolderAsync()
    {
        _logger.LogInformation("GetVideoSizesByFolderAsync: Starting folder analysis");

        try
        {
            var allVideos = await _videoRepository.GetAllAsync();
            var videosWithFiles = allVideos
                .Where(v => !string.IsNullOrEmpty(v.FilePath) && v.FileSizeBytes.HasValue)
                .ToList();

            var downloadFolder = DownloadFolder;
            var result = videosWithFiles
                .GroupBy(v => Path.GetDirectoryName(FullPath(v.FilePath)) ?? downloadFolder)
                .ToDictionary(
                    g => g.Key,
                    g => g.Sum(v => v.FileSizeBytes ?? 0)
                );

            _logger.LogInformation("GetVideoSizesByFolderAsync: Found {FolderCount} folders",
                result.Count);

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GetVideoSizesByFolderAsync: Failed to analyze folders");
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<List<Video>> GetLargestVideosAsync(int count)
    {
        _logger.LogInformation("GetLargestVideosAsync: Finding top {Count} largest videos", count);

        try
        {
            var allVideos = await _videoRepository.GetAllAsync();
            var result = allVideos
                .Where(v => v.FileSizeBytes.HasValue && v.FileSizeBytes.Value > 0)
                .OrderByDescending(v => v.FileSizeBytes)
                .Take(count)
                .ToList();

            _logger.LogInformation("GetLargestVideosAsync: Found {Count} videos",
                result.Count);

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GetLargestVideosAsync: Failed to get largest videos");
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<List<Video>> GetOldestVideosAsync(int count)
    {
        _logger.LogInformation("GetOldestVideosAsync: Finding top {Count} oldest videos", count);

        try
        {
            var allVideos = await _videoRepository.GetAllAsync();
            var result = allVideos
                .Where(v => v.DownloadedAt.HasValue)
                .OrderBy(v => v.DownloadedAt)
                .Take(count)
                .ToList();

            _logger.LogInformation("GetOldestVideosAsync: Found {Count} videos",
                result.Count);

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GetOldestVideosAsync: Failed to get oldest videos");
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<List<List<Video>>> GetDuplicatesByHashAsync()
    {
        _logger.LogInformation("GetDuplicatesByHashAsync: Searching for duplicate videos");

        try
        {
            var allVideos = await _videoRepository.GetAllAsync();
            var videosWithHash = allVideos
                .Where(v => !string.IsNullOrEmpty(v.FileHash))
                .ToList();

            var duplicateGroups = videosWithHash
                .GroupBy(v => v.FileHash)
                .Where(g => g.Count() > 1)
                .Select(g => g.ToList())
                .ToList();

            _logger.LogInformation("GetDuplicatesByHashAsync: Found {GroupCount} duplicate groups with {TotalDuplicates} total duplicates",
                duplicateGroups.Count,
                duplicateGroups.Sum(g => g.Count));

            return duplicateGroups;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GetDuplicatesByHashAsync: Failed to find duplicates");
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<int> CleanupOrphanedFilesAsync()
    {
        _logger.LogInformation("CleanupOrphanedFilesAsync: Starting orphaned file cleanup");

        try
        {
            var allVideos = await _videoRepository.GetAllAsync();
            var videosList = allVideos.ToList();

            var orphanedFiles = await GetOrphanedFilesAsync(videosList);
            var deletedCount = 0;

            foreach (var orphanedFile in orphanedFiles)
            {
                try
                {
                    File.Delete(orphanedFile);
                    deletedCount++;
                    _logger.LogDebug("Deleted orphaned file: {FilePath}", orphanedFile);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Failed to delete orphaned file: {FilePath}, Error: {Error}", orphanedFile, ex.Message);
                }
            }

            _logger.LogInformation("CleanupOrphanedFilesAsync: Deleted {DeletedCount} orphaned files",
                deletedCount);

            return deletedCount;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CleanupOrphanedFilesAsync: Failed to cleanup orphaned files");
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<int> CleanupMissingVideosAsync()
    {
        _logger.LogInformation("CleanupMissingVideosAsync: Starting missing video cleanup");

        try
        {
            var allVideos = await _videoRepository.GetAllAsync();
            var missingVideos = allVideos
                .Where(v => !string.IsNullOrEmpty(v.FilePath) && !File.Exists(FullPath(v.FilePath)))
                .ToList();

            var cleanedCount = 0;

            foreach (var video in missingVideos)
            {
                try
                {
                    await _videoRepository.DeleteAsync(video.Id);
                    cleanedCount++;
                    _logger.LogDebug("Deleted missing video entry: VideoId={VideoId}, Title={Title}, FilePath={FilePath}",
                        video.Id, video.Title, video.FilePath ?? "null");
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Failed to delete missing video entry: VideoId={VideoId}, Error: {Error}",
                        video.Id, ex.Message);
                }
            }

            _logger.LogInformation("CleanupMissingVideosAsync: Cleaned up {CleanedCount} missing video entries",
                cleanedCount);

            return cleanedCount;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CleanupMissingVideosAsync: Failed to cleanup missing videos");
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<long> CalculateFolderSizeAsync(string path)
    {
        _logger.LogDebug("CalculateFolderSizeAsync: Calculating size for {Path}", path);

        if (!Directory.Exists(path))
        {
            _logger.LogError("CalculateFolderSizeAsync: Directory does not exist: {Path}", path);
            throw new DirectoryNotFoundException($"Directory not found: {path}");
        }

        return await Task.Run(() =>
        {
            try
            {
                var directoryInfo = new DirectoryInfo(path);
                var size = directoryInfo.EnumerateFiles("*.*", SearchOption.AllDirectories)
                    .Sum(file => file.Length);

                _logger.LogDebug("CalculateFolderSizeAsync: Folder size={SizeMB}MB for {Path}",
                    size / 1024.0 / 1024.0, path);

                return size;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "CalculateFolderSizeAsync: Failed to calculate folder size: {Path}", path);
                throw;
            }
        });
    }

    #region Private Helper Methods

    /// <summary>
    /// Get list of orphaned files (files not tracked in database)
    /// </summary>
    private async Task<List<string>> GetOrphanedFilesAsync(List<Video> videos)
    {
        return await Task.Run(() =>
        {
            var downloadFolder = DownloadFolder;
            if (!Directory.Exists(downloadFolder))
            {
                return new List<string>();
            }

            // Get all tracked file paths
            var trackedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var video in videos)
            {
                if (!string.IsNullOrEmpty(video.FilePath))
                {
                    trackedPaths.Add(FullPath(video.FilePath));
                }

                if (!string.IsNullOrEmpty(video.ThumbnailFilePath))
                {
                    trackedPaths.Add(FullPath(video.ThumbnailFilePath));
                }

                if (!string.IsNullOrEmpty(video.InfoJsonPath))
                {
                    trackedPaths.Add(FullPath(video.InfoJsonPath));
                }

                // The file of a video marked as not downloaded is kept
                if (!string.IsNullOrEmpty(video.UnlinkedFilePath))
                {
                    trackedPaths.Add(FullPath(video.UnlinkedFilePath));
                }

                if (!string.IsNullOrEmpty(video.PartialFilePath))
                {
                    trackedPaths.Add(FullPath(video.PartialFilePath));
                }

                trackedPaths.UnionWith(Data.SeparateFiles.Read(video.SeparateFiles));

                foreach (var subtitle in video.SubtitleFiles)
                {
                    if (!string.IsNullOrEmpty(subtitle.FilePath))
                    {
                        trackedPaths.Add(FullPath(subtitle.FilePath));
                    }
                }
            }

            // Get all files in download folder
            var allFiles = Directory.GetFiles(downloadFolder, "*.*", SearchOption.TopDirectoryOnly)
                .Where(f =>
                {
                    var ext = Path.GetExtension(f).ToLowerInvariant();
                    // Only consider video and related files, not system files
                    return ext == ".mp4" || ext == ".mkv" || ext == ".webm" ||
                           ext == ".avi" || ext == ".mov" || ext == ".flv" ||
                           ext == ".json" || ext == ".part";
                })
                .ToList();

            // Find orphaned files
            var orphanedFiles = allFiles
                .Where(f => !trackedPaths.Contains(f))
                .ToList();

            return orphanedFiles;
        });
    }

    /// <summary>
    /// Get orphaned files information (count and total size)
    /// </summary>
    private async Task<(int Count, long TotalSize)> GetOrphanedFilesInfoAsync(List<Video> videos)
    {
        var orphanedFiles = await GetOrphanedFilesAsync(videos);

        var totalSize = 0L;
        foreach (var file in orphanedFiles)
        {
            try
            {
                var fileInfo = new FileInfo(file);
                totalSize += fileInfo.Length;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Failed to get file size for orphaned file: {FilePath}, Error: {Error}", file, ex.Message);
            }
        }

        return (orphanedFiles.Count, totalSize);
    }

    #endregion
}
