using System;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// "Download temporarily" of a video the library lists but has not downloaded. Tartube puts a second entry into its
/// Temporary Videos folder and leaves the first; a video is in Jo3ba's library once, so its entry goes back to how it was
/// when the folder is emptied.
/// </summary>
public sealed partial class TemporaryVideos
{
    /// <summary>What stays of this video when it is downloaded temporarily now.</summary>
    internal static TemporaryEntry EntryOf(Video video) =>
        video.FileRemovedAt != null ? TemporaryEntry.FileRemoved
        : video.Status != DownloadStatus.Complete && string.IsNullOrEmpty(video.FilePath) ? TemporaryEntry.NotDownloaded
        : TemporaryEntry.None;

    private async Task RemoveRowAsync(int videoId)
    {
        if (_removeRow != null)
        {
            await _removeRow(videoId).ConfigureAwait(false);
            return;
        }

        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        if (await context.Videos.FindAsync(videoId).ConfigureAwait(false) is { } video)
        {
            context.Videos.Remove(video);
            await context.SaveChangesAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The video is listed as before its temporary download; what pointed into the emptied folder is cleared.</summary>
    private async Task RestoreEntryAsync(int videoId, string folder)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var video = await context.Videos.Include(v => v.SubtitleFiles).FirstOrDefaultAsync(v => v.Id == videoId).ConfigureAwait(false);
        if (video == null)
            return;

        var removed = video.TemporaryEntry == TemporaryEntry.FileRemoved;
        video.Status = removed ? DownloadStatus.Complete : DownloadStatus.Queued;
        video.FileRemovedAt = removed ? DateTime.UtcNow : null;
        if (!removed)
            video.DownloadedAt = null;
        video.IsTemporary = false;
        video.TemporaryEntry = TemporaryEntry.None;
        video.FilePath = null;
        video.FileSizeBytes = null;
        video.IsNew = false;
        video.NewSince = null;
        video.IsMissing = false;
        video.MissingDetectedAt = null;
        video.MissingReason = null;
        if (IsInside(video.PartialFilePath, folder))
            video.PartialFilePath = null;
        if (IsInside(video.ThumbnailFilePath, folder))
            video.ThumbnailFilePath = null;
        if (IsInside(video.InfoJsonPath, folder))
            video.InfoJsonPath = null;
        foreach (var subtitle in video.SubtitleFiles.Where(s => IsInside(s.FilePath, folder)).ToList())
            context.Remove(subtitle);
        await context.SaveChangesAsync().ConfigureAwait(false);
        _logger.LogInformation("VideoId={VideoId} ({Title}) is listed as not downloaded again after its temporary download", videoId, video.Title);
    }
}
