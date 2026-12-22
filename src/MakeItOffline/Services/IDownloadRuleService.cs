using System.Collections.Generic;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service interface for managing and evaluating download rules
/// </summary>
public interface IDownloadRuleService
{
    /// <summary>
    /// Evaluate all enabled rules against a video and execute matching rules
    /// Returns list of rule IDs that matched and executed
    /// </summary>
    Task<List<int>> EvaluateRulesAsync(Video video);

    /// <summary>
    /// Evaluate a specific rule against a video
    /// Returns true if the rule matches the video
    /// </summary>
    Task<bool> EvaluateRuleAsync(DownloadRule rule, Video video);

    /// <summary>
    /// Execute actions for a matching rule: queue the video on the route (null follows the app default)
    /// </summary>
    Task ExecuteRuleActionsAsync(DownloadRule rule, Video video, string? vpnRoute = null);

    /// <summary>
    /// Judges the enabled rules, highest priority first, against videos a check found; the first rule that matches
    /// a video decides. Skip matches are not offered, Download matches are to be queued; what a rule could not judge
    /// is said in <see cref="FoundVideoRules.Notes"/>. Nothing is queued here.
    /// </summary>
    /// <param name="channelId">The channel the check read; null uses each video's channel.</param>
    /// <param name="playlistId">The playlist the check read, if any.</param>
    Task<FoundVideoRules> ApplyToFoundVideosAsync(IReadOnlyList<Video> videos, int? channelId, int? playlistId);

    /// <summary>
    /// The same for videos of several channels and playlists (the background check). A rule for chosen channels and
    /// playlists looks at the video's channel and at <paramref name="playlistsOfVideos"/>, by video ID.
    /// </summary>
    Task<FoundVideoRules> ApplyToFoundVideosAsync(IReadOnlyList<Video> videos, IReadOnlyDictionary<int, IReadOnlyCollection<int>> playlistsOfVideos);

    /// <summary>
    /// Create a new download rule
    /// </summary>
    Task<DownloadRule> CreateRuleAsync(DownloadRule rule);

    /// <summary>
    /// Update an existing download rule
    /// </summary>
    Task<DownloadRule> UpdateRuleAsync(DownloadRule rule);

    /// <summary>
    /// Delete a download rule
    /// </summary>
    Task DeleteRuleAsync(int ruleId);

    /// <summary>
    /// Get all download rules
    /// </summary>
    Task<IEnumerable<DownloadRule>> GetAllRulesAsync();

    /// <summary>
    /// Get enabled download rules ordered by priority
    /// </summary>
    Task<IEnumerable<DownloadRule>> GetEnabledRulesAsync();

    /// <summary>
    /// Get a download rule by ID
    /// </summary>
    Task<DownloadRule?> GetRuleByIdAsync(int ruleId);

    /// <summary>
    /// Get rule statistics
    /// </summary>
    Task<RuleStatistics> GetStatisticsAsync();
}

/// <summary>A video and the rule that decided it.</summary>
public sealed record RuleMatch(Video Video, DownloadRule Rule);

/// <summary>What the rules decided for the videos of one check.</summary>
public sealed class FoundVideoRules
{
    /// <summary>Not offered for download.</summary>
    public List<RuleMatch> Skipped { get; } = new();

    /// <summary>To be queued, even when the channel's auto-download is off.</summary>
    public List<RuleMatch> ToDownload { get; } = new();

    /// <summary>No rule matched: offered on the check's Download All as before.</summary>
    public List<Video> Unmatched { get; } = new();

    /// <summary>Lines for the check's output, e.g. "Skipped by rule 'No shorts': title".</summary>
    public List<string> Notes { get; } = new();

    /// <summary>"2 skipped, 1 queued by rules", or empty when no rule matched.</summary>
    public string Summary => Skipped.Count + ToDownload.Count == 0
        ? string.Empty
        : $"{Skipped.Count} skipped, {ToDownload.Count} queued by rules";
}

/// <summary>
/// Statistics for download rules
/// </summary>
public class RuleStatistics
{
    public int TotalRules { get; set; }
    public int EnabledRules { get; set; }
    public int DisabledRules { get; set; }
    public int TotalMatches { get; set; }
}
