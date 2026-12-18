using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Enhanced file scanner that uses fuzzy matching to find video files and metadata
/// Scans for: video files (.mp4), thumbnails (.webp, .jpg), info.json
/// </summary>
public class EnhancedFileScanner
{
    private readonly ILogger<EnhancedFileScanner>? _logger;

    public EnhancedFileScanner(ILogger<EnhancedFileScanner>? logger = null)
    {
        _logger = logger;
    }

    /// <summary>
    /// Result of enhanced file scanning with all discovered files and metadata
    /// </summary>
    public class ScanResult
    {
        public string? VideoFilePath { get; set; }
        public string? ThumbnailPath { get; set; }          // Primary thumbnail (.webp in root)
        public string? ThumbsFolderPath { get; set; }       // Thumbnail in .thumbs folder (.jpg)
        public string? InfoJsonPath { get; set; }
        public Dictionary<string, object>? InfoJsonData { get; set; }
        public long? FileSizeBytes { get; set; }
        public bool HasVideo => !string.IsNullOrEmpty(VideoFilePath);
        public bool HasThumbnail => !string.IsNullOrEmpty(ThumbnailPath) || !string.IsNullOrEmpty(ThumbsFolderPath);
        public bool HasInfoJson => !string.IsNullOrEmpty(InfoJsonPath);
    }

    /// <summary>
    /// Scan for all files related to a video using fuzzy title matching
    /// </summary>
    /// <param name="baseDirectory">Directory to scan</param>
    /// <param name="videoTitle">Video title from database</param>
    /// <param name="minSimilarity">Minimum similarity score (0-1) for fuzzy matching</param>
    public async Task<ScanResult> ScanForVideoFilesAsync(
        string baseDirectory,
        string videoTitle,
        double minSimilarity = 0.75)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory) || !Directory.Exists(baseDirectory))
        {
            _logger?.LogWarning("Base directory does not exist or is invalid: {Directory}", baseDirectory);
            return new ScanResult();
        }

        if (string.IsNullOrWhiteSpace(videoTitle))
        {
            _logger?.LogWarning("Video title is empty - cannot perform scan");
            return new ScanResult();
        }

        _logger?.LogDebug("Scanning for video: {Title} in {Directory}", videoTitle, baseDirectory);

        var result = new ScanResult();

        try
        {
            // Get all files in directory (not recursive - Tartube stores flat)
            var allFiles = Directory.GetFiles(baseDirectory, "*", SearchOption.TopDirectoryOnly);
            _logger?.LogDebug("Found {Count} files in directory", allFiles.Length);

            // Normalize title for matching
            var normalizedTitle = NormalizeTitle(videoTitle);

            // Find video file (.mp4, .mkv, .webm)
            result.VideoFilePath = await FindBestMatchAsync(
                allFiles,
                normalizedTitle,
                new[] { ".mp4", ".mkv", ".webm", ".avi", ".mov" },
                minSimilarity);

            if (!string.IsNullOrEmpty(result.VideoFilePath))
            {
                _logger?.LogInformation("✓ Found video file: {Path}", Path.GetFileName(result.VideoFilePath));

                // Get file size
                var fileInfo = new FileInfo(result.VideoFilePath);
                result.FileSizeBytes = fileInfo.Length;

                // Get base filename without extension for related files
                var baseFileName = Path.GetFileNameWithoutExtension(result.VideoFilePath);

                // Find thumbnail in root directory (.webp primary, .jpg fallback)
                result.ThumbnailPath = FindRelatedFile(baseDirectory, baseFileName, new[] { ".webp", ".jpg", ".png" });
                if (!string.IsNullOrEmpty(result.ThumbnailPath))
                {
                    _logger?.LogInformation("✓ Found thumbnail: {Path}", Path.GetFileName(result.ThumbnailPath));
                }

                // Find thumbnail in .thumbs folder
                var thumbsDir = Path.Combine(baseDirectory, ".thumbs");
                if (Directory.Exists(thumbsDir))
                {
                    result.ThumbsFolderPath = FindRelatedFile(thumbsDir, baseFileName, new[] { ".jpg", ".png", ".webp" });
                    if (!string.IsNullOrEmpty(result.ThumbsFolderPath))
                    {
                        _logger?.LogInformation("✓ Found .thumbs thumbnail: {Path}", Path.GetFileName(result.ThumbsFolderPath));
                    }
                }

                // Find info.json file
                result.InfoJsonPath = FindRelatedFile(baseDirectory, baseFileName, new[] { ".info.json" });
                // Tartube's "move to sub-folder" puts it in .data
                var dataDir = Path.Combine(baseDirectory, CompanionFilePlacer.DataFolder);
                if (string.IsNullOrEmpty(result.InfoJsonPath) && Directory.Exists(dataDir))
                    result.InfoJsonPath = FindRelatedFile(dataDir, baseFileName, new[] { ".info.json" });
                if (!string.IsNullOrEmpty(result.InfoJsonPath))
                {
                    _logger?.LogInformation("✓ Found info.json: {Path}", Path.GetFileName(result.InfoJsonPath));

                    // Parse info.json (store as dictionary for flexibility)
                    result.InfoJsonData = await ParseInfoJsonAsync(result.InfoJsonPath);
                }
            }
            else
            {
                _logger?.LogWarning("✗ Could not find video file for: {Title}", videoTitle);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error scanning for video files: {Title}", videoTitle);
        }

        return result;
    }

    /// <summary>
    /// Find the best matching file using fuzzy string matching
    /// </summary>
    private async Task<string?> FindBestMatchAsync(
        string[] files,
        string normalizedTitle,
        string[] extensions,
        double minSimilarity)
    {
        var candidates = files
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        // Try exact match first (without extension)
        var exactMatch = candidates.FirstOrDefault(f =>
        {
            var fileName = Path.GetFileNameWithoutExtension(f);
            var normalized = NormalizeTitle(fileName);
            return normalized == normalizedTitle;
        });

        if (exactMatch != null)
        {
            _logger?.LogDebug("Found exact match: {File}", Path.GetFileName(exactMatch));
            return exactMatch;
        }

        // Fuzzy matching - calculate similarity for all candidates
        var scored = candidates
            .Select(f => new
            {
                FilePath = f,
                FileName = Path.GetFileNameWithoutExtension(f),
                Similarity = CalculateSimilarity(normalizedTitle, NormalizeTitle(Path.GetFileNameWithoutExtension(f)))
            })
            .Where(x => x.Similarity >= minSimilarity)
            .OrderByDescending(x => x.Similarity)
            .ToList();

        if (scored.Count > 0)
        {
            var best = scored.First();
            _logger?.LogDebug("Fuzzy match: {File} (similarity: {Score:P1})", Path.GetFileName(best.FilePath), best.Similarity);
            return best.FilePath;
        }

        return null;
    }

    /// <summary>
    /// Find a related file (same base name, different extension)
    /// </summary>
    private string? FindRelatedFile(string directory, string baseFileName, string[] extensions)
    {
        foreach (var ext in extensions)
        {
            var path = Path.Combine(directory, baseFileName + ext);
            if (File.Exists(path))
            {
                return path;
            }
        }
        return null;
    }

    /// <summary>
    /// Parse info.json file (yt-dlp format)
    /// </summary>
    private async Task<Dictionary<string, object>?> ParseInfoJsonAsync(string filePath)
    {
        try
        {
            var json = await File.ReadAllTextAsync(filePath);
            var data = JsonSerializer.Deserialize<Dictionary<string, object>>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            return data;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error parsing info.json: {Path}", filePath);
            return null;
        }
    }

    /// <summary>
    /// Normalize title for comparison (remove special characters, lowercase, trim)
    /// </summary>
    private string NormalizeTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return string.Empty;

        // Remove common punctuation and special characters
        var normalized = title
            .Replace(".", "")
            .Replace(",", "")
            .Replace("!", "")
            .Replace("?", "")
            .Replace(":", "")
            .Replace(";", "")
            .Replace("\"", "")
            .Replace("'", "")
            .Replace("|", "")
            .Replace("｜", "")  // Full-width pipe
            .Replace("(", "")
            .Replace(")", "")
            .Replace("[", "")
            .Replace("]", "")
            .Replace("{", "")
            .Replace("}", "")
            .Replace("_", " ")
            .Replace("-", " ");

        // Normalize whitespace
        normalized = string.Join(" ", normalized.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));

        return normalized.ToLowerInvariant().Trim();
    }

    /// <summary>
    /// Calculate similarity between two strings using Levenshtein distance
    /// Returns a value between 0 (completely different) and 1 (identical)
    /// </summary>
    private double CalculateSimilarity(string source, string target)
    {
        if (string.IsNullOrEmpty(source))
        {
            return string.IsNullOrEmpty(target) ? 1.0 : 0.0;
        }

        if (string.IsNullOrEmpty(target))
        {
            return 0.0;
        }

        int maxLength = Math.Max(source.Length, target.Length);
        if (maxLength == 0)
        {
            return 1.0;
        }

        int distance = LevenshteinDistance(source, target);
        return 1.0 - (double)distance / maxLength;
    }

    /// <summary>
    /// Calculate Levenshtein distance between two strings
    /// </summary>
    private int LevenshteinDistance(string source, string target)
    {
        if (source.Length == 0) return target.Length;
        if (target.Length == 0) return source.Length;

        int[,] distance = new int[source.Length + 1, target.Length + 1];

        for (int i = 0; i <= source.Length; i++)
            distance[i, 0] = i;
        for (int j = 0; j <= target.Length; j++)
            distance[0, j] = j;

        for (int i = 1; i <= source.Length; i++)
        {
            for (int j = 1; j <= target.Length; j++)
            {
                int cost = (target[j - 1] == source[i - 1]) ? 0 : 1;

                distance[i, j] = Math.Min(
                    Math.Min(distance[i - 1, j] + 1, distance[i, j - 1] + 1),
                    distance[i - 1, j - 1] + cost);
            }
        }

        return distance[source.Length, target.Length];
    }
}
