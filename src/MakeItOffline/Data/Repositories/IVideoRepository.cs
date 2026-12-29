using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AppSettings = MakeItOffline.Avalonia.Models.AppSettings;
using LibraryFilter = MakeItOffline.Avalonia.Models.LibraryFilter;
using WatchStateFilter = MakeItOffline.Avalonia.Models.WatchStateFilter;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Sort options for video queries
/// </summary>
/// <remarks>Saved in the settings: add new ones at the end.</remarks>
public enum VideoSortBy
{
    DateDownloaded,
    DateCreated,
    Title,
    FileSize,
    Duration,
    Uploader,
    HasThumbnail,

    /// <summary>Best search matches first; without a search, the same as <see cref="DateDownloaded"/>.</summary>
    Relevance,

    /// <summary>
    /// When the site published the video (newest first when descending), or about when, from a check's list. Videos
    /// without any date come last in both directions.
    /// </summary>
    UploadDate,

    /// <summary>
    /// The order the videos were added to the database (Tartube's "database order"): by ID alone, and the reverse.
    /// </summary>
    DatabaseOrder,

    /// <summary>The playlist's own order, or the reverse when descending; outside a playlist the same as <see cref="DateDownloaded"/>.</summary>
    PlaylistOrder
}

/// <summary>
/// The download profile of a playlist that holds a video, and that playlist's name for the log.
/// </summary>
public sealed record PlaylistProfile(string PlaylistName, DownloadProfile Profile);

/// <summary>What the downloads of a whole channel or playlist use.</summary>
public sealed record SourceDownloadDefaults(string Name, string Url, string? DownloadFolder, Models.FileNameRules? FileNames,
    DownloadProfile? Profile, string? Route);

/// <summary>Library defaults for a queued download. Explicit queue choices take precedence.</summary>
public sealed record LibraryDownloadDefaults(string? Source, string? Route, string? ProfileName, DownloadProfile? FolderProfile)
{
    /// <summary>
    /// The channel or playlist the video is downloaded with, e.g. "channel:5": the one its profile comes from, else its
    /// channel, else its first playlist. Null for a video of neither.
    /// </summary>
    public string? SourceKey { get; init; }

    /// <summary>The library folder whose "Always simulate" is on; only from <see cref="IVideoRepository.GetFolderDefaultsAsync"/>.</summary>
    public string? SimulatingFolder { get; init; }
}

/// <summary>A channel or playlist with those of the asked addresses that are its videos.</summary>
public sealed record VideoSource(bool IsChannel, int Id, string Name, IReadOnlySet<string> Urls);

/// <summary>The channel or playlist of a download that gets no library row, with its download profile and defaults.</summary>
public sealed record UnlistedSourceDetails(Channel? Channel, Playlist? Playlist, LibraryDownloadDefaults Defaults);

/// <summary>
/// Repository interface for Video entity operations
/// </summary>
public interface IVideoRepository
{
    Task<IReadOnlyDictionary<int, int>> GetPendingCountsAsync(bool playlists);
    Task<(int Pending, int Today, int ThisWeek)> GetSubscriptionVideoStatsAsync(DateTime today);
    Task<IReadOnlyList<Models.PendingDownload>> GetPendingDownloadsAsync(int? channelId, int? playlistId);

    /// <summary>
    /// The videos not downloaded yet that are in one of these library folders by themselves, or, without folders, those
    /// of no channel and no playlist. Videos of a channel with "Don't download" on are left out.
    /// </summary>
    Task<IReadOnlyList<Models.PendingDownload>> GetPendingOfFoldersAsync(IReadOnlyCollection<int>? folderIds);

    /// <summary>
    /// The same for a custom download (null for none, <paramref name="set"/> with filters as in
    /// <see cref="GetPendingDownloadsAsync(int?, int?, Models.CustomDownload, DateTime)"/>) or for a schedule.
    /// </summary>
    /// <param name="automatic">
    /// Nobody asked for it now, so leave out videos the user cancelled, those that are gone from their site, and those
    /// whose download failed less than a day ago.
    /// </param>
    Task<IReadOnlyList<Models.PendingDownload>> GetPendingOfFoldersAsync(IReadOnlyCollection<int>? folderIds, Models.CustomDownload? set, bool automatic, DateTime utcNow);

    /// <summary>
    /// The pending videos for a custom download with filters: says which of them it left out before, and has the live
    /// streams it left out that are due for another look.
    /// </summary>
    Task<IReadOnlyList<Models.PendingDownload>> GetPendingDownloadsAsync(int? channelId, int? playlistId, Models.CustomDownload set, DateTime utcNow);

    /// <summary>Remembers that a custom download, with its filters as they are, left a video out.</summary>
    /// <param name="lookAgain">Whether the reason can pass, so that a run a day later looks again.</param>
    Task SaveLeftOutAsync(int videoId, Models.CustomDownload set, bool lookAgain, DateTime utcNow);

    /// <summary>The same for a video without a library row.</summary>
    Task SaveUnlistedLeftOutAsync(string url, Models.CustomDownload set, bool lookAgain, DateTime utcNow);

    /// <summary>The addresses of the videos without a library row that the custom download left out and need no other look.</summary>
    Task<IReadOnlySet<string>> GetUnlistedLeftOutAsync(Models.CustomDownload set, DateTime utcNow);

    /// <summary>The streams of a subscribed channel or playlist that are live now and not downloaded, with their channel.</summary>
    Task<IReadOnlyList<Video>> GetLiveNowAsync(int? channelId, int? playlistId);
    Task<Video?> GetByIdAsync(int id);
    /// <summary>
    /// Get video by ID with change tracking enabled for editing navigation collections.
    /// </summary>
    Task<Video?> GetByIdForEditAsync(int id);
    Task<Video?> GetByUrlAsync(string url);

    /// <summary>
    /// Whether another video has its file in <paramref name="folder"/> under <paramref name="name"/> (without extension),
    /// as a video or audio file of any kind.
    /// </summary>
    Task<bool> IsFileNameOfAnotherVideoAsync(string folder, string name, int videoId);

    /// <summary>
    /// Compares the downloaded videos of a channel or playlist with its whole list on the site: those marked
    /// <see cref="Services.MissingVideoDetector.RemovedFromListReason"/> that are listed again lose the mark, and with
    /// <paramref name="markRemoved"/> those no longer listed get it.
    /// </summary>
    /// <param name="listedKeys">The <see cref="Services.SubscriptionEntries.KeyOf"/> of each video in the list, without deleted and private placeholders.</param>
    /// <param name="uploadedSince">Only mark videos uploaded at this time or later; null marks videos of any age.</param>
    Task<(int Removed, int Back)> CompareWithListAsync(
        int? channelId, int? playlistId, IReadOnlySet<string> listedKeys, bool markRemoved, DateTime? uploadedSince);

    /// <summary>Finds the library copy for a flat listing and records newly unavailable entries.</summary>
    /// <param name="url">The video's address; null for a YouTube video.</param>
    Task<Video?> CheckSubscriptionEntryAsync(string videoId, bool placeholder, SubscriptionFileCheck? check = null, string? url = null);

    /// <summary>
    /// Download folder of a playlist containing the video, if any playlist has one (alphabetical by name when several do).
    /// </summary>
    Task<string?> GetPlaylistDownloadFolderAsync(int videoId);

    /// <summary>
    /// The profile of the first playlist (alphabetical by name) that holds the video and has a profile, or null.
    /// </summary>
    Task<PlaylistProfile?> GetPlaylistProfileAsync(int videoId);

    /// <summary>
    /// The playlist of the library that holds the video, for its file name: the first (alphabetical by name) with
    /// its own file-name rules, else the first. Its index counts from 1 in the playlist's order. Null when none holds it.
    /// </summary>
    Task<Services.PlaylistPlace?> GetPlaylistPlaceAsync(int videoId);

    /// <summary>
    /// A channel's download folder. A channel without one is given the folder holding most of its downloaded
    /// videos (outside the app's own download folder), else a folder named after it in the folder where the
    /// other channels' folders are (or <paramref name="fallbackLibraryFolder"/> when no channel has a folder);
    /// the folder found is saved. Null when there is nothing to go by.
    /// </summary>
    Task<string?> GetChannelFolderAsync(int channelId, string? appDownloadFolder, string? fallbackLibraryFolder = null);

    /// <summary>
    /// The channel and playlists the video at this URL belongs to, as shown in the downloads list
    /// (for example "Channel: Speaker · Playlist: Lectures"), or null when it belongs to none or is not in the library.
    /// </summary>
    Task<string?> GetSourceAsync(string url);

    /// <summary>
    /// The channels, then the playlists, that the videos with these addresses belong to, and those named by
    /// <paramref name="unlisted"/>, each group by name.
    /// </summary>
    Task<IReadOnlyList<VideoSource>> GetSourcesOfUrlsAsync(IReadOnlyCollection<string> urls, IReadOnlyCollection<Models.UnlistedSource> unlisted);
    Task<LibraryDownloadDefaults?> GetDownloadDefaultsAsync(string url);

    /// <summary>What a video about to be put in a library folder is downloaded with; null when the folder is gone.</summary>
    Task<LibraryDownloadDefaults?> GetFolderDefaultsAsync(int folderId);

    /// <summary>
    /// What the downloads of a whole channel or playlist use: its address, folder, file names, and its profile and route or
    /// those of its library folder. Null when it is not in the library.
    /// </summary>
    Task<SourceDownloadDefaults?> GetSourceDefaultsAsync(bool isChannel, int id) => Task.FromResult<SourceDownloadDefaults?>(null);

    /// <summary>The channel or playlist an unlisted download comes from, as it is now; null when it was removed.</summary>
    Task<UnlistedSourceDetails?> GetUnlistedSourceAsync(Models.UnlistedSource source);

    /// <summary>The addresses already downloaded from a channel or playlist that adds no videos to the library.</summary>
    Task<IReadOnlySet<string>> GetUnlistedDownloadsAsync(int? channelId, int? playlistId);

    /// <summary>Remembers a finished download that got no library row, so the next check leaves it out.</summary>
    Task AddUnlistedDownloadAsync(string url, Models.UnlistedSource source);

    /// <summary>Remembers videos the user removed with their files, so that checks do not add them again.</summary>
    Task RememberDeletedAsync(IEnumerable<string> urls);

    /// <summary>The keys (<see cref="Services.SubscriptionEntries.KeyOf"/>) of the videos remembered so.</summary>
    Task<IReadOnlySet<string>> GetDeletedKeysAsync();

    /// <summary>Lets checks add all of them again. Returns how many there were.</summary>
    Task<int> ForgetDeletedAsync();

    /// <summary>
    /// Whether "Always simulate" is on for the video at this URL: its own switch, or that of its channel, one of its
    /// playlists, or a library folder above any of them. Null when a download of it downloads.
    /// </summary>
    Task<Services.SimulatedDownload?> FindAlwaysSimulateAsync(string url);

    /// <summary>
    /// Library videos whose address contains this video ID (at most 50), each with its channel and playlists as
    /// the downloads list shows them, for the "already in your library" warning.
    /// </summary>
    Task<IReadOnlyList<LibraryMatch>> FindByVideoIdAsync(string videoId);
    /// <summary>
    /// Check if a video with the given video ID is downloaded (status = Complete).
    /// Searches for URLs containing the video ID.
    /// </summary>
    Task<bool> IsDownloadedByVideoIdAsync(string videoId);
    Task<IEnumerable<Video>> GetAllAsync();
    Task<IEnumerable<Video>> GetByStatusAsync(DownloadStatus status);
    Task<IEnumerable<Video>> GetByChannelIdAsync(int channelId);
    Task<Video> AddAsync(Video video);

    Task<int> AddBatchAsync(IEnumerable<Video> videos);
    Task<int> UpdateBatchAsync(IEnumerable<Video> videos);
    Task<HashSet<string>> GetExistingUrlsAsync();

    /// <summary>The address of every video, as it is stored.</summary>
    Task<string[]> GetUrlsAsync();
    Task<Video> UpdateAsync(Video video);
    Task DeleteAsync(int id);
    Task<bool> ExistsAsync(string url);

    /// <summary>
    /// Whether this library folder, or a folder it is in, is a favourite; false for null. New videos found in a
    /// channel or playlist in such a folder are marked favourite.
    /// </summary>
    Task<bool> IsInFavoriteFolderAsync(int? folderId);

    // Pagination and search methods for library browser
    Task<IEnumerable<Video>> GetPagedAsync(
        int skip,
        int take,
        VideoSortBy sortBy = VideoSortBy.DateDownloaded,
        bool descending = true,
        DownloadStatus? statusFilter = null);

    Task<IEnumerable<Video>> SearchPagedAsync(
        string searchQuery,
        int skip,
        int take,
        VideoSortBy sortBy = VideoSortBy.DateDownloaded,
        bool descending = true,
        DownloadStatus? statusFilter = null);

    /// <summary>
    /// One page of the videos that match <paramref name="filter"/>, with their channel, tags and watch state.
    /// A playlist keeps its own order unless the sort is <see cref="VideoSortBy.UploadDate"/> or
    /// <see cref="VideoSortBy.DatabaseOrder"/>, and "continue watching" shows the most recently played first;
    /// otherwise <paramref name="sortBy"/> orders them.
    /// </summary>
    Task<IReadOnlyList<Video>> GetPageAsync(LibraryFilter filter, VideoSortBy sortBy, bool descending, int skip, int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the regex of this search ran out of time when its videos were last read, so that some may be missing (SE3).
    /// </summary>
    bool WasSearchStopped(string? searchText) => false;

    /// <summary>How many videos match <paramref name="filter"/>.</summary>
    Task<int> CountAsync(LibraryFilter filter);

    /// <summary>How many videos each system view of the Library sidebar shows, in one query.</summary>
    /// <param name="recentSince">The start of the Recent view, from its days in Settings; 7 days when null.</param>
    Task<Models.SystemViewCounts> GetSystemViewCountsAsync(Models.LibraryFilter? scope = null, DateTime? recentSince = null);

    /// <summary>How many new videos each channel has, for channels with at least one.</summary>
    Task<IReadOnlyDictionary<int, int>> GetNewCountsByChannelAsync();

    Task<int> GetTotalCountAsync(DownloadStatus? statusFilter = null);
    Task<int> GetSearchCountAsync(string searchQuery, DownloadStatus? statusFilter = null);

    // Tag-related methods for video-tag relationships
    Task<IEnumerable<Video>> GetByIdsAsync(IEnumerable<int> ids);
    Task UpdateTagsAsync(int videoId, IEnumerable<int> tagIds);

    // Favorites methods
    Task<IEnumerable<Video>> GetFavoritesAsync(int skip, int take);
    Task<int> GetFavoritesCountAsync();
    Task ToggleFavoriteAsync(int videoId);

    // Livestreams

    /// <summary>Saves what a stream does when it starts and ends. False when it is no longer upcoming, live or being processed.</summary>
    Task<bool> SetLivestreamActionsAsync(int videoId, LivestreamActions actions);

    /// <summary>Turns off every alert, recording and download of the streams watched now. Returns how many streams.</summary>
    Task<int> CancelLivestreamActionsAsync();

    /// <summary>
    /// "Not a livestream" (<paramref name="isStream"/> false): the video is an ordinary one, whatever the site says.
    /// True takes that back: it is watched again, and the next look finds what it is. False when the video is gone.
    /// </summary>
    Task<bool> CorrectLiveStatusAsync(int videoId, bool isStream);

    /// <summary>
    /// Saves what a check or the livestream watcher saw of a video's stream. Only the live columns are written, so a
    /// check and the watcher updating the same video at once do not undo each other's other changes (the last
    /// status wins). An upcoming stream without a start time keeps the one it had.
    /// </summary>
    /// <returns>Whether the status changed, and the stream's own choices read at update time.</returns>
    Task<(bool Changed, LivestreamActions Actions)> UpdateLiveStatusAsync(int videoId, VideoLiveStatus status, DateTime? startsAt);

    /// <summary>
    /// Stores the upload date of a video that has none yet (a check or an info file found it). Returns false when the
    /// video already has one or is gone; a stored date is never replaced here.
    /// </summary>
    Task<bool> SetUploadDateIfMissingAsync(int videoId, DateTime uploadDate);

    /// <summary>
    /// Stores the picture address and picture file of videos that have none yet. Each is filled on its own (null
    /// leaves it alone) and a stored one is never replaced. Returns how many values were filled.
    /// </summary>
    Task<int> SetThumbnailsIfMissingAsync(IReadOnlyCollection<(int VideoId, string? Url, string? FilePath)> thumbnails);

    /// <summary>Keeps automatic downloads away from these older videos; they can still be downloaded by hand.</summary>
    Task HoldOlderVideosAsync(IReadOnlyCollection<int> videoIds);

    /// <summary>
    /// Stores the order in which a site lists a channel's videos: one list for each address, newest first. Returns how
    /// many videos changed.
    /// </summary>
    Task<int> SaveListOrderAsync(IReadOnlyList<IReadOnlyList<Services.ListedVideo>> lists);

    /// <summary>Stores the date a list gave for videos that have no date at all. Returns how many videos changed.</summary>
    Task<int> SetListedDatesIfMissingAsync(IReadOnlyCollection<Services.ListedVideo> videos);

    /// <summary>Saves what became of recording a video's stream.</summary>
    Task SetLiveRecordingAsync(int videoId, LiveRecordingState state);

    /// <summary>
    /// The upcoming, live and still-processing streams to watch, the nearest start first, with their channel.
    /// </summary>
    Task<IReadOnlyList<Video>> GetWatchedLivestreamsAsync(int limit);

    /// <summary>One video as the watcher sees it, whatever its live status; null when it must not be checked.</summary>
    Task<Video?> GetLivestreamAsync(int videoId);

    // Metadata refresh

    /// <summary>
    /// Writes refreshed metadata into a video: only the metadata columns and its companion files. The file, its
    /// status and its folder are left as they are.
    /// </summary>
    /// <returns>The updated video, or null when it is no longer in the library.</returns>
    /// <summary>Stores the other title the site has for a video (<see cref="Video.OtherTitle"/>); null removes it.</summary>
    Task SetOtherTitleAsync(int videoId, string? title);

    Task<Video?> UpdateMetadataAsync(int videoId, VideoMetadataUpdate update);

    /// <summary>
    /// Gives the downloaded files of a video, named after its ID, the name the file-name format gives them now, and
    /// follows them in the library in the same step. Returns what was done, or null when they need no other name now.
    /// </summary>
    Task<NamedAfterIdResult?> RenameFilesNamedAfterIdAsync(Video video, AppSettings settings, SubscriptionFileCheck files, CancellationToken cancellationToken = default);

    /// <summary>
    /// Archives (keeps) or unarchives videos: sets or clears <see cref="Video.IsArchived"/> and its date. Archived
    /// videos are never auto-deleted or moved. Files do not move. Returns how many changed.
    /// </summary>
    Task<int> SetArchivedAsync(IReadOnlyCollection<int> videoIds, bool archived);

    /// <summary>Whether the database keeps a comment thread of the video.</summary>
    Task<bool> HasCommentsAsync(int videoId);

    /// <summary>Whether the video's comments were read, also when it had none: then a check does not ask for them again.</summary>
    Task<bool> AreCommentsReadAsync(int videoId);

    /// <summary>The comment thread the database keeps of the video, or null.</summary>
    Task<IReadOnlyList<VideoComment>?> GetCommentsAsync(int videoId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Keeps the video's comments in the database, in place of its old ones, and for searching. An empty list keeps the
    /// old ones, and remembers that they were read (<see cref="Video.CommentsReadAt"/>). Returns whether they were kept.
    /// </summary>
    Task<bool> SaveCommentsAsync(int videoId, IReadOnlyList<VideoComment> comments, CancellationToken cancellationToken = default);
}

/// <summary>
/// Refreshed metadata of a video. Null fields keep what is stored. <see cref="CompanionFiles"/> replace the recorded
/// thumbnail and info file.
/// </summary>
public sealed record VideoMetadataUpdate
{
    public string? Title { get; init; }
    public string? Description { get; init; }
    public string? Uploader { get; init; }
    public DateTime? UploadDate { get; init; }
    public TimeSpan? Duration { get; init; }
    public long? ViewCount { get; init; }
    public long? LikeCount { get; init; }
    public int? AgeLimit { get; init; }
    public string? Format { get; init; }
    public string? Quality { get; init; }
    public long? ExpectedFileSizeBytes { get; init; }
    public long? FileSizeBytes { get; init; }
    public string? ThumbnailUrl { get; init; }
    public string? ThumbnailFilePath { get; init; }
    public IReadOnlyList<string> CompanionFiles { get; init; } = [];

    /// <summary>A note on the video (e.g. "No longer available on the site"); an empty text clears it.</summary>
    public string? Note { get; init; }
}

/// <summary>A library video found by its video ID or address.</summary>
public sealed record LibraryMatch(int Id, string Title, string Url, string? FilePath, string? Source, DownloadStatus Status);
