using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for handling auto-download of new videos from subscriptions
/// </summary>
public class AutoDownloadService
{
    private readonly ISubscriptionService _subscriptionService;
    private readonly IDownloadQueueManager _downloadQueue;
    private readonly IPlaylistRepository _playlistRepository;
    private readonly IDownloadRuleService? _rules;
    private readonly ILoggerService _logger;

    public AutoDownloadService(
        ISubscriptionService subscriptionService,
        IDownloadQueueManager downloadQueue,
        IPlaylistRepository playlistRepository,
        IDownloadRuleService? rules = null)
    {
        _rules = rules;
        _logger = LoggerService.ForContext<AutoDownloadService>();
        _subscriptionService = subscriptionService;
        _downloadQueue = downloadQueue;
        _playlistRepository = playlistRepository;
    }

    /// <summary>
    /// Check all subscriptions and queue videos for auto-download
    /// </summary>
    public async Task<int> CheckAndQueueNewVideosAsync()
    {
        var queuedCount = 0;

        try
        {
            // Check all subscriptions for new videos
            var newVideos = await _subscriptionService.CheckAllSubscriptionsForNewVideosAsync();

            // Queue videos using the overload that accepts a collection
            queuedCount = await QueueVideosForAutoDownloadAsync(newVideos);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking for new videos");
        }

        return queuedCount;
    }

    /// <summary>
    /// Queue already-fetched videos for auto-download (used by BackgroundPollingService to avoid duplicate checks)
    /// </summary>
    public async Task<int> QueueVideosForAutoDownloadAsync(IEnumerable<Video> videos)
    {
        var queuedCount = 0;

        try
        {
            // Rules decide first: Skip matches are never queued, Download matches are queued even without auto-download
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = videos.Where(v => !v.SkipAutomaticDownload).ToList();
            if (_rules != null && list.Count > 0)
            {
                var applied = await _rules.ApplyToFoundVideosAsync(list, null, null);
                foreach (var note in applied.Notes)
                    _logger.LogInformation("Auto-download: {Note}", note);
                foreach (var skipped in applied.Skipped)
                    seen.Add(skipped.Video.Url);
                foreach (var match in applied.ToDownload)
                {
                    if (!seen.Add(match.Video.Url))
                        continue;
                    if (await IsDownloadOffAsync(match.Video))
                        continue;
                    var (_, route) = await GetDownloadRouteAsync(match.Video);
                    await _rules.ExecuteRuleActionsAsync(match.Rule, match.Video, route ?? await GetChannelRouteAsync(match.Video));
                    queuedCount++;
                }
            }

            // Queue videos for download from subscriptions with auto-download enabled
            foreach (var video in list)
            {
                if (seen.Contains(video.Url))
                    continue;

                // A stream that has not ended cannot be downloaded yet: the livestream watcher records it or
                // downloads it once it has finished
                if (video.IsWaitingLivestream)
                {
                    _logger.LogInformation("Not auto-downloading {Url}: it is a livestream ({LiveStatus}), left to the livestream watcher",
                        video.Url, video.LiveStatus);
                    continue;
                }

                var (enabled, route) = await GetDownloadRouteAsync(video);
                if (enabled && seen.Add(video.Url))
                {
                    await _downloadQueue.AddToQueueAsync(video.Url, Models.DownloadPriority.Normal, route);
                    queuedCount++;
                }
            }

            _logger.LogInformation("Queued {Count} videos for auto-download", queuedCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error queuing videos for auto-download");
        }

        return queuedCount;
    }

    /// <summary>
    /// Check if a video should be auto-downloaded based on its channel/playlist settings
    /// </summary>
    private async Task<(bool Enabled, string? Route)> GetDownloadRouteAsync(Video video)
    {
        // Check if the video's channel has auto-download enabled; "Don't download" wins over it
        if (video.ChannelId.HasValue)
        {
            var channel = await _subscriptionService.GetChannelByIdAsync(video.ChannelId.Value);
            if (channel is { DontDownload: true })
            {
                LogDownloadOff(video, channel.Name);
                return (false, null);
            }

            if (channel is { IsSubscribed: true, AutoDownload: true })
            {
                return (true, channel.VpnRoute);
            }
        }

        var playlist = await _playlistRepository.GetAutoDownloadPlaylistForVideoAsync(video.Id);
        return (playlist != null, playlist?.VpnRoute);
    }

    /// <summary>True when the video's channel has "Don't download" on: nothing queues its videos by itself.</summary>
    private async Task<bool> IsDownloadOffAsync(Video video)
    {
        if (video.ChannelId is not int channelId ||
            await _subscriptionService.GetChannelByIdAsync(channelId) is not { DontDownload: true } channel)
            return false;

        LogDownloadOff(video, channel.Name);
        return true;
    }

    private void LogDownloadOff(Video video, string channelName) =>
        _logger.LogInformation("Not auto-downloading {Url}: Don't download is on for channel {Channel}", video.Url, channelName);

    /// <summary>The route of the video's channel, whether or not it downloads automatically.</summary>
    private async Task<string?> GetChannelRouteAsync(Video video) => video.ChannelId is int channelId
        ? (await _subscriptionService.GetChannelByIdAsync(channelId))?.VpnRoute
        : null;

    /// <summary>
    /// Get statistics about auto-downloaded videos
    /// </summary>
    public async Task<AutoDownloadStats> GetStatsAsync()
    {
        var stats = await _subscriptionService.GetSubscriptionStatsAsync();

        return new AutoDownloadStats
        {
            NewVideosToday = stats.NewVideosToday,
            NewVideosThisWeek = stats.NewVideosThisWeek,
            SubscriptionsWithAutoDownload = stats.SubscribedChannels // Simplified
        };
    }
}

/// <summary>
/// Statistics about auto-download functionality
/// </summary>
public class AutoDownloadStats
{
    public int NewVideosToday { get; set; }
    public int NewVideosThisWeek { get; set; }
    public int SubscriptionsWithAutoDownload { get; set; }
}
