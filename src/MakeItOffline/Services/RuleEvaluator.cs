using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Where a video is being judged: the channel or playlist its check read, and now.</summary>
/// <param name="FoundByCheck">
/// The video was just found by a check and is not downloaded: it has no subtitles or resolution yet, so those
/// conditions are unknown rather than false.
/// </param>
public sealed record RuleContext(int? ChannelId, int? PlaylistId, DateTime NowUtc, bool FoundByCheck)
{
    /// <summary>The playlists each video is in, by video ID, when one check found videos of several sources.</summary>
    public IReadOnlyDictionary<int, IReadOnlyCollection<int>>? PlaylistsOfVideos { get; init; }

    /// <summary>
    /// About when the video was uploaded, as its list says. Used only where a check decides whether to read on, for a
    /// video without an upload date.
    /// </summary>
    public DateTime? ListedDate { get; init; }
}

/// <summary>Whether a rule matches a video, and which data it lacked when it could not tell.</summary>
/// <param name="Unknown">E.g. "upload date": a condition needed it and the video does not have it.</param>
public sealed record RuleResult(bool Matches, string? Unknown);

/// <summary>
/// Judges a rule against a video, without the database. A channel/playlist condition limits the rule to them;
/// the other conditions combine with All or Any. A condition whose data the video lacks (flat checks often have no
/// upload date, view count or resolution) never matches and says what was unknown, so nothing is skipped silently.
/// </summary>
public static class RuleEvaluator
{
    // Compiled once per pattern: a check can judge hundreds of videos against each rule
    private static readonly ConcurrentDictionary<string, Regex?> Patterns = new();

    public static RuleResult Evaluate(DownloadRule rule, Video video, RuleContext context)
    {
        if (!rule.IsEnabled)
            return new RuleResult(false, null);

        var conditions = rule.GetConditions();
        var scope = conditions.Where(c => c.Type == RuleConditionType.ChannelIs).ToList();
        var rest = conditions.Where(c => c.Type != RuleConditionType.ChannelIs).ToList();
        if (scope.Count > 0 && !scope.Any(c => InScope(c, video, context)))
            return new RuleResult(false, null);
        if (rest.Count == 0)
            return new RuleResult(scope.Count > 0, null);

        var results = rest.Select(c => (Condition: c, Result: Check(c, video, context))).ToList();
        var unknown = results.FirstOrDefault(r => r.Result == null).Condition;
        if (rule.LogicOperator == RuleLogicOperator.All)
        {
            if (results.Any(r => r.Result == false))
                return new RuleResult(false, null);
            return unknown != null ? new RuleResult(false, FieldName(unknown.Type)) : new RuleResult(true, null);
        }

        if (results.Any(r => r.Result == true))
            return new RuleResult(true, null);
        return new RuleResult(false, unknown == null ? null : FieldName(unknown.Type));
    }

    /// <summary>
    /// Whether the rule downloads, and can match a video of this channel or playlist: its other conditions are only
    /// known once the videos are.
    /// </summary>
    public static bool CanDownloadFrom(DownloadRule rule, Channel? channel, Playlist? playlist)
    {
        var conditions = rule.GetConditions();
        if (!rule.IsEnabled || conditions.Count == 0 || rule.GetActions().Effect != RuleEffect.Download)
            return false;
        var scope = conditions.Where(c => c.Type == RuleConditionType.ChannelIs).ToList();
        var video = new Video { Url = string.Empty, Title = string.Empty, ChannelId = channel?.Id ?? playlist?.ChannelId };
        var context = new RuleContext(channel?.Id, playlist?.Id, DateTime.UtcNow, FoundByCheck: true);
        return scope.Count == 0 || scope.Any(c => InScope(c, video, context));
    }

    /// <summary>The data a condition needs, as said when it is missing.</summary>
    public static string FieldName(RuleConditionType type) => type switch
    {
        RuleConditionType.UploaderMatches => "uploader",
        RuleConditionType.DurationRange => "duration",
        RuleConditionType.UploadDateRange or RuleConditionType.UploadedWithinDays => "upload date",
        RuleConditionType.HasSubtitles => "subtitles",
        RuleConditionType.ResolutionMatches => "resolution",
        RuleConditionType.ViewCountRange => "view count",
        RuleConditionType.FileSizeRange => "file size",
        RuleConditionType.AgeLimitAbove => "age limit",
        _ => "title"
    };

    /// <summary>Whether a regular expression can be used; invalid ones never match.</summary>
    public static bool IsValidPattern(string pattern) => GetPattern(pattern) != null;

    private static Regex? GetPattern(string pattern) => Patterns.GetOrAdd(pattern, p =>
    {
        try
        {
            return new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }
        catch (ArgumentException)
        {
            return null;
        }
    });

    private static bool InScope(RuleCondition condition, Video video, RuleContext context)
    {
        try
        {
            var scope = JsonSerializer.Deserialize<RuleScope>(condition.Value);
            if (scope == null)
                return false;
            var channelId = context.ChannelId ?? video.ChannelId;
            return (channelId is int c && scope.ChannelIds.Contains(c)) ||
                   (context.PlaylistId is int p && scope.PlaylistIds.Contains(p)) ||
                   (context.PlaylistsOfVideos?.TryGetValue(video.Id, out var playlists) == true && playlists.Any(scope.PlaylistIds.Contains));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <returns>True or false, or null when the video lacks the data.</returns>
    private static bool? Check(RuleCondition condition, Video video, RuleContext context)
    {
        var value = condition.Value;
        try
        {
            switch (condition.Type)
            {
                case RuleConditionType.TitleContains:
                    return !string.IsNullOrWhiteSpace(value) && (video.Title ?? string.Empty).Contains(value, StringComparison.OrdinalIgnoreCase);
                case RuleConditionType.TitleMatchesRegex:
                    return GetPattern(value) is { } regex && regex.IsMatch(video.Title ?? string.Empty);
                case RuleConditionType.UploaderMatches:
                    return string.IsNullOrWhiteSpace(video.Uploader) ? null : video.Uploader.Equals(value, StringComparison.OrdinalIgnoreCase);
                case RuleConditionType.DurationRange:
                    if (video.Duration is not { } duration)
                        return null;
                    var durationRange = JsonSerializer.Deserialize<DurationRange>(value);
                    var seconds = (int)duration.TotalSeconds;
                    return durationRange != null && (durationRange.MinSeconds is not int min || seconds >= min) &&
                           (durationRange.MaxSeconds is not int max || seconds <= max);
                case RuleConditionType.UploadDateRange:
                    if ((video.KnownUploadDate ?? context.ListedDate) is not { } uploaded)
                        return null;
                    var dates = JsonSerializer.Deserialize<DateRange>(value);
                    return dates != null && (dates.StartDate is not { } start || uploaded >= start) &&
                           (dates.EndDate is not { } end || uploaded <= end);
                case RuleConditionType.UploadedWithinDays:
                    if ((video.KnownUploadDate ?? context.ListedDate) is not { } uploadDate)
                        return null;
                    return int.TryParse(value, out var days) && (context.NowUtc.Date - uploadDate.Date).TotalDays <= days;
                case RuleConditionType.HasSubtitles:
                    if (context.FoundByCheck)
                        return null;
                    var has = video.SubtitleFiles != null && video.SubtitleFiles.Count > 0;
                    return has == value.Equals("true", StringComparison.OrdinalIgnoreCase);
                case RuleConditionType.ResolutionMatches:
                    return string.IsNullOrWhiteSpace(video.Quality) ? null : video.Quality.Contains(value, StringComparison.OrdinalIgnoreCase);
                case RuleConditionType.ViewCountRange:
                    if (video.ViewCount is not { } views)
                        return null;
                    var viewRange = JsonSerializer.Deserialize<ViewCountRange>(value);
                    return viewRange != null && (viewRange.MinViews is not long minViews || views >= minViews) &&
                           (viewRange.MaxViews is not long maxViews || views <= maxViews);
                case RuleConditionType.FileSizeRange:
                    return MatchesFileSize(value, video);
                case RuleConditionType.AgeLimitAbove:
                    return AgeLimitIsAbove(value, video);
                default:
                    return false;
            }
        }
        catch (Exception ex) when (ex is JsonException or RegexMatchTimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the video's size is in the range of a <see cref="RuleConditionType.FileSizeRange"/> value: its file
    /// once downloaded, else the size yt-dlp expects. Null when neither is known.
    /// </summary>
    public static bool? MatchesFileSize(string value, Video video)
    {
        if ((video.FileSizeBytes is > 0 ? video.FileSizeBytes : video.ExpectedFileSizeBytes) is not long bytes)
            return null;
        try
        {
            var range = JsonSerializer.Deserialize<FileSizeRange>(value);
            var megabytes = bytes / 1048576d;
            return range != null && (range.MinMegabytes is not double min || megabytes >= min) &&
                   (range.MaxMegabytes is not double max || megabytes <= max);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the video's age limit is above the age of a <see cref="RuleConditionType.AgeLimitAbove"/> value, so
    /// it is not suitable for that age. Null when the site gave no age limit.
    /// </summary>
    public static bool? AgeLimitIsAbove(string value, Video video) =>
        video.AgeLimit is not int limit ? null : int.TryParse(value, out var age) && limit > age;
}
