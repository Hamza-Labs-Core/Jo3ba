using System;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// The rules for new, watch later and bookmark marks, in one place for downloads, the player, the Library and imports.
/// </summary>
public static class VideoMarks
{
    /// <summary>A finished download is new until playback progress is saved or it is marked watched.</summary>
    public static void MarkNew(Video video, DateTime utcNow)
    {
        video.IsNew = true;
        video.NewSince = utcNow;
    }

    /// <summary>Sets or clears "new"; returns whether anything changed.</summary>
    public static bool SetNew(Video video, bool isNew, DateTime utcNow)
    {
        if (video.IsNew == isNew)
            return false;

        video.IsNew = isNew;
        video.NewSince = isNew ? utcNow : null;
        return true;
    }

    /// <summary>
    /// Marks a video as not downloaded, so that it is offered for download. The path of its file is kept, to link the file
    /// again when it is there. As in Tartube, a video that is not downloaded is not archived, new or missing; everything
    /// else about it stays.
    /// </summary>
    public static void SetNotDownloaded(Video video, DateTime utcNow)
    {
        video.Status = DownloadStatus.Queued;
        video.DownloadedAt = null;
        var file = video.FileRemovedAt == null ? video.FilePath : null;
        video.FilePath = null;
        video.UnlinkedFilePath = file;
        video.MarkedNotDownloadedAt = utcNow;
        video.FileRemovedAt = null;
        ClearFileMarks(video, utcNow);
    }

    /// <summary>
    /// The file is gone, but the user did not ask for the video again: as after "Delete video file only", it shows as not
    /// downloaded, no check or automatic download takes it up (<see cref="Video.FileRemovedAt"/>), and Download again gets
    /// it back. The path stays known, so that the file is linked again when it comes back.
    /// </summary>
    public static void SetFileGone(Video video, DateTime utcNow)
    {
        var file = video.FilePath;
        video.FileRemovedAt = utcNow;
        video.FilePath = null;
        video.UnlinkedFilePath = file;
        ClearFileMarks(video, utcNow);
    }

    private static void ClearFileMarks(Video video, DateTime utcNow)
    {
        video.IsArchived = false;
        video.ArchivedAt = null;
        SetNew(video, false, utcNow);
        video.IsMissing = false;
        video.MissingDetectedAt = null;
        video.MissingReason = null;
    }

    /// <summary>Puts the video in the watch-later list or takes it out; returns whether anything changed.</summary>
    public static bool SetWatchLater(Video video, bool watchLater, DateTime utcNow)
    {
        if (video.IsWatchLater == watchLater)
            return false;

        video.IsWatchLater = watchLater;
        video.WatchLaterSince = watchLater ? utcNow : null;
        return true;
    }

    /// <summary>Bookmarks the video or removes the bookmark; returns whether anything changed.</summary>
    public static bool SetBookmarked(Video video, bool bookmarked, DateTime utcNow)
    {
        if (video.IsBookmarked == bookmarked)
            return false;

        video.IsBookmarked = bookmarked;
        video.BookmarkedAt = bookmarked ? utcNow : null;
        return true;
    }

    /// <summary>
    /// Watching a video ends "new" and takes it out of watch later; a bookmark stays. Returns whether anything changed.
    /// </summary>
    public static bool Watched(Video video, DateTime utcNow)
    {
        var changed = SetNew(video, false, utcNow);
        return SetWatchLater(video, false, utcNow) || changed;
    }
}
