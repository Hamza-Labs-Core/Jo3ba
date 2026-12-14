using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository for WatchHistory database operations
/// </summary>
public class WatchHistoryRepository : IWatchHistoryRepository
{
    private readonly MakeItOfflineDbContext _context;
    private readonly ILoggerService? _logger;

    public WatchHistoryRepository(MakeItOfflineDbContext context, ILoggerService? logger = null)
    {
        _context = context;
        _logger = logger;
    }

    public async Task<WatchHistory?> GetByVideoIdAsync(int videoId)
    {
        _logger?.LogDebug("Getting watch history for video ID: {VideoId}", videoId);

        return await _context.WatchHistories
            .Include(wh => wh.Video)
            .FirstOrDefaultAsync(wh => wh.VideoId == videoId);
    }

    public async Task<List<WatchHistory>> GetContinueWatchingAsync(bool includeWatched = false, int limit = 20)
    {
        _logger?.LogDebug("Getting continue watching list (includeWatched: {IncludeWatched}, limit: {Limit})",
            includeWatched, limit);

        var query = _context.WatchHistories
            .Include(wh => wh.Video)
            .Where(wh => wh.Video != null);

        if (!includeWatched)
        {
            query = query.Where(wh => !wh.IsWatched && wh.PercentComplete < 90);
        }

        var results = await query
            .OrderByDescending(wh => wh.LastWatchedAt)
            .Take(limit)
            .ToListAsync();

        _logger?.LogDebug("Found {Count} videos for continue watching", results.Count);
        return results;
    }

    public async Task<List<WatchHistory>> GetRecentlyWatchedAsync(int days = 7, int limit = 50)
    {
        var cutoffDate = DateTime.UtcNow.AddDays(-days);
        _logger?.LogDebug("Getting recently watched videos (last {Days} days, limit: {Limit})", days, limit);

        var results = await _context.WatchHistories
            .Include(wh => wh.Video)
            .Where(wh => wh.LastWatchedAt >= cutoffDate && wh.Video != null)
            .OrderByDescending(wh => wh.LastWatchedAt)
            .Take(limit)
            .ToListAsync();

        _logger?.LogDebug("Found {Count} recently watched videos", results.Count);
        return results;
    }

    public async Task<WatchHistory> UpsertAsync(WatchHistory watchHistory)
    {
        _logger?.LogDebug("Upserting watch history for video ID: {VideoId}", watchHistory.VideoId);

        var existing = await _context.WatchHistories
            .FirstOrDefaultAsync(wh => wh.VideoId == watchHistory.VideoId);

        if (existing != null)
        {
            existing.LastPositionSeconds = watchHistory.LastPositionSeconds;
            existing.PercentComplete = watchHistory.PercentComplete;
            existing.LastWatchedAt = watchHistory.LastWatchedAt;
            existing.IsWatched = watchHistory.IsWatched;
            existing.LastPlaybackSpeed = watchHistory.LastPlaybackSpeed;
            existing.TotalWatchTimeSeconds = watchHistory.TotalWatchTimeSeconds;
            existing.PlayCount = watchHistory.PlayCount;

            _logger?.LogDebug("Updated existing watch history for video ID: {VideoId}", watchHistory.VideoId);
        }
        else
        {
            watchHistory.CreatedAt = DateTime.UtcNow;
            _context.WatchHistories.Add(watchHistory);
            _logger?.LogDebug("Created new watch history for video ID: {VideoId}", watchHistory.VideoId);
        }

        await SaveHistoryAsync(watchHistory, watchHistory.IsWatched);
        return existing ?? watchHistory;
    }

    public async Task UpdatePositionAsync(int videoId, double positionSeconds, double durationSeconds, double playbackSpeed = 1.0)
    {
        _logger?.LogDebug("Updating position for video ID: {VideoId} to {Position:F2}s / {Duration:F2}s",
            videoId, positionSeconds, durationSeconds);

        var watchHistory = await _context.WatchHistories
            .FirstOrDefaultAsync(wh => wh.VideoId == videoId);

        var percentComplete = durationSeconds > 0 ? (positionSeconds / durationSeconds) * 100 : 0;
        var isWatched = percentComplete >= 90;

        if (watchHistory != null)
        {
            watchHistory.LastPositionSeconds = positionSeconds;
            watchHistory.PercentComplete = percentComplete;
            watchHistory.LastWatchedAt = DateTime.UtcNow;
            watchHistory.LastPlaybackSpeed = playbackSpeed;

            if (isWatched && !watchHistory.IsWatched)
            {
                watchHistory.IsWatched = true;
                _logger?.LogInformation("Video {VideoId} marked as watched (reached {Percent:F1}%)",
                    videoId, percentComplete);
            }
        }
        else
        {
            watchHistory = new WatchHistory
            {
                VideoId = videoId,
                LastPositionSeconds = positionSeconds,
                PercentComplete = percentComplete,
                LastWatchedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow,
                IsWatched = isWatched,
                LastPlaybackSpeed = playbackSpeed,
                TotalWatchTimeSeconds = 0,
                PlayCount = 1
            };
            _context.WatchHistories.Add(watchHistory);
            _logger?.LogDebug("Created new watch history for video ID: {VideoId}", videoId);
        }

        await SaveHistoryAsync(watchHistory, isWatched);
    }

    public async Task SetWatchedAsync(int videoId, bool isWatched)
    {
        _logger?.LogInformation("Setting video {VideoId} watched status to {IsWatched}", videoId, isWatched);

        var watchHistory = await _context.WatchHistories
            .FirstOrDefaultAsync(wh => wh.VideoId == videoId);

        if (watchHistory != null)
        {
            watchHistory.IsWatched = isWatched;
            watchHistory.LastWatchedAt = DateTime.UtcNow;

            if (isWatched)
            {
                watchHistory.PercentComplete = 100;
            }
        }
        else if (isWatched)
        {
            watchHistory = new WatchHistory
            {
                VideoId = videoId,
                LastPositionSeconds = 0,
                PercentComplete = 100,
                LastWatchedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow,
                IsWatched = true,
                LastPlaybackSpeed = 1.0,
                TotalWatchTimeSeconds = 0,
                PlayCount = 0
            };
            _context.WatchHistories.Add(watchHistory);
        }

        await SaveHistoryAsync(watchHistory, isWatched);
    }

    // Save both changes together even when playback stops before the end event.
    // Replaying a completed video does not remove a newly added Watch Later mark.
    private async Task SaveHistoryAsync(WatchHistory? history, bool completed)
    {
        if (history != null && (completed || history.PercentComplete > 0) &&
            await _context.Videos.FindAsync(history.VideoId) is { } video)
        {
            if (video.NewSince == null || video.NewSince <= history.LastWatchedAt)
                VideoMarks.SetNew(video, false, history.LastWatchedAt);
            if (completed && (video.WatchLaterSince == null || video.WatchLaterSince <= history.LastWatchedAt))
                VideoMarks.SetWatchLater(video, false, history.LastWatchedAt);
        }

        await _context.SaveChangesAsync();
    }

    // Older players could save progress while leaving New set. A download
    // or explicit mark made after the last watch is still new.
    internal static Task<int> ClearStaleNewMarksAsync(MakeItOfflineDbContext context) =>
        context.Videos
            .Where(v => v.IsNew && context.WatchHistories.Any(h =>
                h.VideoId == v.Id && (h.IsWatched || h.PercentComplete > 0) &&
                (v.NewSince == null || h.LastWatchedAt >= v.NewSince)))
            .ExecuteUpdateAsync(update => update
                .SetProperty(v => v.IsNew, false)
                .SetProperty(v => v.NewSince, (DateTime?)null));

    public async Task DeleteAsync(int videoId)
    {
        _logger?.LogInformation("Deleting watch history for video ID: {VideoId}", videoId);

        var watchHistory = await _context.WatchHistories
            .FirstOrDefaultAsync(wh => wh.VideoId == videoId);

        if (watchHistory != null)
        {
            _context.WatchHistories.Remove(watchHistory);
            await _context.SaveChangesAsync();
            _logger?.LogDebug("Watch history deleted for video ID: {VideoId}", videoId);
        }
    }

    public async Task<WatchStatistics> GetStatisticsAsync()
    {
        _logger?.LogDebug("Calculating watch statistics");

        var now = DateTime.UtcNow;
        var weekAgo = now.AddDays(-7);
        var monthAgo = now.AddDays(-30);

        var totalWatched = await _context.WatchHistories
            .CountAsync(wh => wh.IsWatched);

        var totalInProgress = await _context.WatchHistories
            .CountAsync(wh => !wh.IsWatched && wh.PercentComplete > 0);

        var totalWatchTime = await _context.WatchHistories
            .SumAsync(wh => (double?)wh.TotalWatchTimeSeconds) ?? 0;

        var watchedThisWeek = await _context.WatchHistories
            .CountAsync(wh => wh.IsWatched && wh.LastWatchedAt >= weekAgo);

        var watchedThisMonth = await _context.WatchHistories
            .CountAsync(wh => wh.IsWatched && wh.LastWatchedAt >= monthAgo);

        var statistics = new WatchStatistics
        {
            TotalVideosWatched = totalWatched,
            TotalVideosInProgress = totalInProgress,
            TotalWatchTimeHours = totalWatchTime / 3600.0,
            VideosWatchedThisWeek = watchedThisWeek,
            VideosWatchedThisMonth = watchedThisMonth
        };

        _logger?.LogInformation("Watch statistics: {WatchedCount} watched, {InProgressCount} in progress, {WatchTime:F1}h total",
            statistics.TotalVideosWatched, statistics.TotalVideosInProgress, statistics.TotalWatchTimeHours);

        return statistics;
    }
}
