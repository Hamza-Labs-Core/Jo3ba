using System;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Represents storage statistics for the download folder and video library
/// Provides comprehensive metrics about disk usage, video files, thumbnails, subtitles, and orphaned files
/// </summary>
public class StorageStatistics : ShownItem
{
    /// <summary>
    /// Total disk space available on the download folder's drive (in bytes)
    /// </summary>
    public long TotalSpaceBytes { get; set; }

    /// <summary>
    /// Used disk space on the download folder's drive (in bytes)
    /// </summary>
    public long UsedSpaceBytes { get; set; }

    /// <summary>
    /// Free disk space on the download folder's drive (in bytes)
    /// </summary>
    public long FreeSpaceBytes { get; set; }

    /// <summary>
    /// Number of video files in the library
    /// </summary>
    public int VideoCount { get; set; }

    /// <summary>
    /// Total size of all video files (in bytes)
    /// </summary>
    public long TotalVideoSizeBytes { get; set; }

    /// <summary>
    /// Number of thumbnail files in the library
    /// </summary>
    public int ThumbnailCount { get; set; }

    /// <summary>
    /// Total size of all thumbnail files (in bytes)
    /// </summary>
    public long TotalThumbnailSizeBytes { get; set; }

    /// <summary>
    /// Number of subtitle files in the library
    /// </summary>
    public int SubtitleCount { get; set; }

    /// <summary>
    /// Total size of all subtitle files (in bytes)
    /// </summary>
    public long TotalSubtitleSizeBytes { get; set; }

    /// <summary>
    /// Number of orphaned files (files on disk not referenced in database)
    /// </summary>
    public int OrphanedFileCount { get; set; }

    /// <summary>
    /// Total size of orphaned files (in bytes)
    /// </summary>
    public long OrphanedFileSizeBytes { get; set; }

    /// <summary>
    /// Number of missing files (database entries with no corresponding file on disk)
    /// </summary>
    public int MissingFileCount { get; set; }

    /// <summary>
    /// Percentage of disk space used (0-100)
    /// </summary>
    public double UsedSpacePercentage => TotalSpaceBytes > 0
        ? (double)UsedSpaceBytes / TotalSpaceBytes * 100
        : 0;

    /// <summary>
    /// Percentage of disk space free (0-100)
    /// </summary>
    public double FreeSpacePercentage => TotalSpaceBytes > 0
        ? (double)FreeSpaceBytes / TotalSpaceBytes * 100
        : 0;

    /// <summary>
    /// Average video file size in bytes
    /// </summary>
    public long AverageVideoSizeBytes => VideoCount > 0
        ? TotalVideoSizeBytes / VideoCount
        : 0;

    /// <summary>
    /// Get formatted total space (e.g., "500 GB")
    /// </summary>
    public string GetFormattedTotalSpace() => FormatBytes(TotalSpaceBytes);

    /// <summary>
    /// Get formatted used space (e.g., "250 GB")
    /// </summary>
    public string GetFormattedUsedSpace() => FormatBytes(UsedSpaceBytes);

    /// <summary>
    /// Get formatted free space (e.g., "250 GB")
    /// </summary>
    public string GetFormattedFreeSpace() => FormatBytes(FreeSpaceBytes);

    /// <summary>
    /// Get formatted total video size (e.g., "100 GB")
    /// </summary>
    public string GetFormattedTotalVideoSize() => FormatBytes(TotalVideoSizeBytes);

    /// <summary>
    /// Get formatted total thumbnail size (e.g., "50 MB")
    /// </summary>
    public string GetFormattedTotalThumbnailSize() => FormatBytes(TotalThumbnailSizeBytes);

    /// <summary>
    /// Get formatted total subtitle size (e.g., "10 MB")
    /// </summary>
    public string GetFormattedTotalSubtitleSize() => FormatBytes(TotalSubtitleSizeBytes);

    /// <summary>
    /// Get formatted orphaned files size (e.g., "5 MB")
    /// </summary>
    public string GetFormattedOrphanedFilesSize() => FormatBytes(OrphanedFileSizeBytes);

    /// <summary>
    /// Get formatted average video size (e.g., "500 MB")
    /// </summary>
    public string GetFormattedAverageVideoSize() => FormatBytes(AverageVideoSizeBytes);

    /// <summary>
    /// Get formatted used space percentage (e.g., "50.0%")
    /// </summary>
    public string GetFormattedUsedSpacePercentage() => $"{UsedSpacePercentage:F1}%";

    /// <summary>
    /// Get formatted free space percentage (e.g., "50.0%")
    /// </summary>
    public string GetFormattedFreeSpacePercentage() => $"{FreeSpacePercentage:F1}%";

    /// <summary>
    /// Format bytes to human-readable string with appropriate unit
    /// </summary>
    /// <param name="bytes">Number of bytes</param>
    /// <returns>Formatted string (e.g., "1.5 GB")</returns>
    private static string FormatBytes(long bytes)
    {
        if (bytes == 0) return "0 B";

        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        double len = bytes;
        int order = 0;

        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len /= 1024;
        }

        return $"{len:0.##} {sizes[order]}";
    }
}
