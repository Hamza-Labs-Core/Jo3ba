using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for detecting duplicate videos
/// </summary>
public interface IDuplicateDetectionService
{
    /// <summary>
    /// Check if a URL is a duplicate of an existing video
    /// </summary>
    /// <param name="url">URL to check</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Duplicate check result with all matches found</returns>
    Task<DuplicateCheckResult> CheckForDuplicatesAsync(string url, CancellationToken cancellationToken = default);

    /// <summary>
    /// The addresses of <paramref name="urls"/> that <see cref="CheckForDuplicatesAsync"/> finds something for, in the
    /// library or the queue, looked up all at once and never on the window's thread.
    /// </summary>
    Task<HashSet<string>> FindPresentAsync(IReadOnlyCollection<string> urls);

    /// <summary>
    /// Check if a video file is a duplicate based on its hash
    /// </summary>
    /// <param name="filePath">Path to the video file</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Duplicate check result with hash matches</returns>
    Task<DuplicateCheckResult> CheckFileHashDuplicatesAsync(string filePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Extract video ID from a URL (YouTube, Vimeo, etc.)
    /// </summary>
    /// <param name="url">URL to extract video ID from</param>
    /// <returns>Extracted video ID, or null if not recognized</returns>
    string? ExtractVideoId(string url);

    /// <summary>
    /// Calculate Levenshtein distance between two strings
    /// </summary>
    /// <param name="source">First string</param>
    /// <param name="target">Second string</param>
    /// <returns>Levenshtein distance</returns>
    int CalculateLevenshteinDistance(string source, string target);
}
