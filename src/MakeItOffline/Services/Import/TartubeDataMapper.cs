using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>How a Tartube container's download folder was resolved.</summary>
public enum TartubeDestinationKind
{
    None,
    FolderTree,
    ExternalDirectory,
    AlternativeContainer
}

/// <summary>Resolved download destination for a Tartube channel, playlist or folder.</summary>
public sealed record TartubeResolvedDestination(
    string? Folder,
    TartubeDestinationKind Kind,
    int? ResolvedMasterDbId = null,
    string? FallbackReason = null);

/// <summary>
/// Maps Tartube JSON models to Jo3ba database entities; files are found by <see cref="TartubeFileFinder"/>
/// </summary>
public class TartubeDataMapper
{
    private readonly ILogger<TartubeDataMapper>? _logger;

    public TartubeDataMapper(ILogger<TartubeDataMapper>? logger = null)
    {
        _logger = logger;
    }

    /// <summary>
    /// Map Tartube media object (channel type) to Jo3ba channel entity
    /// </summary>
    public Channel MapChannel(
        TartubeMediaObject source,
        string? tartubeDownloadsPath = null,
        IReadOnlyList<string>? parentFolders = null,
        TartubeFolderTree? tree = null)
    {
        var channel = new Channel
        {
            Url = source.Source ?? string.Empty,
            Name = source.Nickname ?? source.Name ?? "Unknown Channel",
            IsSubscribed = true, // All imported channels marked as subscribed by default
            // Tartube's "Disable checking and downloading" and "Just check, don't download"
            DontCheck = source.DownloadDisabled == true,
            DontDownload = source.DownloadDisabled == true || source.DlSimFlag == true,
            AlwaysSimulate = source.DlSimFlag == true,
            DontAddVideos = source.DontAddVideos,
            DownloadFolder = GetContainerFolder(source, tartubeDownloadsPath, parentFolders, tree),
            CreatedAt = DateTime.UtcNow
        };
        channel.FeedUrl = OwnFeed(source.Rss, LivestreamFeedReader.DefaultFeed(channel));

        return channel;
    }

    /// <summary>
    /// Map Tartube media object (playlist type) to Jo3ba playlist entity
    /// </summary>
    public Playlist MapPlaylist(
        TartubeMediaObject source,
        string? tartubeDownloadsPath = null,
        IReadOnlyList<string>? parentFolders = null,
        TartubeFolderTree? tree = null)
    {
        var playlist = new Playlist
        {
            Url = source.Source ?? string.Empty,
            Name = source.Nickname ?? source.Name ?? "Unknown Playlist",
            IsSubscribed = true, // All imported playlists marked as subscribed
            // Tartube's "Disable checking and downloading" and "Just check, don't download"
            DontCheck = source.DownloadDisabled == true,
            DontDownload = source.DownloadDisabled == true || source.DlSimFlag == true,
            AlwaysSimulate = source.DlSimFlag == true,
            DontAddVideos = source.DontAddVideos,
            DownloadFolder = GetContainerFolder(source, tartubeDownloadsPath, parentFolders, tree),
            CreatedAt = DateTime.UtcNow
        };
        playlist.FeedUrl = OwnFeed(source.Rss, LivestreamFeedReader.DefaultFeed(playlist));

        return playlist;
    }

    /// <summary>The feed set by hand in Tartube; null for the one Tartube made itself, which Jo3ba makes too.</summary>
    private static string? OwnFeed(string? rss, string? defaultFeed) =>
        LivestreamFeedReader.ToStore(rss, defaultFeed) is { } feed && SubscriptionUrls.IsWebAddress(feed) ? feed : null;

    /// <summary>
    /// Resolves the download folder Tartube uses for a channel, playlist or folder:
    /// 1. <c>external_dir</c> when set (a full path outside Tartube's data folder);
    /// 2. <c>master_dbid</c> when pointing to another container (follows chains, stops on loops or missing targets);
    /// 3. otherwise the container's own position in the Tartube folder tree.
    /// </summary>
    public static TartubeResolvedDestination ResolveContainerFolder(
        TartubeMediaObject source,
        string? tartubeDownloadsPath,
        TartubeFolderTree? tree = null,
        IReadOnlyList<string>? parentFolders = null)
    {
        var visited = new HashSet<TartubeMediaObject>(ReferenceEqualityComparer.Instance) { source };
        var current = source;

        while (true)
        {
            if (!string.IsNullOrWhiteSpace(current.ExternalDir))
            {
                var externalPath = current.ExternalDir.Trim();
                return ReferenceEquals(current, source)
                    ? new TartubeResolvedDestination(externalPath, TartubeDestinationKind.ExternalDirectory)
                    : new TartubeResolvedDestination(externalPath, TartubeDestinationKind.AlternativeContainer, current.DbId);
            }

            if (current.MasterDbId is { } masterDbId && masterDbId != current.DbId)
            {
                var target = tree?.ContainerByDbId(masterDbId);
                if (target == null)
                {
                    var fallback = GetTreeFolder(source, tartubeDownloadsPath, parentFolders ?? tree?.DiskParentsOf(source));
                    return new TartubeResolvedDestination(
                        fallback,
                        fallback == null ? TartubeDestinationKind.None : TartubeDestinationKind.FolderTree,
                        FallbackReason: $"master_dbid {masterDbId} not found in Tartube export");
                }

                if (!visited.Add(target))
                {
                    var fallback = GetTreeFolder(source, tartubeDownloadsPath, parentFolders ?? tree?.DiskParentsOf(source));
                    return new TartubeResolvedDestination(
                        fallback,
                        fallback == null ? TartubeDestinationKind.None : TartubeDestinationKind.FolderTree,
                        FallbackReason: $"master_dbid cycle detected at dbid {masterDbId}");
                }

                current = target;
                continue;
            }

            var effectiveParents = ReferenceEquals(current, source)
                ? parentFolders ?? tree?.DiskParentsOf(source)
                : tree?.DiskParentsOf(current);
            var folder = GetTreeFolder(current, tartubeDownloadsPath, effectiveParents);
            if (folder == null)
                return new TartubeResolvedDestination(null, TartubeDestinationKind.None);

            return ReferenceEquals(current, source)
                ? new TartubeResolvedDestination(folder, TartubeDestinationKind.FolderTree)
                : new TartubeResolvedDestination(folder, TartubeDestinationKind.AlternativeContainer, current.DbId);
        }
    }

    /// <summary>
    /// The folder Tartube keeps a channel or playlist in: its <c>external_dir</c>, its <c>master_dbid</c>
    /// destination, or its downloads directory + Tartube folder-tree parents + container name.
    /// Null when none can be determined, so downloads fall back to the app's own folder.
    /// </summary>
    /// <param name="parentFolders">The Tartube folders above the container, outermost first; none at the top.</param>
    /// <param name="tree">Optional Tartube folder tree for resolving <c>master_dbid</c> targets.</param>
    public static string? GetContainerFolder(
        TartubeMediaObject source,
        string? tartubeDownloadsPath,
        IReadOnlyList<string>? parentFolders = null,
        TartubeFolderTree? tree = null) =>
        ResolveContainerFolder(source, tartubeDownloadsPath, tree, parentFolders).Folder;

    private static string? GetTreeFolder(TartubeMediaObject source, string? tartubeDownloadsPath, IReadOnlyList<string>? parentFolders)
    {
        var name = string.IsNullOrWhiteSpace(source.Name) ? source.Nickname : source.Name;
        if (string.IsNullOrWhiteSpace(tartubeDownloadsPath) || string.IsNullOrWhiteSpace(name))
            return null;
        var parents = (parentFolders ?? []).Where(p => !string.IsNullOrWhiteSpace(p));
        return Path.Combine([tartubeDownloadsPath, .. parents, name]);
    }

    /// <summary>
    /// Tartube's live state: <c>live_mode</c> (0 not live, 1 upcoming, 2 live), and <c>was_live_flag</c> for a stream
    /// that has ended.
    /// </summary>
    public static VideoLiveStatus MapLiveStatus(int? liveMode, bool? wasLive = null) => liveMode switch
    {
        1 => VideoLiveStatus.Upcoming,
        2 => VideoLiveStatus.Live,
        _ => wasLive == true ? VideoLiveStatus.WasLive : VideoLiveStatus.NotLive
    };

    /// <summary>A Tartube video with its details and, when Tartube has downloaded it, its file.</summary>
    public Video MapVideo(
        TartubeMediaObject source,
        string? tartubeDownloadsPath,
        TartubeMediaObject? parent = null,
        TartubeIdMapping? idMapping = null,
        TartubeFolderTree? folderTree = null)
    {
        var video = MapDetails(source, parent, idMapping);
        if (source.DlFlag == true)
        {
            var finder = new TartubeFileFinder(tartubeDownloadsPath, folderTree);
            TartubeVideoEntry[] entry = [new(source, parent)];
            ApplyFile(video, entry, finder.Find(entry), finder, parent);
        }

        return video;
    }

    /// <summary>
    /// The details of a Tartube video, without its file (<see cref="ApplyFile"/>) and its marks
    /// (<see cref="ApplyUserMarks"/>, so that the import option can leave them out and existing videos get them too).
    /// </summary>
    public Video MapDetails(TartubeMediaObject source, TartubeMediaObject? parent, TartubeIdMapping? idMapping)
    {
        var received = source.GetReceiveDateTime();
        var video = new Video
        {
            DontCheck = source.DownloadDisabled == true,
            DontDownload = source.DownloadDisabled == true || source.DlSimFlag == true,
            AlwaysSimulate = source.DlSimFlag == true,
            // Empty for a video without a known address
            Url = string.IsNullOrWhiteSpace(source.Source) ? string.Empty : source.Source,
            Title = Truncate(FirstText(source.Nickname, source.Name) ?? "Unknown Video", 500),
            Description = FirstText(source.Description),
            Uploader = FirstText(source.Uploader),
            UploadDate = source.GetUploadDateTime(),
            FileSizeBytes = source.FileSize,
            Duration = source.GetDurationTimeSpan(),
            Format = source.FileExt?.TrimStart('.').ToUpperInvariant(),
            DownloadedAt = received,
            CreatedAt = received ?? DateTime.UtcNow,
            ChannelId = GetChannelId(parent, idMapping),
            Status = DownloadStatus.Queued,
            Timestamps = TimestampsOf(source),
            Slices = SlicesOf(source),
            // Watched and recorded by the livestream watcher, not an error
            LiveStatus = MapLiveStatus(source.LiveMode, source.WasLiveFlag),
            LiveStartsAt = source is { LiveMode: 1, LiveTime: > 0 and < 253402300800 }
                ? DateTimeOffset.FromUnixTimeSeconds((long)source.LiveTime.Value).UtcDateTime
                : null
        };

        // Removed from its channel or playlist online, whether or not it was downloaded
        if (source.MissingFlag == true)
            MarkMissing(video, "Marked missing in Tartube");

        var errors = Lines(source.ErrorList);
        var warnings = Lines(source.WarningList);
        if (source.DlFlag == true)
        {
            // What went wrong on the side of a download that worked
            video.WarningMessage = FirstText(string.Join("\n", new[] { errors, warnings }.Where(t => t != null)));
            return video;
        }

        video.ErrorMessage = errors;
        video.WarningMessage = warnings;
        if (source.BlockFlag == true)
        {
            video.Status = DownloadStatus.Failed;
            video.ErrorMessage = "Video was blocked or unavailable in Tartube";
            MarkMissing(video, "Blocked or unavailable in Tartube");
        }

        return video;
    }

    /// <summary>
    /// Gives the video the file found for it, or notes that Tartube's file is not there: Tartube's downloaded flag
    /// alone never makes a video downloaded.
    /// </summary>
    public void ApplyFile(Video video, IReadOnlyList<TartubeVideoEntry> copies, TartubeFoundFile? file, TartubeFileFinder finder, TartubeMediaObject? parent)
    {
        if (file != null)
        {
            video.FilePath = finder.ToStore(file.Path);
            video.FileSizeBytes = file.SizeBytes;
            video.Format = Path.GetExtension(file.Path).TrimStart('.').ToUpperInvariant();
            video.Status = DownloadStatus.Complete;
            video.ErrorMessage = null;
            video.ThumbnailFilePath = file.Thumbnail ?? video.ThumbnailFilePath;
            video.InfoJsonPath = file.InfoJson ?? video.InfoJsonPath;
            video.DownloadedAt ??= copies.Select(c => c.Video.GetReceiveDateTime()).FirstOrDefault(d => d != null) ?? DateTime.UtcNow;
            _logger?.LogDebug("Tartube video {DbId}: file {Path}", copies[0].Video.DbId, file.Path);
            return;
        }

        var folder = finder.FolderOf(parent);
        video.FilePath = null;
        video.Status = DownloadStatus.Queued;
        video.ErrorMessage = $"File not found in Tartube's folder: {folder ?? "(unknown)"}";
        if (copies.Any(c => c.Video.MissingFlag == true))
        {
            video.Status = DownloadStatus.Failed;
            video.ErrorMessage = "File was marked as missing in Tartube";
            MarkMissing(video, "Marked missing in Tartube");
        }

        _logger?.LogWarning("Tartube video {DbId} ({Title}) is downloaded in Tartube, but its file is not in {Folder}",
            copies[0].Video.DbId, video.Title, folder);
    }

    /// <summary>
    /// Fills what a video of the library lacks from Tartube, for a second import. A value that is there is never
    /// changed. Returns whether anything was filled.
    /// </summary>
    public bool FillGaps(Video existing, Video mapped)
    {
        var before = (existing.ChannelId, existing.Description, existing.Uploader, existing.UploadDate, existing.Duration, existing.Timestamps, existing.Slices);
        existing.ChannelId ??= mapped.ChannelId;
        if (string.IsNullOrWhiteSpace(existing.Description))
            existing.Description = mapped.Description;
        if (string.IsNullOrWhiteSpace(existing.Uploader))
            existing.Uploader = mapped.Uploader;
        existing.UploadDate ??= mapped.UploadDate;
        existing.Duration ??= mapped.Duration;
        existing.Timestamps ??= mapped.Timestamps;
        existing.Slices ??= mapped.Slices;
        return before != (existing.ChannelId, existing.Description, existing.Uploader, existing.UploadDate, existing.Duration, existing.Timestamps, existing.Slices);
    }

    /// <summary>Takes Tartube's details over the ones in the library ("Skip duplicates" off); a title the user gave stays.</summary>
    public void Update(Video existing, Video mapped)
    {
        existing.SetTitleFromSite(mapped.Title);
        existing.Description = mapped.Description ?? existing.Description;
        existing.Uploader = mapped.Uploader ?? existing.Uploader;
        existing.Duration = mapped.Duration ?? existing.Duration;
        existing.ChannelId = mapped.ChannelId ?? existing.ChannelId;
    }

    private static void MarkMissing(Video video, string reason)
    {
        video.IsMissing = true;
        video.MissingDetectedAt = DateTime.UtcNow;
        video.MissingReason = reason;
    }

    private static string? FirstText(params string?[] texts) => texts.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));

    private static string Truncate(string text, int length) => text.Length <= length ? text : text[..length];

    /// <summary>Tartube's stamp_list as saved timestamps; null for none.</summary>
    private static string? TimestampsOf(TartubeMediaObject source)
    {
        var stamps = new List<VideoTimestamp>();
        foreach (var stamp in Items(source.StampList).Where(s => s.ValueKind == JsonValueKind.Array && s.GetArrayLength() > 0))
        {
            if (!VideoTimestamps.TryParseTime(Text(stamp[0]), out var start))
                continue;
            TimeSpan? end = stamp.GetArrayLength() > 1 && VideoTimestamps.TryParseTime(Text(stamp[1]), out var e) && e > start ? e : null;
            stamps.Add(new VideoTimestamp(start, end, (stamp.GetArrayLength() > 2 ? Text(stamp[2]) : null) ?? string.Empty));
        }

        return stamps.Count == 0 ? null : VideoTimestamps.Serialize(stamps);
    }

    /// <summary>Tartube's slice_list as saved slices, each titled with its category; null for none.</summary>
    private static string? SlicesOf(TartubeMediaObject source)
    {
        var slices = new List<VideoTimestamp>();
        foreach (var slice in Items(source.SliceList).Where(s => s.ValueKind == JsonValueKind.Object))
        {
            if (Number(slice, "start_time") is not { } start || start < 0)
                continue;
            // Without an end, the slice goes on to the end of the video
            var end = Number(slice, "stop_time") ?? source.Duration;
            slices.Add(new VideoTimestamp(TimeSpan.FromSeconds(start), end > start ? TimeSpan.FromSeconds(end.Value) : null, Text(slice, "category") ?? string.Empty));
        }

        return slices.Count == 0 ? null : VideoTimestamps.Serialize(slices);
    }

    /// <summary>Tartube's saved comments (comment_list); empty for none.</summary>
    public static IReadOnlyList<VideoComment> CommentsOf(TartubeMediaObject source) =>
        Items(source.CommentList)
            .Where(c => c.ValueKind == JsonValueKind.Object && Text(c, "text") != null)
            .Select((c, index) => new VideoComment(
                Text(c, "id") ?? $"#{index}",
                Text(c, "parent"),
                Text(c, "author") ?? string.Empty,
                Text(c, "text")!,
                (long?)Number(c, "likes"),
                Number(c, "timestamp") is > 0 and < 253402300800 and { } posted ? DateTimeOffset.FromUnixTimeSeconds((long)posted).UtcDateTime : null,
                IsPinned: false,
                c.TryGetProperty("fav_flag", out var favorite) && favorite.ValueKind == JsonValueKind.True,
                c.TryGetProperty("ul_flag", out var uploader) && uploader.ValueKind == JsonValueKind.True))
            .ToList();

    private static IEnumerable<JsonElement> Items(JsonElement? list) =>
        list is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    private static string? Lines(JsonElement? list) =>
        FirstText(string.Join("\n", Items(list).Select(Text).Where(t => !string.IsNullOrWhiteSpace(t))));

    private static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        _ => null
    };

    private static string? Text(JsonElement item, string name) => item.TryGetProperty(name, out var value) ? Text(value) : null;

    private static double? Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    /// <summary>
    /// Turns on the marks that Tartube has on <paramref name="source"/>: fav_flag (favourite), bookmark_flag,
    /// waiting_flag (watch later), archive_flag and, with <paramref name="includeNew"/>, new_flag. Marks are only
    /// turned on; a mark already on keeps its time. Returns every mark the source carries, whether it was on already or not.
    /// </summary>
    public static ImportedMarks ApplyUserMarks(Video target, TartubeMediaObject source, DateTime utcNow, bool includeNew)
    {
        var kept = ImportedMarks.None;

        if (source.FavFlag == true)
        {
            if (!target.IsFavorite)
            {
                target.IsFavorite = true;
                target.FavoriteChangedAt = utcNow;
            }

            kept |= ImportedMarks.Favorite;
        }

        if (source.ArchiveFlag == true)
        {
            if (!target.IsArchived)
            {
                target.IsArchived = true;
                target.ArchivedAt = utcNow;
            }

            kept |= ImportedMarks.Archived;
        }

        if (source.BookmarkFlag == true)
        {
            VideoMarks.SetBookmarked(target, true, utcNow);
            kept |= ImportedMarks.Bookmark;
        }

        if (source.WaitingFlag == true)
        {
            VideoMarks.SetWatchLater(target, true, utcNow);
            kept |= ImportedMarks.WatchLater;
        }

        if (includeNew && source.NewFlag == true)
        {
            VideoMarks.SetNew(target, true, utcNow);
            kept |= ImportedMarks.New;
        }

        return kept;
    }

    /// <summary>Every mark Tartube has on the video, new included.</summary>
    public static ImportedMarks MarksOf(TartubeMediaObject source) =>
        (source.FavFlag == true ? ImportedMarks.Favorite : ImportedMarks.None)
        | (source.BookmarkFlag == true ? ImportedMarks.Bookmark : ImportedMarks.None)
        | (source.WaitingFlag == true ? ImportedMarks.WatchLater : ImportedMarks.None)
        | (source.ArchiveFlag == true ? ImportedMarks.Archived : ImportedMarks.None)
        | (source.NewFlag == true ? ImportedMarks.New : ImportedMarks.None);

    /// <summary>Whether Tartube has any mark on the video that <see cref="ApplyUserMarks"/> keeps for an existing video.</summary>
    public static bool HasUserMarks(TartubeMediaObject source) =>
        source.FavFlag == true || source.ArchiveFlag == true || source.BookmarkFlag == true || source.WaitingFlag == true;

    /// <summary>
    /// Get Jo3ba Channel ID from Tartube parent if it's a channel
    /// </summary>
    private int? GetChannelId(TartubeMediaObject? parent, TartubeIdMapping? idMapping)
    {
        if (parent == null || idMapping == null)
            return null;

        if (parent.IsChannel)
        {
            return idMapping.GetChannelId(parent.DbId);
        }

        return null;
    }

    /// <summary>
    /// Validate URL format
    /// </summary>
    public bool IsValidUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        return Uri.TryCreate(url, UriKind.Absolute, out var uriResult)
            && (uriResult.Scheme == Uri.UriSchemeHttp || uriResult.Scheme == Uri.UriSchemeHttps);
    }
}
