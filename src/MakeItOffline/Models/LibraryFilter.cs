using System;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Which videos to show by what the player remembers of them.
/// </summary>
public enum WatchStateFilter
{
    /// <summary>Watched or not.</summary>
    Any,

    /// <summary>Not marked watched, including videos never played.</summary>
    Unwatched,

    /// <summary>Marked watched, by the player at 90 % or by hand.</summary>
    Watched,

    /// <summary>Started but not finished, the most recently played first.</summary>
    ContinueWatching
}

/// <summary>
/// Everything the Library is filtered by. All parts combine; an unset part does not filter.
/// </summary>
public sealed record LibraryFilter
{
    /// <summary>Only the videos of this channel.</summary>
    public int? ChannelId { get; init; }

    /// <summary>Only the videos of this playlist, in the playlist's order.</summary>
    public int? PlaylistId { get; init; }

    /// <summary>Only favourite videos.</summary>
    public bool FavoritesOnly { get; init; }

    /// <summary>Only archived videos: kept, never auto-deleted.</summary>
    public bool ArchivedOnly { get; init; }

    /// <summary>True requires a local path. False excludes both linked files and videos marked complete.</summary>
    public bool? Downloaded { get; init; }

    /// <summary>Only upcoming and live streams.</summary>
    public bool LivestreamsOnly { get; init; }

    /// <summary>Only videos with this download status.</summary>
    public Data.DownloadStatus? Status { get; init; }

    /// <summary>Text found in the title, description or uploader, or in the parts chosen in <see cref="SearchIn"/>.</summary>
    public string? SearchText { get; init; }

    /// <summary>Where words of <see cref="SearchText"/> typed without a field name are looked for (SE4).</summary>
    public Services.Search.SearchFields SearchIn { get; init; } = Services.Search.SearchFields.Default;

    /// <summary>
    /// Only the videos in this library folder. Library folders group videos inside the app; they are not folders on disk.
    /// </summary>
    public int? LibraryFolderId { get; init; }

    /// <summary>With <see cref="LibraryFolderId"/>: also the videos of its subfolders.</summary>
    public bool IncludeSubfolders { get; init; } = true;

    /// <summary>
    /// With <see cref="LibraryFolderId"/>: only the videos put in that folder itself, not those of its channels, playlists
    /// and subfolders (Tartube's Just folder videos).
    /// </summary>
    public bool OnlyFolderVideos { get; init; }

    /// <summary>Only videos with this tag.</summary>
    public int? TagId { get; init; }

    /// <summary>Only videos in this collection.</summary>
    public int? CollectionId { get; init; }

    /// <summary>Watched, unwatched or started videos.</summary>
    public WatchStateFilter WatchState { get; init; }

    /// <summary>Only new videos: downloaded and not watched since.</summary>
    public bool NewOnly { get; init; }

    /// <summary>Only videos in the watch-later list, the oldest added first.</summary>
    public bool WatchLaterOnly { get; init; }

    /// <summary>Only bookmarked videos.</summary>
    public bool BookmarksOnly { get; init; }

    /// <summary>Only videos downloaded, or found by a check, at or after this time (UTC): the Recent view.</summary>
    public DateTime? RecentSince { get; init; }

    /// <summary>Only videos with no channel and no library folder.</summary>
    public bool UnsortedOnly { get; init; }

    /// <summary>Only videos marked missing (removed online or local file missing on disk).</summary>
    public bool MissingOnly { get; init; }

    /// <summary>Only clips cut from other videos (the Video clips view, Tartube's Video Clips folder).</summary>
    public bool ClipsOnly { get; init; }
    /// <summary>Only videos in the Temporary folder, emptied when the app closes.</summary>
    public bool TemporaryOnly { get; init; }

    /// <summary>Advanced filter: part of the uploader's name.</summary>
    public string? Uploader { get; init; }

    /// <summary>Advanced filter: at least this long.</summary>
    public int? MinDurationSeconds { get; init; }

    /// <summary>Advanced filter: at most this long.</summary>
    public int? MaxDurationSeconds { get; init; }

    /// <summary>Advanced filter: a file at least this large.</summary>
    public long? MinFileSizeBytes { get; init; }

    /// <summary>Advanced filter: a file at most this large.</summary>
    public long? MaxFileSizeBytes { get; init; }

    /// <summary>Advanced filter: downloaded on this day or later.</summary>
    public DateTime? DownloadedAfter { get; init; }

    /// <summary>Advanced filter: downloaded on this day or earlier.</summary>
    public DateTime? DownloadedBefore { get; init; }

    /// <summary>Advanced filter: uploaded on this day or later.</summary>
    public DateTime? UploadedAfter { get; init; }

    /// <summary>Advanced filter: uploaded on this day or earlier.</summary>
    public DateTime? UploadedBefore { get; init; }

    /// <summary>Advanced filter: part of the quality, such as 1080p.</summary>
    public string? Quality { get; init; }

    /// <summary>Advanced filter: part of the format, such as mp4.</summary>
    public string? Format { get; init; }

    /// <summary>
    /// Advanced filter: true for downloaded videos, also those marked as downloaded without a file; false for the rest. Every
    /// video is in one of the two, and it combines with every view, which <see cref="Downloaded"/> is one of.
    /// </summary>
    public bool? IsDownloaded { get; init; }

    /// <summary>Whether any advanced filter is set.</summary>
    public bool HasAdvancedFilters => IsDownloaded != null || !string.IsNullOrWhiteSpace(Uploader) || MinDurationSeconds != null || MaxDurationSeconds != null
                                      || MinFileSizeBytes != null || MaxFileSizeBytes != null || DownloadedAfter != null
                                      || DownloadedBefore != null || UploadedAfter != null || UploadedBefore != null
                                      || !string.IsNullOrWhiteSpace(Quality) || !string.IsNullOrWhiteSpace(Format);

    /// <summary>Whether nothing is filtered.</summary>
    public bool IsEmpty => ChannelId == null && PlaylistId == null && !FavoritesOnly && !LivestreamsOnly && !ArchivedOnly && Downloaded == null && Status == null
                           && string.IsNullOrWhiteSpace(SearchText) && LibraryFolderId == null && TagId == null
                           && CollectionId == null && WatchState == WatchStateFilter.Any
                           && !NewOnly && !WatchLaterOnly && !BookmarksOnly && RecentSince == null && !UnsortedOnly && !MissingOnly && !ClipsOnly && !TemporaryOnly
                           && !HasAdvancedFilters;
}
