using System;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// What the Library's "Show" list and its system views (the Library section of the sidebar) choose. One choice at a time.
/// </summary>
public enum LibraryShow
{
    All,
    Favorites,
    Archived,
    Downloaded,
    NotDownloaded,
    Livestreams,
    Complete,
    Downloading,
    Failed,
    Queued,
    Unwatched,
    Watched,
    ContinueWatching,
    New,
    WatchLater,
    Bookmarks,
    Recent,
    Unsorted,
    Missing,
    VideoClips,
    Temporary
}

/// <summary>
/// Turns a <see cref="LibraryShow"/> choice into the parts of a <see cref="LibraryFilter"/>.
/// </summary>
public static class LibraryShowFilter
{
    /// <summary>"Recent" is what was downloaded or found by a check in the last this many days, unless Settings says otherwise.</summary>
    public const int DefaultRecentDays = 7;

    /// <summary>The most days the Recent view can cover.</summary>
    public const int MaxRecentDays = 365;

    /// <summary>
    /// The filter with the Show parts set for <paramref name="show"/> and every other Show part cleared.
    /// Channel, playlist, library folder and search are kept.
    /// </summary>
    /// <param name="recentSince">The start of the Recent view (<see cref="RecentSince"/>); the default 7 days when null.</param>
    public static LibraryFilter Apply(LibraryFilter filter, LibraryShow show, DateTime utcNow, DateTime? recentSince = null)
    {
        var cleared = filter with
        {
            FavoritesOnly = false,
            LivestreamsOnly = false,
            ArchivedOnly = false,
            Downloaded = null,
            Status = null,
            WatchState = WatchStateFilter.Any,
            NewOnly = false,
            WatchLaterOnly = false,
            BookmarksOnly = false,
            RecentSince = null,
            UnsortedOnly = false,
            MissingOnly = false,
            ClipsOnly = false,
            TemporaryOnly = false
        };

        return show switch
        {
            LibraryShow.Favorites => cleared with { FavoritesOnly = true },
            LibraryShow.Archived => cleared with { ArchivedOnly = true },
            LibraryShow.Downloaded => cleared with { Downloaded = true },
            LibraryShow.NotDownloaded => cleared with { Downloaded = false },
            LibraryShow.Livestreams => cleared with { LivestreamsOnly = true },
            LibraryShow.Complete => cleared with { Status = Data.DownloadStatus.Complete },
            LibraryShow.Downloading => cleared with { Status = Data.DownloadStatus.Downloading },
            LibraryShow.Failed => cleared with { Status = Data.DownloadStatus.Failed },
            LibraryShow.Queued => cleared with { Status = Data.DownloadStatus.Queued },
            LibraryShow.Unwatched => cleared with { WatchState = WatchStateFilter.Unwatched },
            LibraryShow.Watched => cleared with { WatchState = WatchStateFilter.Watched },
            LibraryShow.ContinueWatching => cleared with { WatchState = WatchStateFilter.ContinueWatching },
            LibraryShow.New => cleared with { NewOnly = true },
            LibraryShow.WatchLater => cleared with { WatchLaterOnly = true },
            LibraryShow.Bookmarks => cleared with { BookmarksOnly = true },
            LibraryShow.Recent => cleared with { RecentSince = recentSince ?? RecentSince(utcNow) },
            LibraryShow.Unsorted => cleared with { UnsortedOnly = true },
            LibraryShow.Missing => cleared with { MissingOnly = true },
            LibraryShow.VideoClips => cleared with { ClipsOnly = true },
            LibraryShow.Temporary => cleared with { TemporaryOnly = true },
            _ => cleared
        };
    }

    /// <summary>
    /// The start of the "Recent" view: <paramref name="days"/> days ago, or, when <paramref name="days"/> is 0, the start
    /// of the latest check or download session (Tartube empties its Recent folder when such an operation starts). Before any
    /// session, nothing is recent.
    /// </summary>
    public static DateTime RecentSince(DateTime utcNow, int days = DefaultRecentDays, DateTime? sessionStartUtc = null)
    {
        if (days > 0)
            return utcNow.AddDays(-Math.Min(days, MaxRecentDays));

        return sessionStartUtc is { } start && start <= utcNow ? start : utcNow;
    }

    /// <summary>The Recent view's tip for the days chosen in Settings.</summary>
    public static string RecentTip(int days) => days > 0
        ? Services.Loc.F("SystemViewItem.DownloadedInTheLastDays", Math.Min(days, MaxRecentDays))
        : Services.Loc.T("SystemViewItem.DownloadedSinceSession");
}

/// <summary>
/// How many videos each system view of the Library sidebar shows, counted in one query.
/// </summary>
public sealed record SystemViewCounts(
    int All,
    int New,
    int ContinueWatching,
    int WatchLater,
    int Bookmarks,
    int Favorites,
    int Unwatched,
    int Recent,
    int Unsorted,
    int Missing = 0,
    int NotDownloaded = 0,
    int Archived = 0,
    int Livestreams = 0,
    int VideoClips = 0,
    int Temporary = 0)
{
    public static SystemViewCounts Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>The count of one view; views without a count give null.</summary>
    public int? For(LibraryShow show) => show switch
    {
        LibraryShow.All => All,
        LibraryShow.NotDownloaded => NotDownloaded,
        LibraryShow.New => New,
        LibraryShow.ContinueWatching => ContinueWatching,
        LibraryShow.WatchLater => WatchLater,
        LibraryShow.Bookmarks => Bookmarks,
        LibraryShow.Favorites => Favorites,
        LibraryShow.Unwatched => Unwatched,
        LibraryShow.Recent => Recent,
        LibraryShow.Unsorted => Unsorted,
        LibraryShow.Missing => Missing,
        LibraryShow.Archived => Archived,
        LibraryShow.Livestreams => Livestreams,
        LibraryShow.VideoClips => VideoClips,
        LibraryShow.Temporary => Temporary,
        _ => null
    };
}
