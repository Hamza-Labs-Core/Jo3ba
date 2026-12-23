using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
/// Maps Tartube JSON models to Jo3ba database entities
/// Supports all 45+ Tartube video fields
/// Uses EnhancedFileScanner for intelligent file discovery
/// </summary>
public class TartubeDataMapper
{
    private readonly ILogger<TartubeDataMapper>? _logger;
    private readonly EnhancedFileScanner _fileScanner;

    public TartubeDataMapper(ILogger<TartubeDataMapper>? logger = null)
    {
        _logger = logger;
        // Create file scanner without logger to avoid type mismatch - EnhancedFileScanner has its own logging
        _fileScanner = new EnhancedFileScanner();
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
            ChannelId = source.ChannelId,
            Description = source.Description,
            ThumbnailUrl = source.ThumbnailUrl,
            IsSubscribed = true, // All imported channels marked as subscribed by default
            AutoDownload = source.AutoDownload == true && source.DownloadDisabled != true,
            // Tartube's "Disable checking and downloading" and "Just check, don't download"
            DontCheck = source.DownloadDisabled == true,
            DontDownload = source.DownloadDisabled == true || source.DlSimFlag == true,
            AlwaysSimulate = source.DlSimFlag == true,
            DontAddVideos = source.DlNoDbFlag == true,
            LastChecked = ParseDateTime(source.LastChecked),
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
            PlaylistId = source.PlaylistId,
            Description = source.Description,
            ThumbnailUrl = source.ThumbnailUrl,
            IsSubscribed = true, // All imported playlists marked as subscribed
            AutoDownload = source.AutoDownload == true && source.DownloadDisabled != true,
            // Tartube's "Disable checking and downloading" and "Just check, don't download"
            DontCheck = source.DownloadDisabled == true,
            DontDownload = source.DownloadDisabled == true || source.DlSimFlag == true,
            AlwaysSimulate = source.DlSimFlag == true,
            DontAddVideos = source.DlNoDbFlag == true,
            LastChecked = ParseDateTime(source.LastChecked),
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
    /// Map Tartube media object (video type) to Jo3ba video entity
    /// Includes all 45+ Tartube video fields
    /// </summary>
    /// <param name="source">Tartube video data</param>
    /// <param name="tartubeDownloadsPath">Path to Tartube downloads directory</param>
    /// <param name="parent">Parent container (Channel/Playlist/Folder) - used to build relative path</param>
    /// <param name="idMapping">Mapping of Tartube IDs to Jo3ba IDs</param>
    /// <summary>Tartube's live mode (0 not live, 1 upcoming, 2 live, 3 was live) as a live status.</summary>
    public static VideoLiveStatus MapLiveStatus(int? liveMode) => (TartubeLiveStatus)(liveMode ?? 0) switch
    {
        TartubeLiveStatus.Upcoming => VideoLiveStatus.Upcoming,
        TartubeLiveStatus.Live => VideoLiveStatus.Live,
        TartubeLiveStatus.WasLive => VideoLiveStatus.WasLive,
        _ => VideoLiveStatus.NotLive
    };

    public Video MapVideo(
        TartubeMediaObject source,
        string? tartubeDownloadsPath,
        TartubeMediaObject? parent = null,
        TartubeIdMapping? idMapping = null,
        TartubeFolderTree? folderTree = null)
    {
        // Log ALL properties from the Tartube database for this video
        _logger?.LogInformation(
            "=== Processing Tartube Video (DbId={DbId}) ===\n" +
            "  Basic Info:\n" +
            "    - Name: {Name}\n" +
            "    - Nickname: {Nickname}\n" +
            "    - Source (URL): {Source}\n" +
            "    - Vid (YouTube ID): {Vid}\n" +
            "    - Type: {Type}\n" +
            "  File Info:\n" +
            "    - File (complete filename): {File}\n" +
            "    - FileName: {FileName}\n" +
            "    - FileExt: {FileExt}\n" +
            "    - FileDir: {FileDir}\n" +
            "    - FileSize: {FileSize} bytes\n" +
            "  Download Status Flags:\n" +
            "    - DlFlag (downloaded): {DlFlag}\n" +
            "    - DlSimFlag (simulated download): {DlSimFlag}\n" +
            "    - DlDisableFlag: {DlDisableFlag}\n" +
            "    - DlAutoFlag: {DlAutoFlag}\n" +
            "    - WaitingFlag: {WaitingFlag}\n" +
            "    - MissingFlag: {MissingFlag}\n" +
            "    - BlockFlag: {BlockFlag}\n" +
            "    - NewFlag: {NewFlag}\n" +
            "  User Flags:\n" +
            "    - BookmarkFlag: {BookmarkFlag}\n" +
            "    - FavFlag (favorite): {FavFlag}\n" +
            "    - ArchiveFlag: {ArchiveFlag}\n" +
            "  Timestamps:\n" +
            "    - UploadTime (Unix): {UploadTime}\n" +
            "    - ReceiveTime (Unix): {ReceiveTime}\n" +
            "    - LastCheck: {LastCheck}\n" +
            "  Metadata:\n" +
            "    - Duration (seconds): {Duration}\n" +
            "    - Description: {Description}\n" +
            "    - ShortDescription: {ShortDescription}\n" +
            "    - Uploader: {Uploader}\n" +
            "    - UploaderUrl: {UploaderUrl}\n" +
            "    - ViewCount: {ViewCount}\n" +
            "    - LikeCount: {LikeCount}\n" +
            "    - ThumbnailUrl: {ThumbnailUrl}\n" +
            "  Live Stream Info:\n" +
            "    - LiveMode: {LiveMode}\n" +
            "    - LiveDebutFlag: {LiveDebutFlag}\n" +
            "    - WasLiveFlag: {WasLiveFlag}\n" +
            "  Channel/Playlist Info:\n" +
            "    - ChannelId: {ChannelId}\n" +
            "    - PlaylistId: {PlaylistId}\n" +
            "    - Rss: {Rss}\n" +
            "  Other:\n" +
            "    - Index: {Index}\n" +
            "    - TartubeDownloadsPath: {TartubeDownloadsPath}",
            source.DbId,
            source.Name,
            source.Nickname ?? "(null)",
            source.Source ?? "(null)",
            source.Vid ?? "(null)",
            source.Type,
            source.File ?? "(null)",
            source.FileName ?? "(null)",
            source.FileExt ?? "(null)",
            source.FileDir ?? "(null)",
            source.FileSize?.ToString() ?? "(null)",
            source.DlFlag?.ToString() ?? "(null)",
            source.DlSimFlag?.ToString() ?? "(null)",
            source.DownloadDisabled?.ToString() ?? "(null)",
            source.AutoDownload?.ToString() ?? "(null)",
            source.WaitingFlag?.ToString() ?? "(null)",
            source.MissingFlag?.ToString() ?? "(null)",
            source.BlockFlag?.ToString() ?? "(null)",
            source.NewFlag?.ToString() ?? "(null)",
            source.BookmarkFlag?.ToString() ?? "(null)",
            source.FavFlag?.ToString() ?? "(null)",
            source.ArchiveFlag?.ToString() ?? "(null)",
            source.UploadTime?.ToString() ?? "(null)",
            source.ReceiveTime?.ToString() ?? "(null)",
            source.LastChecked ?? "(null)",
            source.Duration?.ToString() ?? "(null)",
            source.Description ?? "(null)",
            source.ShortDescription ?? "(null)",
            source.Uploader ?? "(null)",
            source.UploaderUrl ?? "(null)",
            source.ViewCount?.ToString() ?? "(null)",
            source.LikeCount?.ToString() ?? "(null)",
            source.ThumbnailUrl ?? "(null)",
            source.LiveMode?.ToString() ?? "(null)",
            source.LiveDebutFlag?.ToString() ?? "(null)",
            source.WasLiveFlag?.ToString() ?? "(null)",
            source.ChannelId ?? "(null)",
            source.PlaylistId ?? "(null)",
            source.Rss ?? "(null)",
            source.Index?.ToString() ?? "(null)",
            tartubeDownloadsPath ?? "(null)"
        );

        var video = new Video
        {
            // Basic info
            DontCheck = source.DownloadDisabled == true,
            DontDownload = source.DownloadDisabled == true || source.DlSimFlag == true,
            AlwaysSimulate = source.DlSimFlag == true,
            Url = source.Source ?? string.Empty,
            Title = source.Nickname ?? source.Name ?? "Unknown Video",
            Description = source.Description ?? source.ShortDescription,

            // IDs and external references
            // Vid field contains YouTube video ID

            // Metadata
            ThumbnailUrl = source.ThumbnailUrl,
            Uploader = source.Uploader,
            UploadDate = source.GetUploadDateTime(),
            ViewCount = source.ViewCount,
            LikeCount = source.LikeCount,

            // File info
            FileSizeBytes = source.FileSize,
            Duration = source.GetDurationTimeSpan(),
            Format = source.FileExt?.TrimStart('.').ToUpperInvariant(),

            // Download info
            DownloadedAt = source.GetReceiveDateTime(),
            CreatedAt = source.GetReceiveDateTime() ?? DateTime.UtcNow,

            // Parent relationship - map Tartube parent to Jo3ba Channel ID
            ChannelId = GetChannelId(parent, idMapping)
            // Note: Video model doesn't have PlaylistId - videos belong to playlists via junction table
        };

        // Determine file path and download status using EnhancedFileScanner
        if (source.DlFlag == true)
        {
            // Build directory path from parent's resolved Tartube destination (external_dir, master_dbid, or folder tree)
            var resolvedParent = parent != null
                ? ResolveContainerFolder(parent, tartubeDownloadsPath, folderTree)
                : new TartubeResolvedDestination(tartubeDownloadsPath, TartubeDestinationKind.None);
            string? scanDirectory = resolvedParent.Folder;
            if (string.IsNullOrWhiteSpace(scanDirectory))
            {
                scanDirectory = tartubeDownloadsPath;
                if (parent != null && !string.IsNullOrWhiteSpace(parent.Name))
                {
                    scanDirectory = string.IsNullOrEmpty(tartubeDownloadsPath)
                        ? parent.Name
                        : Path.Combine(tartubeDownloadsPath, parent.Name);
                }
            }

            // Use EnhancedFileScanner to find the video file and related metadata
            var videoTitle = source.Nickname ?? source.Name ?? "Unknown";

            if (!string.IsNullOrEmpty(scanDirectory) && Directory.Exists(scanDirectory))
            {
                // Run the enhanced file scanner asynchronously
                var scanResult = _fileScanner.ScanForVideoFilesAsync(
                    scanDirectory,
                    videoTitle,
                    minSimilarity: 0.75
                ).GetAwaiter().GetResult();

                if (scanResult.HasVideo)
                {
                    // Store relative path when inside Tartube's data folder; keep full path for external directories
                    var relativePath = BuildRelativePathFromFullPath(scanResult.VideoFilePath!, tartubeDownloadsPath, keepFullPathOutsideBase: resolvedParent.Kind is TartubeDestinationKind.ExternalDirectory or TartubeDestinationKind.AlternativeContainer);
                    video.FilePath = relativePath;
                    video.FileSizeBytes = scanResult.FileSizeBytes;
                    video.Status = DownloadStatus.Complete;

                    // Store thumbnail paths
                    video.ThumbnailFilePath = scanResult.ThumbnailPath ?? scanResult.ThumbsFolderPath;

                    // Store info.json path
                    video.InfoJsonPath = scanResult.InfoJsonPath;

                    // Log comprehensive scan results
                    _logger?.LogInformation(
                        "✓ Enhanced scan SUCCESS for video {VideoId}: Title=\"{Title}\", " +
                        "VideoFile=\"{VideoFile}\", " +
                        "FileSize={FileSize} bytes, " +
                        "ThumbnailPath=\"{ThumbnailPath}\", " +
                        "ThumbsFolderPath=\"{ThumbsFolderPath}\", " +
                        "InfoJsonPath=\"{InfoJsonPath}\", " +
                        "ParentName=\"{ParentName}\", " +
                        "ScanDirectory=\"{ScanDirectory}\"",
                        source.DbId,
                        videoTitle,
                        Path.GetFileName(scanResult.VideoFilePath),
                        scanResult.FileSizeBytes ?? 0,
                        scanResult.ThumbnailPath != null ? Path.GetFileName(scanResult.ThumbnailPath) : "(none)",
                        scanResult.ThumbsFolderPath != null ? Path.GetFileName(scanResult.ThumbsFolderPath) : "(none)",
                        scanResult.InfoJsonPath != null ? Path.GetFileName(scanResult.InfoJsonPath) : "(none)",
                        parent?.Name ?? "(root)",
                        scanDirectory);
                }
                else
                {
                    // Enhanced scanner found no video file
                    video.FilePath = null;
                    video.Status = source.MissingFlag == true ? DownloadStatus.Failed : DownloadStatus.Queued;
                    video.ErrorMessage = source.MissingFlag == true
                        ? "File was marked as missing in Tartube"
                        : "File not found via enhanced scanning";
                    if (source.MissingFlag == true)
                    {
                        video.IsMissing = true;
                        video.MissingDetectedAt = DateTime.UtcNow;
                        video.MissingReason = "Marked missing in Tartube";
                    }

                    _logger?.LogWarning(
                        "✗ Enhanced scan FAILED for video {VideoId}: Title=\"{Title}\", " +
                        "ParentName=\"{ParentName}\", " +
                        "ScanDirectory=\"{ScanDirectory}\", " +
                        "TartubeMissingFlag={MissingFlag}",
                        source.DbId,
                        videoTitle,
                        parent?.Name ?? "(root)",
                        scanDirectory,
                        source.MissingFlag ?? false);
                }
            }
            else
            {
                // Directory doesn't exist
                video.FilePath = null;
                video.Status = DownloadStatus.Queued;
                video.ErrorMessage = $"Scan directory not found: {scanDirectory}";

                _logger?.LogWarning(
                    "✗ Cannot scan for video {VideoId}: Directory not found: {Directory}",
                    source.DbId,
                    scanDirectory);
            }
        }
        else if (source.BlockFlag == true)
        {
            video.FilePath = null;
            video.Status = DownloadStatus.Failed;
            video.ErrorMessage = "Video was blocked or unavailable in Tartube";
            video.IsMissing = true;
            video.MissingDetectedAt = DateTime.UtcNow;
            video.MissingReason = "Blocked or unavailable in Tartube";
        }
        else
        {
            video.FilePath = null;
            video.Status = DownloadStatus.Queued;
        }

        // Livestream status: watched and recorded by the livestream watcher, not an error
        video.LiveStatus = MapLiveStatus(source.LiveMode);

        // Waiting (watch later), bookmark, favourite, archive and new marks are applied by ApplyUserMarks,
        // so that the import option can leave them out and existing videos get them too

        // Log final mapping result
        _logger?.LogInformation(
            "=== Video Mapping Result (DbId={DbId}) ===\n" +
            "  Mapped Properties:\n" +
            "    - Title: {Title}\n" +
            "    - FilePath (relative): {FilePath}\n" +
            "    - ParentName: {ParentName}\n" +
            "    - Status: {Status}\n" +
            "    - ErrorMessage: {ErrorMessage}\n" +
            "    - Format: {Format}\n" +
            "    - Duration: {Duration}\n" +
            "    - FileSizeBytes: {FileSizeBytes}",
            source.DbId,
            video.Title,
            video.FilePath ?? "(null)",
            parent?.Name ?? "(no parent - root level)",
            video.Status,
            video.ErrorMessage ?? "(none)",
            video.Format ?? "(null)",
            video.Duration?.ToString() ?? "(null)",
            video.FileSizeBytes?.ToString() ?? "(null)"
        );

        return video;
    }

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
    /// Build relative file path from parent hierarchy (channel/folder names)
    /// Mimics how Tartube constructs paths: parent_folder/parent_channel/filename
    /// This creates portable paths that work across different mount points
    /// </summary>
    private string? BuildRelativePath(TartubeMediaObject video, TartubeMediaObject? parent)
    {
        // Get the filename
        if (string.IsNullOrWhiteSpace(video.File))
            return null;

        // If no parent, just return the filename (video at root level)
        if (parent == null)
            return video.File;

        // Build path from parent hierarchy: ParentName/FileName
        // In Tartube, this would traverse up the parent_obj chain, but we only have immediate parent
        // Example: "AntiShubohat/video.webm" or "Islamic Content/AntiShubohat/video.webm"
        var pathSegments = new List<string>();

        // Add parent name (channel or folder)
        if (!string.IsNullOrWhiteSpace(parent.Name))
        {
            pathSegments.Add(parent.Name);
        }

        // Add filename
        pathSegments.Add(video.File);

        // Combine into relative path
        return Path.Combine(pathSegments.ToArray());
    }

    /// <summary>
    /// Build relative path from full path by removing the base directory
    /// Used with EnhancedFileScanner results to create portable paths
    /// </summary>
    private string? BuildRelativePathFromFullPath(string fullPath, string? baseDirectory, bool keepFullPathOutsideBase = false)
    {
        if (string.IsNullOrEmpty(fullPath))
            return null;

        // If no base directory, keep full path when outside base (e.g. external_dir), otherwise filename
        if (string.IsNullOrEmpty(baseDirectory))
            return keepFullPathOutsideBase ? fullPath : Path.GetFileName(fullPath);

        // Make sure paths have consistent directory separators
        fullPath = fullPath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        baseDirectory = baseDirectory.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);

        // Ensure base directory ends with separator
        if (!baseDirectory.EndsWith(Path.DirectorySeparatorChar.ToString()))
            baseDirectory += Path.DirectorySeparatorChar;

        // If the full path starts with the base directory, remove it
        if (fullPath.StartsWith(baseDirectory, StringComparison.OrdinalIgnoreCase))
        {
            return fullPath.Substring(baseDirectory.Length);
        }

        // Keep full path for external directories outside Tartube's base folder
        return keepFullPathOutsideBase ? fullPath : Path.GetFileName(fullPath);
    }

    /// <summary>
    /// Construct file path from Tartube downloads directory and video info
    /// Public so it can be used by ImportService for file existence checks
    /// Supports fuzzy matching to find files with different extensions
    /// DEPRECATED: Use BuildRelativePath + parent context instead for better hierarchy support
    /// </summary>
    public string? ConstructFilePath(string? tartubeDownloadsPath, TartubeMediaObject video)
    {
        if (string.IsNullOrWhiteSpace(tartubeDownloadsPath))
            return null;

        // Try to get filename
        string? fileName = null;

        // First try the 'file' field (complete filename with extension)
        if (!string.IsNullOrWhiteSpace(video.File))
        {
            fileName = video.File;
        }
        // Otherwise construct from file_name + file_ext
        else if (!string.IsNullOrWhiteSpace(video.FileName) && !string.IsNullOrWhiteSpace(video.FileExt))
        {
            fileName = video.FileName + video.FileExt;
        }

        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        try
        {
            // Tartube structure varies:
            // - Could be {downloads}/{ChannelName}/{filename}
            // - Could be {downloads}/{FolderName}/{ChannelName}/{filename}
            // - Could be {downloads}/{filename} (for uncategorized)

            // Try to find the file by searching in subdirectories
            // This is a simplified approach - in production you'd want to track
            // the full folder hierarchy from the recursive structure

            // Step 1: Try exact filename match in direct path
            var directPath = Path.Combine(tartubeDownloadsPath, fileName);
            if (IsFileAccessible(directPath))
                return directPath;

            // Step 2: Try exact filename match one level deep (most common case)
            foreach (var dir in Directory.EnumerateDirectories(tartubeDownloadsPath))
            {
                var subPath = Path.Combine(dir, fileName);
                if (IsFileAccessible(subPath))
                    return subPath;
            }

            // Step 3: Fuzzy matching - try to find file with same name but different extension
            var fileNameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
            var originalExt = Path.GetExtension(fileName);

            // Try fuzzy match in direct path
            var fuzzyMatch = FindFileWithDifferentExtension(tartubeDownloadsPath, fileNameWithoutExt, originalExt);
            if (fuzzyMatch != null)
                return fuzzyMatch;

            // Try fuzzy match one level deep
            foreach (var dir in Directory.EnumerateDirectories(tartubeDownloadsPath))
            {
                fuzzyMatch = FindFileWithDifferentExtension(dir, fileNameWithoutExt, originalExt);
                if (fuzzyMatch != null)
                    return fuzzyMatch;
            }

            // File not found with exact or fuzzy matching
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Find a video file with the same name but different extension
    /// Prioritizes common video formats: mp4, webm, mkv, avi, mov, flv
    /// </summary>
    private string? FindFileWithDifferentExtension(string directory, string fileNameWithoutExt, string originalExt)
    {
        if (!Directory.Exists(directory))
            return null;

        try
        {
            // Define priority order for video formats (most common first)
            var videoExtensions = new[] { ".mp4", ".webm", ".mkv", ".avi", ".mov", ".flv", ".m4v", ".wmv", ".3gp", ".ogv" };

            // Search for files with the same base name
            var searchPattern = $"{fileNameWithoutExt}.*";
            var matchingFiles = Directory.GetFiles(directory, searchPattern, SearchOption.TopDirectoryOnly);

            if (matchingFiles.Length == 0)
                return null;

            // Filter to only video files (ignore .part, .tmp, .json, .info.json, etc.)
            var videoFiles = matchingFiles
                .Where(f => videoExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .ToList();

            if (videoFiles.Count == 0)
                return null;

            // If we found exactly one video file, return it
            if (videoFiles.Count == 1)
            {
                _logger?.LogInformation(
                    "Found video with different extension: Expected {OriginalExt}, found {ActualFile}",
                    originalExt,
                    Path.GetFileName(videoFiles[0]));
                return videoFiles[0];
            }

            // If multiple video files found, prioritize by extension preference
            foreach (var ext in videoExtensions)
            {
                var preferredFile = videoFiles.FirstOrDefault(f =>
                    Path.GetExtension(f).Equals(ext, StringComparison.OrdinalIgnoreCase));

                if (preferredFile != null)
                {
                    _logger?.LogInformation(
                        "Found video with different extension (multiple matches, using preferred): Expected {OriginalExt}, found {ActualFile}",
                        originalExt,
                        Path.GetFileName(preferredFile));
                    return preferredFile;
                }
            }

            // Fallback: return first video file found
            _logger?.LogWarning(
                "Multiple video files found for {FileName}, using first match: {ActualFile}",
                fileNameWithoutExt,
                Path.GetFileName(videoFiles[0]));
            return videoFiles[0];
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Parse ISO 8601 datetime string
    /// </summary>
    private DateTime? ParseDateTime(string? isoString)
    {
        if (string.IsNullOrWhiteSpace(isoString))
            return null;

        if (DateTime.TryParse(isoString, out var result))
            return result;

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

    /// <summary>
    /// Check if a file is accessible, with better handling for network paths
    /// Uses FileStream to actually open the file instead of File.Exists() which may fail on network paths
    /// </summary>
    private bool IsFileAccessible(string filePath)
    {
        try
        {
            // Try to open the file for reading to verify it's actually accessible
            // This works better than File.Exists() for network paths (GVFS, SMB, NFS)
            using var fs = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                1); // Use minimal buffer size since we just want to check accessibility

            // If we can open it, it's accessible
            return true;
        }
        catch
        {
            // File doesn't exist or isn't accessible
            return false;
        }
    }
}
