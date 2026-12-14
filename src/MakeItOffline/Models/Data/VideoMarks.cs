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
