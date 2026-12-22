using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for managing and evaluating download rules
/// Implements rule-based auto-downloads feature (Phase 3.1)
/// </summary>
public class DownloadRuleService : IDownloadRuleService
{
    private readonly IDownloadRuleRepository _repository;
    private readonly IDownloadQueueManager _queueManager;
    private readonly ILoggerService _logger;

    public DownloadRuleService(
        IDownloadRuleRepository repository,
        IDownloadQueueManager queueManager)
    {
        _repository = repository;
        _queueManager = queueManager;
        _logger = LoggerService.ForContext<DownloadRuleService>();

        _logger.LogInformation("DownloadRuleService initialized");
    }

    #region Rule Evaluation

    /// <summary>
    /// Evaluate all enabled rules against a video and execute matching rules
    /// Returns list of rule IDs that matched and executed
    /// </summary>
    public async Task<List<int>> EvaluateRulesAsync(Video video)
    {
        var stopwatch = Stopwatch.StartNew();
        _logger.LogDebug("EvaluateRulesAsync started: VideoUrl={VideoUrl}, Title={Title}",
            video.Url, video.Title);

        var matchedRuleIds = new List<int>();

        try
        {
            // Get all enabled rules ordered by priority (highest first)
            var enabledRules = await _repository.GetEnabledAsync();
            var rulesList = enabledRules.ToList();

            if (rulesList.Count == 0)
            {
                _logger.LogDebug("No enabled rules found");
                return matchedRuleIds;
            }

            _logger.LogDebug("Evaluating {RuleCount} enabled rule(s)", rulesList.Count);

            // Evaluate each rule
            foreach (var rule in rulesList)
            {
                try
                {
                    var matches = await EvaluateRuleAsync(rule, video);
                    if (matches)
                    {
                        _logger.LogInformation("Rule matched: {RuleName} (ID: {RuleId}) for video: {VideoTitle}",
                            rule.Name, rule.Id, video.Title);

                        await ExecuteRuleActionsAsync(rule, video);
                        matchedRuleIds.Add(rule.Id);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to evaluate rule: {RuleName} (ID: {RuleId})",
                        rule.Name, rule.Id);
                }
            }

            stopwatch.Stop();
            _logger.LogPerformance("EvaluateRules", stopwatch.Elapsed, new
            {
                VideoUrl = video.Url,
                RulesEvaluated = rulesList.Count,
                RulesMatched = matchedRuleIds.Count
            });

            return matchedRuleIds;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Error evaluating rules for video: {VideoUrl}", video.Url);
            return matchedRuleIds;
        }
    }

    /// <summary>
    /// Evaluate a specific rule against a video
    /// Returns true if the rule matches the video
    /// </summary>
    public Task<bool> EvaluateRuleAsync(DownloadRule rule, Video video)
    {
        _logger.LogDebug("Evaluating rule: {RuleName} (ID: {RuleId}) against video: {VideoTitle}",
            rule.Name, rule.Id, video.Title);

        // Disabled rules never match
        if (!rule.IsEnabled)
        {
            _logger.LogDebug("Rule is disabled: {RuleName}", rule.Name);
            return Task.FromResult(false);
        }

        var conditions = rule.GetConditions();
        if (conditions.Count == 0)
        {
            _logger.LogWarning("Rule has no conditions: {RuleName} (ID: {RuleId})", rule.Name, rule.Id);
            return Task.FromResult(false);
        }

        // Evaluate conditions based on logic operator
        bool result;
        if (rule.LogicOperator == RuleLogicOperator.All)
        {
            // AND logic - all conditions must be true
            result = conditions.All(condition => EvaluateCondition(condition, video));
            _logger.LogDebug("Rule evaluation (ALL): {RuleName} = {Result}", rule.Name, result);
        }
        else
        {
            // OR logic - any condition must be true
            result = conditions.Any(condition => EvaluateCondition(condition, video));
            _logger.LogDebug("Rule evaluation (ANY): {RuleName} = {Result}", rule.Name, result);
        }

        return Task.FromResult(result);
    }

    /// <summary>
    /// Evaluate a single condition against a video
    /// </summary>
    private bool EvaluateCondition(RuleCondition condition, Video video)
    {
        try
        {
            return condition.Type switch
            {
                RuleConditionType.TitleContains => EvaluateTitleContains(condition, video),
                RuleConditionType.TitleMatchesRegex => EvaluateTitleMatchesRegex(condition, video),
                RuleConditionType.UploaderMatches => EvaluateUploaderMatches(condition, video),
                RuleConditionType.DurationRange => EvaluateDurationRange(condition, video),
                RuleConditionType.UploadDateRange => EvaluateUploadDateRange(condition, video),
                RuleConditionType.HasSubtitles => EvaluateHasSubtitles(condition, video),
                RuleConditionType.ResolutionMatches => EvaluateResolutionMatches(condition, video),
                RuleConditionType.ViewCountRange => EvaluateViewCountRange(condition, video),
                RuleConditionType.FileSizeRange => RuleEvaluator.MatchesFileSize(condition.Value, video) == true,
                RuleConditionType.AgeLimitAbove => RuleEvaluator.AgeLimitIsAbove(condition.Value, video) == true,
                _ => false
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error evaluating condition: Type={ConditionType}, Value={Value}",
                condition.Type, condition.Value);
            return false;
        }
    }

    private bool EvaluateTitleContains(RuleCondition condition, Video video)
    {
        if (string.IsNullOrWhiteSpace(video.Title) || string.IsNullOrWhiteSpace(condition.Value))
            return false;

        var result = video.Title.Contains(condition.Value, StringComparison.OrdinalIgnoreCase);
        _logger.LogDebug("TitleContains: '{Title}' contains '{Value}' = {Result}",
            video.Title, condition.Value, result);
        return result;
    }

    private bool EvaluateTitleMatchesRegex(RuleCondition condition, Video video)
    {
        if (string.IsNullOrWhiteSpace(video.Title) || string.IsNullOrWhiteSpace(condition.Value))
            return false;

        try
        {
            var regex = new Regex(condition.Value, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
            var result = regex.IsMatch(video.Title);
            _logger.LogDebug("TitleMatchesRegex: '{Title}' matches '{Pattern}' = {Result}",
                video.Title, condition.Value, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Invalid regex pattern: {Pattern}", condition.Value);
            return false;
        }
    }

    private bool EvaluateUploaderMatches(RuleCondition condition, Video video)
    {
        if (string.IsNullOrWhiteSpace(video.Uploader) || string.IsNullOrWhiteSpace(condition.Value))
            return false;

        var result = video.Uploader.Equals(condition.Value, StringComparison.OrdinalIgnoreCase);
        _logger.LogDebug("UploaderMatches: '{Uploader}' == '{Value}' = {Result}",
            video.Uploader, condition.Value, result);
        return result;
    }

    private bool EvaluateDurationRange(RuleCondition condition, Video video)
    {
        if (!video.Duration.HasValue)
            return false;

        try
        {
            var range = JsonSerializer.Deserialize<DurationRange>(condition.Value);
            if (range == null)
                return false;

            var durationSeconds = (int)video.Duration.Value.TotalSeconds;

            var result = true;
            if (range.MinSeconds.HasValue && durationSeconds < range.MinSeconds.Value)
                result = false;
            if (range.MaxSeconds.HasValue && durationSeconds > range.MaxSeconds.Value)
                result = false;

            _logger.LogDebug("DurationRange: {Duration}s in [{Min}, {Max}] = {Result}",
                durationSeconds, range.MinSeconds, range.MaxSeconds, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Invalid duration range JSON: {Value}", condition.Value);
            return false;
        }
    }

    private bool EvaluateUploadDateRange(RuleCondition condition, Video video)
    {
        if (!video.UploadDate.HasValue)
            return false;

        try
        {
            var range = JsonSerializer.Deserialize<DateRange>(condition.Value);
            if (range == null)
                return false;

            var uploadDate = video.UploadDate.Value;

            var result = true;
            if (range.StartDate.HasValue && uploadDate < range.StartDate.Value)
                result = false;
            if (range.EndDate.HasValue && uploadDate > range.EndDate.Value)
                result = false;

            _logger.LogDebug("UploadDateRange: {UploadDate} in [{Start}, {End}] = {Result}",
                uploadDate, range.StartDate, range.EndDate, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Invalid date range JSON: {Value}", condition.Value);
            return false;
        }
    }

    private bool EvaluateHasSubtitles(RuleCondition condition, Video video)
    {
        var hasSubtitles = video.SubtitleFiles != null && video.SubtitleFiles.Any();
        var expectedValue = condition.Value.Equals("true", StringComparison.OrdinalIgnoreCase);

        var result = hasSubtitles == expectedValue;
        _logger.LogDebug("HasSubtitles: {HasSubtitles} == {Expected} = {Result}",
            hasSubtitles, expectedValue, result);
        return result;
    }

    private bool EvaluateResolutionMatches(RuleCondition condition, Video video)
    {
        if (string.IsNullOrWhiteSpace(video.Quality) || string.IsNullOrWhiteSpace(condition.Value))
            return false;

        var result = video.Quality.Contains(condition.Value, StringComparison.OrdinalIgnoreCase);
        _logger.LogDebug("ResolutionMatches: '{Quality}' contains '{Value}' = {Result}",
            video.Quality, condition.Value, result);
        return result;
    }

    private bool EvaluateViewCountRange(RuleCondition condition, Video video)
    {
        if (!video.ViewCount.HasValue)
            return false;

        try
        {
            var range = JsonSerializer.Deserialize<ViewCountRange>(condition.Value);
            if (range == null)
                return false;

            var viewCount = video.ViewCount.Value;

            var result = true;
            if (range.MinViews.HasValue && viewCount < range.MinViews.Value)
                result = false;
            if (range.MaxViews.HasValue && viewCount > range.MaxViews.Value)
                result = false;

            _logger.LogDebug("ViewCountRange: {ViewCount} in [{Min}, {Max}] = {Result}",
                viewCount, range.MinViews, range.MaxViews, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Invalid view count range JSON: {Value}", condition.Value);
            return false;
        }
    }

    /// <summary>The clock for "uploaded in the last N days"; tests set their own.</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    public Task<FoundVideoRules> ApplyToFoundVideosAsync(IReadOnlyList<Video> videos, int? channelId, int? playlistId) =>
        ApplyAsync(videos, new RuleContext(channelId, playlistId, UtcNow(), FoundByCheck: true));

    public Task<FoundVideoRules> ApplyToFoundVideosAsync(IReadOnlyList<Video> videos, IReadOnlyDictionary<int, IReadOnlyCollection<int>> playlistsOfVideos) =>
        ApplyAsync(videos, new RuleContext(null, null, UtcNow(), FoundByCheck: true) { PlaylistsOfVideos = playlistsOfVideos });

    private async Task<FoundVideoRules> ApplyAsync(IReadOnlyList<Video> videos, RuleContext context)
    {
        var outcome = new FoundVideoRules();
        if (videos.Count == 0)
            return outcome;

        var rules = (await _repository.GetEnabledAsync()).ToList();
        if (rules.Count == 0)
        {
            outcome.Unmatched.AddRange(videos);
            return outcome;
        }

        var stopwatch = Stopwatch.StartNew();
        var unknown = new Dictionary<(int RuleId, string Field), (DownloadRule Rule, int Count)>();
        foreach (var video in videos)
        {
            DownloadRule? winner = null;
            foreach (var rule in rules)
            {
                var result = RuleEvaluator.Evaluate(rule, video, context);
                if (result.Matches)
                {
                    winner = rule;
                    break;
                }

                if (result.Unknown != null)
                {
                    var key = (rule.Id, result.Unknown);
                    unknown[key] = (rule, unknown.TryGetValue(key, out var seen) ? seen.Count + 1 : 1);
                }
            }

            if (winner == null)
            {
                outcome.Unmatched.Add(video);
                continue;
            }

            if (winner.GetActions().Effect == RuleEffect.Skip)
            {
                outcome.Skipped.Add(new RuleMatch(video, winner));
                outcome.Notes.Add($"Skipped by rule '{winner.Name}': {video.Title}");
            }
            else
            {
                outcome.ToDownload.Add(new RuleMatch(video, winner));
                outcome.Notes.Add($"Queued by rule '{winner.Name}': {video.Title}");
            }
        }

        foreach (var ((_, field), (rule, count)) in unknown)
        {
            outcome.Notes.Add(count == 1
                ? $"Rule '{rule.Name}': {field} unknown, not applied"
                : $"Rule '{rule.Name}': {field} unknown for {count} videos, not applied");
        }

        foreach (var match in outcome.Skipped.Concat(outcome.ToDownload))
        {
            try
            {
                await _repository.UpdateMatchStatisticsAsync(match.Rule.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Could not count a match of rule {RuleName}: {Error}", match.Rule.Name, ex.Message);
            }
        }

        stopwatch.Stop();
        _logger.LogInformation("Rules judged {Videos} found videos with {Rules} rules in {Elapsed} ms: {Skipped} skipped, {Download} to download, {Unknown} not judged (ChannelId: {ChannelId}, PlaylistId: {PlaylistId})",
            videos.Count, rules.Count, stopwatch.ElapsedMilliseconds, outcome.Skipped.Count, outcome.ToDownload.Count, unknown.Count,
            context.ChannelId?.ToString() ?? "-", context.PlaylistId?.ToString() ?? "-");
        return outcome;
    }

    #endregion

    #region Rule Actions

    /// <summary>
    /// Execute actions for a matching rule (queue download with specified settings)
    /// </summary>
    public async Task ExecuteRuleActionsAsync(DownloadRule rule, Video video, string? vpnRoute = null)
    {
        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation("Executing rule actions: {RuleName} (ID: {RuleId}) for video: {VideoTitle}",
            rule.Name, rule.Id, video.Title);

        try
        {
            var actions = rule.GetActions();

            // Queue the download with specified priority
            // Cast from Data.DownloadPriority to Models.DownloadPriority (they have the same values)
            var priority = (Models.DownloadPriority)(int)actions.Priority;
            if (vpnRoute == null)
                await _queueManager.AddToQueueAsync(video.Url, priority);
            else
                await _queueManager.AddToQueueAsync(video.Url, priority, vpnRoute);

            _logger.LogInformation("Queued download from rule: {RuleName}, URL: {Url}, Priority: {Priority}, Route: {Route}",
                rule.Name, video.Url, actions.Priority, vpnRoute ?? "(app default)");

            // Update match statistics
            await _repository.UpdateMatchStatisticsAsync(rule.Id);

            stopwatch.Stop();
            _logger.LogPerformance("ExecuteRuleActions", stopwatch.Elapsed, new
            {
                RuleId = rule.Id,
                RuleName = rule.Name,
                VideoUrl = video.Url,
                Priority = actions.Priority
            });
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Failed to execute rule actions: {RuleName} (ID: {RuleId})",
                rule.Name, rule.Id);
            throw;
        }
    }

    #endregion

    #region CRUD Operations

    /// <summary>
    /// Create a new download rule
    /// </summary>
    public async Task<DownloadRule> CreateRuleAsync(DownloadRule rule)
    {
        _logger.LogInformation("Creating new download rule: {RuleName}", rule.Name);

        if (!rule.IsValid())
        {
            _logger.LogWarning("Invalid rule configuration: {RuleName}", rule.Name);
            throw new ArgumentException("Invalid rule configuration", nameof(rule));
        }

        var result = await _repository.AddAsync(rule);

        _logger.LogInformation("Download rule created: {RuleName} (ID: {RuleId})", result.Name, result.Id);
        return result;
    }

    /// <summary>
    /// Update an existing download rule
    /// </summary>
    public async Task<DownloadRule> UpdateRuleAsync(DownloadRule rule)
    {
        _logger.LogInformation("Updating download rule: {RuleName} (ID: {RuleId})", rule.Name, rule.Id);

        var result = await _repository.UpdateAsync(rule);

        _logger.LogInformation("Download rule updated: {RuleName} (ID: {RuleId})", result.Name, result.Id);
        return result;
    }

    /// <summary>
    /// Delete a download rule
    /// </summary>
    public async Task DeleteRuleAsync(int ruleId)
    {
        _logger.LogInformation("Deleting download rule: RuleId={RuleId}", ruleId);

        await _repository.DeleteAsync(ruleId);

        _logger.LogInformation("Download rule deleted: RuleId={RuleId}", ruleId);
    }

    /// <summary>
    /// Get all download rules
    /// </summary>
    public async Task<IEnumerable<DownloadRule>> GetAllRulesAsync()
    {
        return await _repository.GetAllAsync();
    }

    /// <summary>
    /// Get enabled download rules ordered by priority
    /// </summary>
    public async Task<IEnumerable<DownloadRule>> GetEnabledRulesAsync()
    {
        return await _repository.GetEnabledAsync();
    }

    /// <summary>
    /// Get a download rule by ID
    /// </summary>
    public async Task<DownloadRule?> GetRuleByIdAsync(int ruleId)
    {
        return await _repository.GetByIdAsync(ruleId);
    }

    /// <summary>
    /// Get rule statistics
    /// </summary>
    public async Task<RuleStatistics> GetStatisticsAsync()
    {
        var total = await _repository.GetTotalCountAsync();
        var enabled = await _repository.GetEnabledCountAsync();

        var allRules = await _repository.GetAllAsync();
        var totalMatches = allRules.Sum(r => r.MatchCount);

        return new RuleStatistics
        {
            TotalRules = total,
            EnabledRules = enabled,
            DisabledRules = total - enabled,
            TotalMatches = totalMatches
        };
    }

    #endregion
}
