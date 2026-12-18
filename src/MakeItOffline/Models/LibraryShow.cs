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
    /// <summary>"Recent" is what was downloaded in the last this many days.</summary>
    public const int RecentDays = 7;

    /// <summary>
    /// The filter with the Show parts set for <paramref name="show"/> and every other Show part cleared.
    /// Channel, playlist, library folder and search are kept.
    /// </summary>
    public static LibraryFilter Apply(LibraryFilter filter, LibraryShow show, DateTime utcNow)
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
            DownloadedSince = null,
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
            LibraryShow.Recent => cleared with { DownloadedSince = RecentSince(utcNow) },
            LibraryShow.Unsorted => cleared with { UnsortedOnly = true },
            LibraryShow.Missing => cleared with { MissingOnly = true },
            LibraryShow.VideoClips => cleared with { ClipsOnly = true },
            LibraryShow.Temporary => cleared with { TemporaryOnly = true },
            _ => cleared
        };
    }

    /// <summary>The start of the "Recent" view.</summary>
    public static DateTime RecentSince(DateTime utcNow) => utcNow.AddDays(-RecentDays);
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
