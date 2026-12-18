using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// What a user marks on videos in the Library, such as watched. Each call uses its own short-lived database context.
/// </summary>
public interface IVideoStateService
{
    /// <summary>
    /// Marks the videos watched or unwatched, as the player does. Unwatched keeps the position the player saved.
    /// Returns how many videos changed; unknown ids are skipped.
    /// </summary>
    Task<int> SetWatchedAsync(IReadOnlyCollection<int> videoIds, bool watched);

    /// <summary>Marks the videos new or not new. Returns how many changed.</summary>
    Task<int> SetNewAsync(IReadOnlyCollection<int> videoIds, bool isNew);

    /// <summary>"Mark all as not new": clears new on every video that <paramref name="filter"/> shows. Returns how many.</summary>
    Task<int> ClearNewAsync(Models.LibraryFilter filter);

    /// <summary>Puts the videos in the watch-later list or takes them out. Never queues a download. Returns how many changed.</summary>
    Task<int> SetWatchLaterAsync(IReadOnlyCollection<int> videoIds, bool watchLater);

    /// <summary>Bookmarks the videos or removes their bookmarks. Returns how many changed.</summary>
    Task<int> SetBookmarkedAsync(IReadOnlyCollection<int> videoIds, bool bookmarked);

    /// <summary>Marks the videos as downloaded (<see cref="DownloadStatus.Complete"/>) or not downloaded (<see cref="DownloadStatus.Queued"/>) without touching files on disk. Returns how many changed.</summary>
    Task<int> SetDownloadedAsync(IReadOnlyCollection<int> videoIds, bool downloaded);

    /// <summary>Marks every undownloaded video of <paramref name="channelId"/> as downloaded without touching files on disk. Returns how many changed.</summary>
    Task<int> MarkChannelDownloadedAsync(int channelId);

    /// <summary>
    /// Marks every video of the channel, or of the playlist, as downloaded or not downloaded without touching files on
    /// disk. Exactly one of the ids is given. Returns how many changed.
    /// </summary>
    Task<int> SetAllDownloadedAsync(int? channelId, int? playlistId, bool downloaded);

    /// <summary>Marks videos as missing (removed online or missing on disk) or clears the missing flag. Returns how many changed.</summary>
    Task<int> SetMissingAsync(IReadOnlyCollection<int> videoIds, bool isMissing, string? reason = null);

    /// <summary>
    /// Audits library videos in parallel for missing local files and unavailable/removed download errors, updating
    /// <see cref="Video.IsMissing"/>. A video whose file is gone but is found under another name in its folder (another
    /// extension, or the video's ID in the name) is pointed at that file instead (<paramref name="listFolder"/>).
    /// </summary>
    Task<MissingVideoAuditResult> ScanMissingVideosAsync(Func<string, bool>? fileExists = null,
        Func<string, IReadOnlyList<string>?>? listFolder = null);
}

/// <inheritdoc />
public sealed class VideoStateService : IVideoStateService
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;

    public VideoStateService(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
        _logger = LoggerService.ForContext<VideoStateService>();
    }

    public async Task<int> SetWatchedAsync(IReadOnlyCollection<int> videoIds, bool watched)
    {
        var ids = videoIds.Distinct().ToList();
        _logger.LogInformation("Marking {Count} videos as {State}: {Ids}", ids.Count, watched ? "watched" : "unwatched", ids);
        if (ids.Count == 0)
            return 0;

        await using var context = await _contextFactory.CreateDbContextAsync();
        var videos = await context.Videos.Where(v => ids.Contains(v.Id)).ToListAsync();
        var known = videos.Select(v => v.Id).ToList();
        var histories = await context.WatchHistories.Where(w => ids.Contains(w.VideoId)).ToDictionaryAsync(w => w.VideoId);
        var now = DateTime.UtcNow;
        var changed = 0;

        foreach (var id in known)
        {
            if (histories.TryGetValue(id, out var history))
            {
                if (history.IsWatched == watched)
                    continue;

                history.IsWatched = watched;
                history.LastWatchedAt = now;
                if (watched)
                    history.PercentComplete = 100;
                changed++;
            }
            else if (watched)
            {
                context.WatchHistories.Add(new WatchHistory
                {
                    VideoId = id,
                    IsWatched = true,
                    PercentComplete = 100,
                    LastWatchedAt = now,
                    CreatedAt = now
                });
                changed++;
            }
        }

        if (watched)
        {
            // Watching ends "new" and takes the video out of watch later
            var cleared = videos.Count(v => VideoMarks.Watched(v, now));
            _logger.LogInformation("Watching cleared new or watch later on {Cleared} videos", cleared);
        }

        await context.SaveChangesAsync();
        _logger.LogInformation("Marked {Changed} of {Count} videos as {State} ({Unknown} not in the library)",
            changed, ids.Count, watched ? "watched" : "unwatched", ids.Count - known.Count);
        return changed;
    }

    public Task<int> SetNewAsync(IReadOnlyCollection<int> videoIds, bool isNew) =>
        SetMarkAsync(videoIds, isNew ? "new" : "not new", (video, now) => VideoMarks.SetNew(video, isNew, now));

    public Task<int> SetWatchLaterAsync(IReadOnlyCollection<int> videoIds, bool watchLater) =>
        SetMarkAsync(videoIds, watchLater ? "watch later" : "not watch later", (video, now) => VideoMarks.SetWatchLater(video, watchLater, now));

    public Task<int> SetBookmarkedAsync(IReadOnlyCollection<int> videoIds, bool bookmarked) =>
        SetMarkAsync(videoIds, bookmarked ? "bookmarked" : "not bookmarked", (video, now) => VideoMarks.SetBookmarked(video, bookmarked, now));

    public async Task<int> SetDownloadedAsync(IReadOnlyCollection<int> videoIds, bool downloaded)
    {
        var ids = videoIds.Distinct().ToList();
        var state = downloaded ? "downloaded" : "not downloaded";
        _logger.LogInformation("Marking {Count} videos as {State}: {Ids}", ids.Count, state, ids);
        if (ids.Count == 0)
            return 0;

        await using var context = await _contextFactory.CreateDbContextAsync();
        var videos = await context.Videos.Where(v => ids.Contains(v.Id)).ToListAsync();
        var now = DateTime.UtcNow;
        var changed = 0;

        foreach (var video in videos)
        {
            if (downloaded)
            {
                if (video.Status == DownloadStatus.Complete)
                    continue;
                video.Status = DownloadStatus.Complete;
                video.DownloadedAt ??= now;
                video.ErrorMessage = null;
                changed++;
            }
            else
            {
                if (video.Status != DownloadStatus.Complete)
                    continue;
                video.Status = DownloadStatus.Queued;
                video.DownloadedAt = null;
                changed++;
            }
        }

        await context.SaveChangesAsync();
        _logger.LogInformation("Marked {Changed} of {Count} videos as {State}", changed, ids.Count, state);
        return changed;
    }

    public Task<int> MarkChannelDownloadedAsync(int channelId) => SetAllDownloadedAsync(channelId, null, true);

    public async Task<int> SetAllDownloadedAsync(int? channelId, int? playlistId, bool downloaded)
    {
        if (channelId == null == (playlistId == null))
            throw new ArgumentException("Give a channel or a playlist, not both");

        var state = downloaded ? "downloaded" : "not downloaded";
        var id = channelId ?? playlistId ?? 0;
        _logger.LogInformation("Marking all videos of {Kind} {Id} as {State}",
            channelId != null ? "channel" : "playlist", id, state);
        await using var context = await _contextFactory.CreateDbContextAsync();
        var query = channelId is int channel
            ? context.Videos.Where(v => v.ChannelId == channel)
            : context.Videos.Where(v => v.PlaylistVideos.Any(pv => pv.PlaylistId == playlistId));
        // A video that is being downloaded keeps its state
        var videos = downloaded
            ? await query.Where(v => v.Status != DownloadStatus.Complete && v.Status != DownloadStatus.Downloading).ToListAsync()
            : await query.Where(v => v.Status == DownloadStatus.Complete).ToListAsync();

        var now = DateTime.UtcNow;
        foreach (var video in videos)
        {
            if (downloaded)
            {
                video.Status = DownloadStatus.Complete;
                video.DownloadedAt ??= now;
                video.ErrorMessage = null;
            }
            else
            {
                video.Status = DownloadStatus.Queued;
                video.DownloadedAt = null;
            }
        }

        await context.SaveChangesAsync();
        _logger.LogInformation("Marked {Count} videos of {Kind} {Id} as {State}",
            videos.Count, channelId != null ? "channel" : "playlist", id, state);
        return videos.Count;
    }

    public async Task<int> SetMissingAsync(IReadOnlyCollection<int> videoIds, bool isMissing, string? reason = null)
    {
        var ids = videoIds.Distinct().ToList();
        var state = isMissing ? "missing" : "not missing";
        _logger.LogInformation("Marking {Count} videos as {State}: {Ids}", ids.Count, state, ids);
        if (ids.Count == 0)
            return 0;

        await using var context = await _contextFactory.CreateDbContextAsync();
        var videos = await context.Videos.Where(v => ids.Contains(v.Id)).ToListAsync();
        var now = DateTime.UtcNow;
        var changed = 0;

        foreach (var video in videos)
        {
            if (isMissing)
            {
                var nextReason = string.IsNullOrWhiteSpace(reason) ? "Marked missing" : reason.Trim();
                if (video.IsMissing && string.Equals(video.MissingReason, nextReason, StringComparison.Ordinal))
                    continue;
                video.IsMissing = true;
                video.MissingDetectedAt ??= now;
                video.MissingReason = nextReason;
                changed++;
            }
            else
            {
                if (!video.IsMissing && video.MissingDetectedAt == null && video.MissingReason == null)
                    continue;
                video.IsMissing = false;
                video.MissingDetectedAt = null;
                video.MissingReason = null;
                changed++;
            }
        }

        await context.SaveChangesAsync();
        _logger.LogInformation("Marked {Changed} of {Count} videos as {State}", changed, ids.Count, state);
        return changed;
    }

    public async Task<MissingVideoAuditResult> ScanMissingVideosAsync(Func<string, bool>? fileExists = null,
        Func<string, IReadOnlyList<string>?>? listFolder = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _logger.LogInformation("Starting missing videos audit across library");

        await using var context = await _contextFactory.CreateDbContextAsync();
        var candidates = await context.Videos
            .AsNoTracking()
            .Where(v =>
                (v.Status == DownloadStatus.Complete && v.FileRemovedAt == null && v.FilePath != null && v.FilePath != "")
                || (v.Status == DownloadStatus.Failed && !v.IsMissing && v.ErrorMessage != null && v.ErrorMessage != ""))
            .ToListAsync();

        // A file another library video records is never taken for this one. Paths are compared in memory: stored
        // paths may differ in case or slashes, which SQL would take for other paths
        var recorded = (await context.Videos.AsNoTracking()
                .Where(v => v.FilePath != null && v.FilePath != "")
                .Select(v => v.FilePath!)
                .ToListAsync())
            .Select(NormalizePath)
            .Where(p => p != null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var listings = new ConcurrentDictionary<string, IReadOnlyList<string>?>(StringComparer.OrdinalIgnoreCase);
        var list = listFolder ?? MissingVideoDetector.ListFolder;
        string? FindRenamed(Video video) => MissingVideoDetector.FindRenamedFile(video.FilePath!,
            DuplicateDetectionService.ExtractId(video.Url), folder => listings.GetOrAdd(folder, list),
            file => NormalizePath(file) is { } full && recorded.Contains(full));

        var audit = await Task.Run(() => MissingVideoDetector.Audit(candidates, fileExists, FindRenamed));
        var now = DateTime.UtcNow;

        foreach (var relink in audit.Relinked)
        {
            long? size = null;
            try
            {
                size = new FileInfo(relink.NewPath).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _logger.LogDebug("Could not read the size of {Path}: {Error}", relink.NewPath, ex.Message);
            }

            var format = Path.GetExtension(relink.NewPath).TrimStart('.').ToLowerInvariant();
            await context.Videos
                .Where(v => v.Id == relink.VideoId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(v => v.FilePath, relink.NewPath)
                    .SetProperty(v => v.FileSizeBytes, v => size ?? v.FileSizeBytes)
                    .SetProperty(v => v.Format, format)
                    .SetProperty(v => v.IsMissing, false)
                    .SetProperty(v => v.MissingDetectedAt, (DateTime?)null)
                    .SetProperty(v => v.MissingReason, (string?)null));
            _logger.LogInformation("Found the file of VideoId={VideoId} under another name: {OldPath} is now {NewPath}",
                relink.VideoId, relink.OldPath, relink.NewPath);
        }

        if (audit.MissingOnDiskIds.Count > 0)
        {
            await context.Videos
                .Where(v => audit.MissingOnDiskIds.Contains(v.Id))
                .ExecuteUpdateAsync(set => set
                    .SetProperty(v => v.IsMissing, true)
                    .SetProperty(v => v.MissingDetectedAt, now)
                    .SetProperty(v => v.MissingReason, MissingVideoDetector.MissingOnDiskReason));
        }

        if (audit.UnavailableOnlineIds.Count > 0)
        {
            await context.Videos
                .Where(v => audit.UnavailableOnlineIds.Contains(v.Id))
                .ExecuteUpdateAsync(set => set
                    .SetProperty(v => v.IsMissing, true)
                    .SetProperty(v => v.MissingDetectedAt, now)
                    .SetProperty(v => v.MissingReason, MissingVideoDetector.UnavailableOnlineReason));
        }

        if (audit.RestoredOnDiskIds.Count > 0)
        {
            await context.Videos
                .Where(v => audit.RestoredOnDiskIds.Contains(v.Id))
                .ExecuteUpdateAsync(set => set
                    .SetProperty(v => v.IsMissing, false)
                    .SetProperty(v => v.MissingDetectedAt, (DateTime?)null)
                    .SetProperty(v => v.MissingReason, (string?)null));
        }

        sw.Stop();
        _logger.LogInformation(
            "Missing videos audit finished in {DurationMs}ms: CheckedLocal={Checked}, MissingOnDisk={MissingDisk}, UnavailableOnline={Unavailable}, Restored={Restored}, FoundUnderAnotherName={Relinked}",
            sw.ElapsedMilliseconds, audit.CheckedLocalFiles, audit.MissingOnDiskIds.Count, audit.UnavailableOnlineIds.Count, audit.RestoredOnDiskIds.Count, audit.Relinked.Count);
        return audit;
    }

    public async Task<int> ClearNewAsync(Models.LibraryFilter filter)
    {
        _logger.LogInformation("Marking all new videos of the view as not new: {Filter}", filter);
        await using var context = await _contextFactory.CreateDbContextAsync();
        var query = await Data.Repositories.VideoRepository.QueryAsync(context, filter with { NewOnly = true });
        var ids = await query.Select(v => v.Id).ToListAsync();
        if (ids.Count == 0)
        {
            _logger.LogInformation("No new videos in the view");
            return 0;
        }

        var cleared = await context.Videos
            .Where(v => ids.Contains(v.Id))
            .ExecuteUpdateAsync(set => set
                .SetProperty(v => v.IsNew, false)
                .SetProperty(v => v.NewSince, (DateTime?)null));
        _logger.LogInformation("Marked {Count} videos as not new", cleared);
        return cleared;
    }

    /// <summary>Changes one mark on the videos and saves; unknown ids are skipped.</summary>
    private async Task<int> SetMarkAsync(IReadOnlyCollection<int> videoIds, string state, Func<Video, DateTime, bool> change)
    {
        var ids = videoIds.Distinct().ToList();
        _logger.LogInformation("Marking {Count} videos as {State}: {Ids}", ids.Count, state, ids);
        if (ids.Count == 0)
            return 0;

        await using var context = await _contextFactory.CreateDbContextAsync();
        var videos = await context.Videos.Where(v => ids.Contains(v.Id)).ToListAsync();
        var now = DateTime.UtcNow;
        var changed = videos.Count(v => change(v, now));
        await context.SaveChangesAsync();

        _logger.LogInformation("Marked {Changed} of {Count} videos as {State} ({Unknown} not in the library)",
            changed, ids.Count, state, ids.Count - videos.Count);
        return changed;
    }

    private static string? NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
