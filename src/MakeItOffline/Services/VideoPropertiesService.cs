using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What the video's properties can change: its description and its marks.</summary>
public sealed record VideoPropertiesEdit(string? Description, bool IsFavorite, bool IsNew, bool IsWatchLater, bool IsBookmarked, bool IsWatched);

/// <summary>Why setting a video's file did not happen; null when it did.</summary>
public sealed record VideoFileChange(Video? Video, string? Problem);

/// <summary>
/// Edits a video's properties from its details: description, marks, its file on disk, and clearing its kept errors
/// and warnings. Each call uses its own short-lived database context.
/// </summary>
public sealed class VideoPropertiesService
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly Func<DateTime> _utcNow;
    private readonly ILoggerService _logger;

    public VideoPropertiesService(IDbContextFactory<MakeItOfflineDbContext> contextFactory, Func<DateTime>? utcNow = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _logger = LoggerService.ForContext<VideoPropertiesService>();
    }

    /// <summary>Saves the description and marks. Returns the saved video, or null when it is no longer in the library.</summary>
    public async Task<Video?> SaveAsync(int videoId, VideoPropertiesEdit edit)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        // Watched first: marking a video watched clears New, and the marks chosen here must win over that.
        // Watched lives in the watch history, as the player keeps it.
        if (await context.Videos.AnyAsync(v => v.Id == videoId))
        {
            var watched = await context.WatchHistories.AsNoTracking().AnyAsync(w => w.VideoId == videoId && w.IsWatched);
            if (watched != edit.IsWatched)
                await new VideoStateService(_contextFactory).SetWatchedAsync([videoId], edit.IsWatched);
        }

        var video = await context.Videos.FirstOrDefaultAsync(v => v.Id == videoId);
        if (video == null)
        {
            _logger.LogWarning("Video properties not saved: VideoId={VideoId} is not in the library", videoId);
            return null;
        }

        var now = _utcNow();
        video.Description = string.IsNullOrWhiteSpace(edit.Description) ? null : edit.Description;
        if (video.IsFavorite != edit.IsFavorite)
        {
            video.IsFavorite = edit.IsFavorite;
            video.FavoriteChangedAt = now;
        }

        VideoMarks.SetNew(video, edit.IsNew, now);
        VideoMarks.SetWatchLater(video, edit.IsWatchLater, now);
        VideoMarks.SetBookmarked(video, edit.IsBookmarked, now);
        await context.SaveChangesAsync();

        _logger.LogInformation("Video properties saved: VideoId={VideoId}, Favourite={Favourite}, New={New}, WatchLater={WatchLater}, Bookmarked={Bookmarked}, Watched={Watched}, DescriptionLength={Length}",
            videoId, edit.IsFavorite, edit.IsNew, edit.IsWatchLater, edit.IsBookmarked, edit.IsWatched, edit.Description?.Length ?? 0);
        video.IsWatched = edit.IsWatched;
        return video;
    }

    /// <summary>
    /// Makes <paramref name="path"/> the video's file: it is downloaded, with that file's size, and no longer missing.
    /// The file must exist and no other library video may use it. Nothing on disk is moved or changed.
    /// </summary>
    public async Task<VideoFileChange> SetFileAsync(int videoId, string path, bool? windows = null)
    {
        var onWindows = windows ?? OperatingSystem.IsWindows();
        string full;
        long size;
        try
        {
            full = Path.GetFullPath(path);
            var file = new FileInfo(full);
            if (!file.Exists)
                return new VideoFileChange(null, Loc.F("VideoInfo.FileNotFound", path));
            size = file.Length;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Video file not set: {Path} cannot be read: {Error}", path, ex.Message);
            return new VideoFileChange(null, Loc.F("VideoInfo.FileNotFound", path));
        }

        await using var context = await _contextFactory.CreateDbContextAsync();
        var video = await context.Videos.FirstOrDefaultAsync(v => v.Id == videoId);
        if (video == null)
            return new VideoFileChange(null, Loc.T("VideoInfo.VideoIsGone"));

        // Paths are compared in memory: SQL compares stored text as it is (other casing or slashes on Windows)
        var pattern = AppPaths.FileNameLikePattern(AppPaths.FileNameOf(full, onWindows));
        var others = await context.Videos.AsNoTracking()
            .Where(v => v.Id != videoId && EF.Functions.Like(v.FilePath!, pattern, AppPaths.LikeEscape))
            .Select(v => new { v.Id, v.Title, v.FilePath })
            .ToListAsync();
        if (others.FirstOrDefault(v => AppPaths.SameStoredPath(v.FilePath, full, onWindows)) is { } other)
        {
            _logger.LogWarning("Video file not set: VideoId={VideoId}, {Path} is the file of VideoId={OtherId}", videoId, full, other.Id);
            return new VideoFileChange(null, Loc.F("VideoInfo.FileUsedByAnotherVideo", other.Title));
        }

        var previous = video.FilePath;
        video.FilePath = full;
        video.FileSizeBytes = size;
        video.Status = DownloadStatus.Complete;
        video.DownloadedAt ??= _utcNow();
        if (!AppPaths.SameStoredPath(previous, full, onWindows))
            video.FileAddedAt = _utcNow();
        video.FileRemovedAt = null;
        video.IsMissing = false;
        video.MissingDetectedAt = null;
        video.MissingReason = null;
        video.ErrorMessage = null;
        await context.SaveChangesAsync();
        _logger.LogInformation("Video file set: VideoId={VideoId}, Path={Path}, Size={Size}, Previous={Previous}",
            videoId, full, size, previous ?? "(none)");
        return new VideoFileChange(video, null);
    }

    /// <summary>Clears the error and warnings kept on the video. Returns whether it was found.</summary>
    public async Task<bool> ClearErrorsAndWarningsAsync(int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = await context.Videos.Where(v => v.Id == videoId)
            .ExecuteUpdateAsync(u => u.SetProperty(v => v.ErrorMessage, (string?)null).SetProperty(v => v.WarningMessage, (string?)null));
        _logger.LogInformation("Errors and warnings cleared: VideoId={VideoId}, Found={Found}", videoId, changed > 0);
        return changed > 0;
    }
}
