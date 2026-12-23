using System.Collections.Generic;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Result of checking a channel for new videos, including detailed tool output
/// </summary>
public class ChannelCheckResult
{
    /// <summary>
    /// List of new videos found
    /// </summary>
    public List<Video> NewVideos { get; set; } = new();

    /// <summary>
    /// Tool output lines (yt-dlp stdout/stderr)
    /// </summary>
    public List<string> ToolOutput { get; set; } = new();

    /// <summary>
    /// Total entries found in the channel/playlist
    /// </summary>
    public int TotalEntriesFound { get; set; }

    /// <summary>
    /// Number of existing videos that were skipped
    /// </summary>
    public int ExistingVideosSkipped { get; set; }

    /// <summary>
    /// How many found videos a rule skipped; they are not in <see cref="NewVideos"/>
    /// </summary>
    public int SkippedByRules { get; set; }

    /// <summary>
    /// How many found videos a rule queued; they are not in <see cref="NewVideos"/>
    /// </summary>
    public int QueuedByRules { get; set; }

    /// <summary>
    /// Whether the check stopped reading early (N known videos, or what the download profile stops at)
    /// </summary>
    public bool StoppedEarly { get; set; }

    /// <summary>
    /// Whether the operation succeeded
    /// </summary>
    public bool Success { get; set; }

    /// <summary>
    /// Error message if the operation failed
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>The warnings yt-dlp printed during the check; null when there were none.</summary>
    public string? Warnings { get; set; }

    /// <summary>
    /// Channel name that was checked
    /// </summary>
    public string? ChannelName { get; set; }

    /// <summary>
    /// URL that was checked
    /// </summary>
    public string? Url { get; set; }
}
