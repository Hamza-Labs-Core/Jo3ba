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

/// <summary>The marks a whole channel, playlist or library folder can be given at once.</summary>
public enum VideoMark
{
    Downloaded,
    Watched,
    New,
    Favourite,
    WatchLater,
    Bookmarked,
    Archived,
    Missing
}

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

    /// <summary>Makes the videos favourites or not. Returns how many changed.</summary>
    Task<int> SetFavoriteAsync(IReadOnlyCollection<int> videoIds, bool favorite);

    /// <summary>Marks the videos as downloaded (<see cref="DownloadStatus.Complete"/>) or not downloaded (<see cref="DownloadStatus.Queued"/>, offered for download again) without touching files on disk; the file is linked again when marked as downloaded. Returns how many changed.</summary>
    Task<int> SetDownloadedAsync(IReadOnlyCollection<int> videoIds, bool downloaded);

    /// <summary>
    /// Sets or clears one mark on every video <paramref name="scope"/> shows: a channel, a playlist, or a library folder
    /// with its subfolders (Tartube's Mark videos). A video being downloaded keeps its downloaded state. Returns how
    /// many changed; files are never touched.
    /// </summary>
    Task<int> MarkAllAsync(Models.LibraryFilter scope, VideoMark mark, bool on);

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
    /// <summary>Why a video is missing when the user marked it so.</summary>
    private const string MarkedMissing = "Marked missing";

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly Func<string?>? _downloadFolder;
    private readonly ILoggerService _logger;

    /// <summary>Whether the caller is the window's thread, which must not wait for the database; replaced in tests.</summary>
    internal Func<bool> IsOnUiThread { get; set; } = () => UiThread.IsCurrent;

    /// <param name="downloadFolder">Where a stored path that is not a full path is.</param>
    public VideoStateService(IDbContextFactory<MakeItOfflineDbContext> contextFactory, Func<string?>? downloadFolder = null)
    {
        _contextFactory = contextFactory;
        _downloadFolder = downloadFolder;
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
                // The file it had when it was marked as not downloaded
                if (string.IsNullOrEmpty(video.FilePath) && !string.IsNullOrEmpty(video.UnlinkedFilePath))
                    video.FilePath = video.UnlinkedFilePath;
                video.MarkedNotDownloadedAt = null;
                changed++;
            }
            else
            {
                // Earlier versions kept the file of a video marked as not downloaded, so it was never offered again
                if (video.Status != DownloadStatus.Complete &&
                    (video.Status == DownloadStatus.Downloading || string.IsNullOrEmpty(video.FilePath)))
                    continue;
                video.Status = DownloadStatus.Queued;
                video.DownloadedAt = null;
                // Without a file it is offered for download; the file itself stays on disk, to be linked again
                var file = video.FileRemovedAt == null ? video.FilePath : null;
                video.FilePath = null;
                video.UnlinkedFilePath = file;
                video.MarkedNotDownloadedAt = now;
                video.FileRemovedAt = null;
                // As in Tartube, a video that is not downloaded is not archived, new or missing
                video.IsArchived = false;
                video.ArchivedAt = null;
                VideoMarks.SetNew(video, false, now);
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

    public Task<int> MarkAllAsync(Models.LibraryFilter scope, VideoMark mark, bool on) =>
        UiThread.QueryAsync("marking all videos", async () =>
        {
            _logger.LogInformation("Marking all videos of {Scope}: {Mark}={On}", scope, mark, on);
            await using var context = await _contextFactory.CreateDbContextAsync();
            var videos = await Data.Repositories.VideoRepository.QueryAsync(context, scope);
            var changed = await MarkAllAsync(context, videos, mark, on, DateTime.UtcNow);
            _logger.LogInformation("Marked {Changed} videos: {Mark}={On}", changed, mark, on);
            return changed;
        }, IsOnUiThread);

    /// <summary>
    /// Changes the videos in the database at once, without loading them. What each mark changes is the same as in the
    /// methods for chosen videos; a test compares them.
    /// </summary>
    private static Task<int> MarkAllAsync(MakeItOfflineDbContext context, IQueryable<Video> videos, VideoMark mark, bool on, DateTime now)
    {
        DateTime? since = on ? now : null;
        return mark switch
        {
            VideoMark.Downloaded => on ? MarkAllDownloadedAsync(videos, now) : MarkAllNotDownloadedAsync(videos, now),
            VideoMark.Watched => MarkAllWatchedAsync(context, videos, on, now),
            VideoMark.New => videos.Where(v => v.IsNew != on).ExecuteUpdateAsync(u => u
                .SetProperty(v => v.IsNew, on).SetProperty(v => v.NewSince, since)),
            VideoMark.Favourite => videos.Where(v => v.IsFavorite != on).ExecuteUpdateAsync(u => u
                .SetProperty(v => v.IsFavorite, on).SetProperty(v => v.FavoriteChangedAt, now)),
            VideoMark.WatchLater => videos.Where(v => v.IsWatchLater != on).ExecuteUpdateAsync(u => u
                .SetProperty(v => v.IsWatchLater, on).SetProperty(v => v.WatchLaterSince, since)),
            VideoMark.Bookmarked => videos.Where(v => v.IsBookmarked != on).ExecuteUpdateAsync(u => u
                .SetProperty(v => v.IsBookmarked, on).SetProperty(v => v.BookmarkedAt, since)),
            VideoMark.Archived => videos.Where(v => v.IsArchived != on).ExecuteUpdateAsync(u => u
                .SetProperty(v => v.IsArchived, on).SetProperty(v => v.ArchivedAt, since)),
            VideoMark.Missing => on
                ? videos.Where(v => !v.IsMissing || v.MissingReason != MarkedMissing).ExecuteUpdateAsync(u => u
                    .SetProperty(v => v.IsMissing, true)
                    .SetProperty(v => v.MissingDetectedAt, v => v.MissingDetectedAt ?? now)
                    .SetProperty(v => v.MissingReason, MarkedMissing))
                : videos.Where(v => v.IsMissing || v.MissingDetectedAt != null || v.MissingReason != null).ExecuteUpdateAsync(u => u
                    .SetProperty(v => v.IsMissing, false)
                    .SetProperty(v => v.MissingDetectedAt, (DateTime?)null)
                    .SetProperty(v => v.MissingReason, (string?)null)),
            _ => throw new ArgumentOutOfRangeException(nameof(mark), mark, null)
        };
    }

    private static Task<int> MarkAllDownloadedAsync(IQueryable<Video> videos, DateTime now) =>
        videos.Where(v => v.Status != DownloadStatus.Complete && v.Status != DownloadStatus.Downloading)
            .ExecuteUpdateAsync(u => u
                .SetProperty(v => v.Status, DownloadStatus.Complete)
                .SetProperty(v => v.DownloadedAt, v => v.DownloadedAt ?? now)
                .SetProperty(v => v.ErrorMessage, (string?)null)
                // The file it had when it was marked as not downloaded
                .SetProperty(v => v.FilePath, v => v.FilePath == null || v.FilePath == "" ? v.UnlinkedFilePath : v.FilePath)
                .SetProperty(v => v.UnlinkedFilePath, v => (v.FilePath == null || v.FilePath == "") && v.TemporaryEntry == TemporaryEntry.None ? null : v.UnlinkedFilePath)
                .SetProperty(v => v.MarkedNotDownloadedAt, (DateTime?)null));

    private static Task<int> MarkAllNotDownloadedAsync(IQueryable<Video> videos, DateTime now) =>
        videos.Where(v => v.Status == DownloadStatus.Complete ||
                          (v.Status != DownloadStatus.Downloading && v.FilePath != null && v.FilePath != ""))
            .ExecuteUpdateAsync(u => u
                .SetProperty(v => v.Status, DownloadStatus.Queued)
                .SetProperty(v => v.DownloadedAt, (DateTime?)null)
                .SetProperty(v => v.UnlinkedFilePath, v => v.FileRemovedAt == null ? v.FilePath : null)
                .SetProperty(v => v.FilePath, (string?)null)
                .SetProperty(v => v.MarkedNotDownloadedAt, now)
                .SetProperty(v => v.FileRemovedAt, (DateTime?)null)
                .SetProperty(v => v.IsArchived, false)
                .SetProperty(v => v.ArchivedAt, (DateTime?)null)
                .SetProperty(v => v.IsNew, false)
                .SetProperty(v => v.NewSince, (DateTime?)null)
                .SetProperty(v => v.IsMissing, false)
                .SetProperty(v => v.MissingDetectedAt, (DateTime?)null)
                .SetProperty(v => v.MissingReason, (string?)null));

    private static async Task<int> MarkAllWatchedAsync(MakeItOfflineDbContext context, IQueryable<Video> videos, bool on, DateTime now)
    {
        // Read before anything changes: the first change already takes videos out of a view such as Unwatched or New
        var ids = await videos.Select(v => v.Id).ToListAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var changed = await context.WatchHistories
            .Where(w => w.IsWatched != on && ids.Contains(w.VideoId))
            .ExecuteUpdateAsync(u => u
                .SetProperty(w => w.IsWatched, on)
                .SetProperty(w => w.LastWatchedAt, now)
                .SetProperty(w => w.PercentComplete, w => on ? 100 : w.PercentComplete));
        if (on)
        {
            // A video never played has no history yet
            var played = await context.WatchHistories.Select(w => w.VideoId).ToListAsync();
            var unplayed = ids.Except(played).ToList();
            foreach (var part in unplayed.Chunk(1000))
            {
                context.WatchHistories.AddRange(part.Select(id => new WatchHistory
                {
                    VideoId = id,
                    IsWatched = true,
                    PercentComplete = 100,
                    LastWatchedAt = now,
                    CreatedAt = now
                }));
                await context.SaveChangesAsync();
                context.ChangeTracker.Clear();
            }

            // Watching ends "new" and takes the video out of watch later
            await context.Videos.Where(v => ids.Contains(v.Id) && (v.IsNew || v.IsWatchLater)).ExecuteUpdateAsync(u => u
                .SetProperty(v => v.IsNew, false)
                .SetProperty(v => v.NewSince, (DateTime?)null)
                .SetProperty(v => v.IsWatchLater, false)
                .SetProperty(v => v.WatchLaterSince, (DateTime?)null));
            changed += unplayed.Count;
        }

        await transaction.CommitAsync();
        return changed;
    }

    public Task<int> SetFavoriteAsync(IReadOnlyCollection<int> videoIds, bool favorite) =>
        SetMarkAsync(videoIds, favorite ? "favourite" : "not favourite", (video, now) =>
        {
            if (video.IsFavorite == favorite)
                return false;
            video.IsFavorite = favorite;
            video.FavoriteChangedAt = now;
            return true;
        });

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
                var nextReason = string.IsNullOrWhiteSpace(reason) ? MarkedMissing : reason.Trim();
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

        foreach (var video in candidates)
            video.FilePath = VideoPlayerService.ResolveVideoFilePath(video.FilePath, _downloadFolder?.Invoke()) ?? video.FilePath;

        // A file another library video records is never taken for this one. Paths are compared in memory: stored
        // paths may differ in case or slashes, which SQL would take for other paths
        var recorded = (await context.Videos.AsNoTracking()
                .Where(v => v.FilePath != null && v.FilePath != "")
                .Select(v => v.FilePath!)
                .ToListAsync())
            .Select(FullPath)
            .Where(p => p != null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var listings = new ConcurrentDictionary<string, IReadOnlyList<string>?>(StringComparer.OrdinalIgnoreCase);
        var list = listFolder ?? MissingVideoDetector.ListFolder;
        string? FindRenamed(Video video) => MissingVideoDetector.FindRenamedFile(video.FilePath!,
            DuplicateDetectionService.ExtractId(video.Url), folder => listings.GetOrAdd(folder, list),
            file => FullPath(file) is { } full && recorded.Contains(full));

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

    private string? FullPath(string? path) => LibraryVideoRemover.FullPath(path, _downloadFolder?.Invoke());
}
