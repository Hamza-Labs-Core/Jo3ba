using System.Collections.Generic;
using System.Linq;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Result of a duplicate detection check
/// </summary>
public class DuplicateCheckResult
{
    /// <summary>
    /// ID of the original video being checked
    /// </summary>
    public int? OriginalVideoId { get; set; }

    /// <summary>
    /// URL that was checked for duplicates
    /// </summary>
    public required string CheckedUrl { get; set; }

    /// <summary>
    /// List of detected duplicate matches
    /// </summary>
    public List<DuplicateMatch> Matches { get; set; } = new();

    /// <summary>
    /// Whether any duplicates were found
    /// </summary>
    public bool HasDuplicates => Matches.Count > 0;

    /// <summary>
    /// The highest confidence match (0-100)
    /// </summary>
    public int HighestConfidence => Matches.Count > 0
        ? Matches.Max(m => m.Confidence)
        : 0;
}

/// <summary>
/// Represents a single duplicate match
/// </summary>
public class DuplicateMatch
{
    /// <summary>
    /// ID of the video that matched
    /// </summary>
    public int VideoId { get; set; }

    /// <summary>
    /// Title of the matching video
    /// </summary>
    public required string VideoTitle { get; set; }

    /// <summary>
    /// URL of the matching video
    /// </summary>
    public required string VideoUrl { get; set; }

    /// <summary>
    /// Type of match detected
    /// </summary>
    public MatchType MatchType { get; set; }

    /// <summary>
    /// Confidence score (0-100)
    /// </summary>
    public int Confidence { get; set; }

    /// <summary>
    /// Additional details about the match
    /// </summary>
    public string? Details { get; set; }

    /// <summary>What the download does that is already in the queue; null for the other types of match.</summary>
    public DownloadStatus? QueueStatus { get; set; }

    /// <summary>The channel and playlists of the match, as the downloads list shows them ("Channel: X · Playlist: Y").</summary>
    public string? Source { get; set; }

    /// <summary>Where the match's file is, when it has been downloaded.</summary>
    public string? FilePath { get; set; }
}

/// <summary>
/// Type of duplicate match detected
/// </summary>
public enum MatchType
{
    /// <summary>
    /// Exact URL match
    /// </summary>
    UrlExact,

    /// <summary>
    /// Video ID extracted from URL matches
    /// </summary>
    VideoId,

    /// <summary>
    /// File hash matches (MD5/SHA256)
    /// </summary>
    FileHash,

    /// <summary>
    /// Fuzzy title match using Levenshtein distance
    /// </summary>
    TitleFuzzy,

    /// <summary>The same video is already in the download queue</summary>
    Queued,

    /// <summary>The address is one of a subscribed channel's addresses</summary>
    Channel
}
