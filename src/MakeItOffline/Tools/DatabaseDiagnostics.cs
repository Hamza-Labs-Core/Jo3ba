using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Tools;

/// <summary>
/// Database diagnostic utility to check video file paths and statuses
/// </summary>
public class DatabaseDiagnostics
{
    private readonly MakeItOfflineDbContext _context;

    public DatabaseDiagnostics(MakeItOfflineDbContext context)
    {
        _context = context;
    }

    public async Task RunDiagnosticsAsync()
    {
        Console.WriteLine("=== Jo3ba Database Diagnostics ===\n");

        // Get all videos
        var videos = await _context.Videos
            .Include(v => v.Channel)
            .ToListAsync();

        Console.WriteLine($"Total videos in database: {videos.Count}\n");

        // Count by status
        var statusCounts = videos.GroupBy(v => v.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .ToList();

        Console.WriteLine("Videos by status:");
        foreach (var stat in statusCounts)
        {
            Console.WriteLine($"  {stat.Status}: {stat.Count}");
        }
        Console.WriteLine();

        // Check file paths
        Console.WriteLine("Checking file paths...");
        int missingFiles = 0;
        int existingFiles = 0;
        int noPathSet = 0;
        int wrongStatus = 0;

        foreach (var video in videos)
        {
            if (string.IsNullOrEmpty(video.FilePath))
            {
                noPathSet++;
                if (video.Status == DownloadStatus.Complete)
                {
                    Console.WriteLine($"  ⚠️  Video marked Complete but no FilePath: {video.Title}");
                    wrongStatus++;
                }
            }
            else
            {
                bool fileExists = File.Exists(video.FilePath);
                if (fileExists)
                {
                    existingFiles++;
                    if (video.Status != DownloadStatus.Complete)
                    {
                        Console.WriteLine($"  ⚠️  File exists but status is {video.Status}: {video.Title}");
                        Console.WriteLine($"      Path: {video.FilePath}");
                        wrongStatus++;
                    }
                }
                else
                {
                    missingFiles++;
                    if (video.Status == DownloadStatus.Complete)
                    {
                        Console.WriteLine($"  ❌ File missing but marked Complete: {video.Title}");
                        Console.WriteLine($"      Path: {video.FilePath}");
                        wrongStatus++;
                    }
                }
            }
        }

        Console.WriteLine();
        Console.WriteLine("File path summary:");
        Console.WriteLine($"  Files exist: {existingFiles}");
        Console.WriteLine($"  Files missing: {missingFiles}");
        Console.WriteLine($"  No path set: {noPathSet}");
        Console.WriteLine($"  Wrong status: {wrongStatus}");
        Console.WriteLine();

        // Show sample videos with details
        Console.WriteLine("Sample videos (first 10):");
        foreach (var video in videos.Take(10))
        {
            var fileStatus = string.IsNullOrEmpty(video.FilePath) ? "NO PATH"
                : File.Exists(video.FilePath) ? "EXISTS" : "MISSING";

            Console.WriteLine($"\n  ID: {video.Id}");
            Console.WriteLine($"  Title: {video.Title}");
            Console.WriteLine($"  Status: {video.Status}");
            Console.WriteLine($"  File Status: {fileStatus}");
            Console.WriteLine($"  Path: {video.FilePath ?? "(null)"}");
            Console.WriteLine($"  Thumbnail: {video.ThumbnailUrl ?? "(null)"}");
            Console.WriteLine($"  Channel: {video.Channel?.Name ?? "(null)"}");
        }

        Console.WriteLine("\n=== Diagnostics Complete ===");
    }

    public async Task FixFileStatusesAsync(bool dryRun = true)
    {
        Console.WriteLine($"=== Fixing File Statuses (Dry Run: {dryRun}) ===\n");

        var videos = await _context.Videos.ToListAsync();
        int fixedCount = 0;

        foreach (var video in videos)
        {
            bool shouldBeComplete = !string.IsNullOrEmpty(video.FilePath) && File.Exists(video.FilePath);
            bool shouldBeFailed = !string.IsNullOrEmpty(video.FilePath) && !File.Exists(video.FilePath)
                && video.Status == DownloadStatus.Complete;

            if (shouldBeComplete && video.Status != DownloadStatus.Complete)
            {
                Console.WriteLine($"  Would change {video.Id} from {video.Status} → Complete: {video.Title}");
                if (!dryRun)
                {
                    video.Status = DownloadStatus.Complete;
                    fixedCount++;
                }
            }
            else if (shouldBeFailed)
            {
                Console.WriteLine($"  Would change {video.Id} from {video.Status} → Failed: {video.Title}");
                if (!dryRun)
                {
                    video.Status = DownloadStatus.Failed;
                    video.ErrorMessage = "File not found at expected path";
                    fixedCount++;
                }
            }
        }

        if (!dryRun && fixedCount > 0)
        {
            await _context.SaveChangesAsync();
            Console.WriteLine($"\n✅ Fixed {fixedCount} video statuses");
        }
        else
        {
            Console.WriteLine($"\nWould fix {fixedCount} video statuses (use --fix to apply)");
        }
    }

    /// <summary>
    /// Scan directory for video files and match them to videos in the database
    /// This is useful for post-import file path resolution when the downloads path wasn't provided during import
    /// </summary>
    public async Task ScanAndMatchFilesAsync(string downloadsPath, bool dryRun = true)
    {
        Console.WriteLine($"=== Scanning for Video Files (Dry Run: {dryRun}) ===\n");
        Console.WriteLine($"Downloads path: {downloadsPath}\n");

        if (!Directory.Exists(downloadsPath))
        {
            Console.WriteLine($"❌ Error: Directory not found: {downloadsPath}");
            return;
        }

        // Get all videos that don't have file paths set
        var videosNeedingFiles = await _context.Videos
            .Where(v => string.IsNullOrEmpty(v.FilePath))
            .ToListAsync();

        Console.WriteLine($"Found {videosNeedingFiles.Count} videos without file paths\n");
        Console.WriteLine("Scanning directory for video files...\n");

        // Common video extensions
        var videoExtensions = new[] { "*.mp4", "*.webm", "*.mkv", "*.avi", "*.mov", "*.flv", "*.m4v", "*.wmv", "*.3gp", "*.ogv" };

        // Build a list of all video files in the directory and subdirectories
        var allVideoFiles = new List<string>();
        foreach (var ext in videoExtensions)
        {
            try
            {
                allVideoFiles.AddRange(Directory.GetFiles(downloadsPath, ext, SearchOption.AllDirectories));
            }
            catch (UnauthorizedAccessException)
            {
                // Skip directories we can't access
            }
        }

        Console.WriteLine($"Found {allVideoFiles.Count} video files in directory\n");

        int matchedCount = 0;
        int processedCount = 0;

        foreach (var video in videosNeedingFiles)
        {
            processedCount++;
            if (processedCount % 1000 == 0)
            {
                Console.WriteLine($"Processing... {processedCount}/{videosNeedingFiles.Count}");
            }

            // Try to find a matching file by video title
            var matchingFile = FindMatchingFile(video.Title, allVideoFiles);

            if (matchingFile != null)
            {
                if (dryRun)
                {
                    Console.WriteLine($"  Would match: {video.Title}");
                    Console.WriteLine($"    → {matchingFile}");
                }
                else
                {
                    video.FilePath = matchingFile;
                    video.Status = DownloadStatus.Complete;
                    matchedCount++;

                    // Log first 10 matches
                    if (matchedCount <= 10)
                    {
                        Console.WriteLine($"  Matched: {video.Title}");
                        Console.WriteLine($"    → {matchingFile}");
                    }
                }
            }
        }

        if (!dryRun && matchedCount > 0)
        {
            Console.WriteLine($"\nSaving changes to database...");
            await _context.SaveChangesAsync();
            Console.WriteLine($"✅ Matched and updated {matchedCount} videos");
        }
        else
        {
            Console.WriteLine($"\nWould match {matchedCount} videos (use --fix to apply)");
        }

        Console.WriteLine($"\nSummary:");
        Console.WriteLine($"  Total videos without paths: {videosNeedingFiles.Count}");
        Console.WriteLine($"  Files found in directory: {allVideoFiles.Count}");
        Console.WriteLine($"  Successfully matched: {matchedCount}");
        Console.WriteLine($"  Still unmatched: {videosNeedingFiles.Count - matchedCount}");
    }

    /// <summary>
    /// Find a video file that matches the given title
    /// Uses fuzzy matching to handle title variations
    /// </summary>
    private string? FindMatchingFile(string title, List<string> videoFiles)
    {
        if (string.IsNullOrWhiteSpace(title))
            return null;

        // Normalize the title for comparison
        var normalizedTitle = NormalizeForMatching(title);

        // Try exact filename match first
        foreach (var file in videoFiles)
        {
            var fileName = Path.GetFileNameWithoutExtension(file);
            var normalizedFileName = NormalizeForMatching(fileName);

            if (normalizedFileName.Equals(normalizedTitle, StringComparison.OrdinalIgnoreCase))
            {
                return file;
            }
        }

        // Try fuzzy match - check if title is contained in filename or vice versa
        foreach (var file in videoFiles)
        {
            var fileName = Path.GetFileNameWithoutExtension(file);
            var normalizedFileName = NormalizeForMatching(fileName);

            // Check if title is contained in filename (common case: filename is longer)
            if (normalizedFileName.Contains(normalizedTitle, StringComparison.OrdinalIgnoreCase))
            {
                return file;
            }

            // Check if filename is contained in title (less common)
            if (normalizedTitle.Contains(normalizedFileName, StringComparison.OrdinalIgnoreCase))
            {
                return file;
            }
        }

        return null;
    }

    /// <summary>
    /// Normalize string for matching by removing special characters and extra whitespace
    /// </summary>
    private string NormalizeForMatching(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        // Remove common special characters that might differ between title and filename
        var normalized = input
            .Replace(":", "")
            .Replace("?", "")
            .Replace("!", "")
            .Replace("/", "")
            .Replace("\\", "")
            .Replace("|", "")
            .Replace("*", "")
            .Replace("\"", "")
            .Replace("<", "")
            .Replace(">", "")
            .Replace("'", "")
            .Replace("\u2019", "") // Right single quotation mark
            .Replace("\u201C", "") // Left double quotation mark
            .Replace("\u201D", "") // Right double quotation mark
            .Replace("\u2013", "-") // En dash
            .Replace("\u2014", "-") // Em dash
            .Trim();

        // Collapse multiple spaces into one
        while (normalized.Contains("  "))
        {
            normalized = normalized.Replace("  ", " ");
        }

        return normalized;
    }
}
