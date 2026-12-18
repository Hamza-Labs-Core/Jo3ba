using System;
using System.Collections.Generic;
using System.Text.Json;
using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// Logic operator for combining multiple rule conditions
/// </summary>
public enum RuleLogicOperator
{
    /// <summary>
    /// All conditions must be true (AND)
    /// </summary>
    All,

    /// <summary>
    /// Any condition must be true (OR)
    /// </summary>
    Any
}

/// <summary>
/// Condition type for rule matching
/// </summary>
public enum RuleConditionType
{
    /// <summary>
    /// Title contains text (case-insensitive)
    /// </summary>
    TitleContains,

    /// <summary>
    /// Title matches regex pattern
    /// </summary>
    TitleMatchesRegex,

    /// <summary>
    /// Uploader/Channel name matches
    /// </summary>
    UploaderMatches,

    /// <summary>
    /// Duration is within min/max range (in seconds)
    /// </summary>
    DurationRange,

    /// <summary>
    /// Upload date is within range
    /// </summary>
    UploadDateRange,

    /// <summary>
    /// Video has subtitles available
    /// </summary>
    HasSubtitles,

    /// <summary>
    /// Resolution/Quality matches criteria
    /// </summary>
    ResolutionMatches,

    /// <summary>
    /// View count is within range
    /// </summary>
    ViewCountRange,

    /// <summary>
    /// The video was found in one of these channels or playlists (JSON: {"ChannelIds": [1], "PlaylistIds": [2]}).
    /// Limits the rule to them; it is not combined with All/Any.
    /// </summary>
    ChannelIs,

    /// <summary>
    /// Uploaded in the last N days (the value is N)
    /// </summary>
    UploadedWithinDays,

    /// <summary>
    /// File size is within a range in MB (JSON with MinMegabytes and MaxMegabytes): the downloaded file, or the size
    /// yt-dlp expects from the formats a check listed.
    /// </summary>
    FileSizeRange,

    /// <summary>
    /// The site's age limit is above this age (the value is the age). A Skip rule with it downloads only videos
    /// suitable for that age, like yt-dlp's <c>--age-limit</c>.
    /// </summary>
    AgeLimitAbove
}

/// <summary>What a rule does with the videos it matches.</summary>
public enum RuleEffect
{
    /// <summary>Queue them, even when the channel's auto-download is off.</summary>
    Download,

    /// <summary>Do not offer them for download.</summary>
    Skip
}

/// <summary>The channels and playlists a <see cref="RuleConditionType.ChannelIs"/> condition limits a rule to.</summary>
public class RuleScope
{
    public List<int> ChannelIds { get; set; } = new();
    public List<int> PlaylistIds { get; set; } = new();
}


/// <summary>
/// Single condition for a download rule
/// </summary>
public class RuleCondition
{
    /// <summary>
    /// Type of condition
    /// </summary>
    public RuleConditionType Type { get; set; }

    /// <summary>
    /// Condition value (interpretation depends on Type)
    /// - TitleContains: text to search for
    /// - TitleMatchesRegex: regex pattern
    /// - UploaderMatches: uploader name
    /// - DurationRange: JSON with MinSeconds and MaxSeconds
    /// - UploadDateRange: JSON with StartDate and EndDate
    /// - HasSubtitles: "true" or "false"
    /// - ResolutionMatches: resolution string (e.g., "1080p", "720p")
    /// - ViewCountRange: JSON with MinViews and MaxViews
    /// - FileSizeRange: JSON with MinMegabytes and MaxMegabytes
    /// - AgeLimitAbove: the age, 0 or more
    /// </summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>
    /// Validate that the condition has required values
    /// </summary>
    public bool IsValid()
    {
        if (string.IsNullOrWhiteSpace(Value))
            return false;

        // Type-specific validation
        switch (Type)
        {
            case RuleConditionType.TitleContains:
            case RuleConditionType.UploaderMatches:
            case RuleConditionType.ResolutionMatches:
                return !string.IsNullOrWhiteSpace(Value);

            case RuleConditionType.TitleMatchesRegex:
                try
                {
                    System.Text.RegularExpressions.Regex.IsMatch("test", Value);
                    return true;
                }
                catch
                {
                    return false;
                }

            case RuleConditionType.DurationRange:
                try
                {
                    var range = JsonSerializer.Deserialize<DurationRange>(Value);
                    return range != null;
                }
                catch
                {
                    return false;
                }

            case RuleConditionType.UploadDateRange:
                try
                {
                    var range = JsonSerializer.Deserialize<DateRange>(Value);
                    return range != null;
                }
                catch
                {
                    return false;
                }

            case RuleConditionType.ViewCountRange:
                try
                {
                    var range = JsonSerializer.Deserialize<ViewCountRange>(Value);
                    return range != null;
                }
                catch
                {
                    return false;
                }

            case RuleConditionType.FileSizeRange:
                try
                {
                    var range = JsonSerializer.Deserialize<FileSizeRange>(Value);
                    return range != null && (range.MinMegabytes != null || range.MaxMegabytes != null);
                }
                catch
                {
                    return false;
                }

            case RuleConditionType.AgeLimitAbove:
                return int.TryParse(Value, out var age) && age >= 0;

            case RuleConditionType.HasSubtitles:
                return Value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                       Value.Equals("false", StringComparison.OrdinalIgnoreCase);

            case RuleConditionType.UploadedWithinDays:
                return int.TryParse(Value, out var days) && days > 0;

            case RuleConditionType.ChannelIs:
                try
                {
                    var scope = JsonSerializer.Deserialize<RuleScope>(Value);
                    return scope != null && scope.ChannelIds.Count + scope.PlaylistIds.Count > 0;
                }
                catch
                {
                    return false;
                }

            default:
                return false;
        }
    }
}

/// <summary>
/// Duration range for rule conditions (in seconds)
/// </summary>
public class DurationRange
{
    public int? MinSeconds { get; set; }
    public int? MaxSeconds { get; set; }
}

/// <summary>
/// Date range for rule conditions
/// </summary>
public class DateRange
{
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
}

/// <summary>
/// View count range for rule conditions
/// </summary>
public class ViewCountRange
{
    public long? MinViews { get; set; }
    public long? MaxViews { get; set; }
}

/// <summary>File size range for rule conditions, in MB (1 MB = 1,048,576 bytes, as yt-dlp counts MiB).</summary>
public class FileSizeRange
{
    public double? MinMegabytes { get; set; }
    public double? MaxMegabytes { get; set; }
}

/// <summary>
/// Actions to perform when a rule matches
/// </summary>
public class RuleAction
{
    /// <summary>
    /// Skip the matched videos, or download them. Rules saved before there was a choice download (the default).
    /// The file always goes to the channel's or playlist's folder; a rule never changes where.
    /// </summary>
    public RuleEffect Effect { get; set; } = RuleEffect.Download;

    /// <summary>
    /// Download priority to use when a single video is queued by the rule
    /// </summary>
    public Data.DownloadPriority Priority { get; set; } = Data.DownloadPriority.Normal;
}

/// <summary>
/// Entity representing an automatic download rule
/// Rule-based auto-downloads allow users to create rules that automatically download
/// videos matching certain criteria (e.g., title contains "tutorial", uploader is "TechChannel")
/// </summary>
public class DownloadRule
{
    /// <summary>
    /// Primary key
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// User-friendly name for the rule
    /// </summary>
    public required string Name { get; set; }

    /// <summary>
    /// Optional description of what the rule does
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// Whether this rule is currently enabled
    /// Disabled rules will not be evaluated
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Priority/order for rule evaluation (higher = evaluated first)
    /// When multiple rules match, higher priority rules take precedence
    /// </summary>
    public int Priority { get; set; } = 0;

    /// <summary>
    /// Logic operator for combining conditions (All = AND, Any = OR)
    /// </summary>
    public RuleLogicOperator LogicOperator { get; set; } = RuleLogicOperator.All;

    /// <summary>
    /// Rule conditions as JSON array
    /// </summary>
    public required string ConditionsJson { get; set; }

    /// <summary>
    /// Rule actions as JSON
    /// </summary>
    public required string ActionsJson { get; set; }

    /// <summary>
    /// When this rule was created (UTC)
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// When this rule was last updated (UTC)
    /// </summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>
    /// Last time this rule matched and executed (UTC)
    /// </summary>
    public DateTime? LastMatchedAt { get; set; }

    /// <summary>
    /// Total number of times this rule has matched
    /// </summary>
    public int MatchCount { get; set; } = 0;

    /// <summary>
    /// Get rule conditions from JSON
    /// </summary>
    public List<RuleCondition> GetConditions()
    {
        if (string.IsNullOrWhiteSpace(ConditionsJson))
            return new List<RuleCondition>();

        try
        {
            return JsonSerializer.Deserialize<List<RuleCondition>>(ConditionsJson) ?? new List<RuleCondition>();
        }
        catch
        {
            return new List<RuleCondition>();
        }
    }

    /// <summary>
    /// Set rule conditions as JSON
    /// </summary>
    public void SetConditions(List<RuleCondition> conditions)
    {
        ConditionsJson = JsonSerializer.Serialize(conditions);
    }

    /// <summary>
    /// Get rule actions from JSON
    /// </summary>
    public RuleAction GetActions()
    {
        if (string.IsNullOrWhiteSpace(ActionsJson))
            return new RuleAction();

        try
        {
            return JsonSerializer.Deserialize<RuleAction>(ActionsJson) ?? new RuleAction();
        }
        catch
        {
            return new RuleAction();
        }
    }

    /// <summary>
    /// Set rule actions as JSON
    /// </summary>
    public void SetActions(RuleAction actions)
    {
        ActionsJson = JsonSerializer.Serialize(actions);
    }

    /// <summary>
    /// Validate that the rule has required fields
    /// </summary>
    public bool IsValid()
    {
        if (string.IsNullOrWhiteSpace(Name))
            return false;

        var conditions = GetConditions();
        if (conditions.Count == 0)
            return false;

        // All conditions must be valid
        foreach (var condition in conditions)
        {
            if (!condition.IsValid())
                return false;
        }

        return true;
    }

    /// <summary>
    /// Record that this rule matched and executed
    /// </summary>
    public void RecordMatch()
    {
        LastMatchedAt = DateTime.UtcNow;
        MatchCount++;
    }
}
