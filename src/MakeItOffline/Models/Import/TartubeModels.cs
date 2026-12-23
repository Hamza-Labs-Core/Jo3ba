using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MakeItOffline.Avalonia.Models.Import;

/// <summary>
/// Root object for Tartube JSON export (recursive db_dict format)
/// This is the actual format used by Tartube's "Dump database to JSON" feature
/// </summary>
public class TartubeExport
{
    [JsonPropertyName("script_name")]
    public string ScriptName { get; set; } = string.Empty;

    [JsonPropertyName("script_version")]
    public string ScriptVersion { get; set; } = string.Empty;

    [JsonPropertyName("save_date")]
    public string? SaveDate { get; set; }

    [JsonPropertyName("save_time")]
    public string? SaveTime { get; set; }

    [JsonPropertyName("file_type")]
    public string? FileType { get; set; }

    /// <summary>
    /// Root dictionary of media objects, keyed by dbid (as string)
    /// This contains the hierarchical structure with nested children
    /// </summary>
    [JsonPropertyName("db_dict")]
    public Dictionary<string, TartubeMediaObject> DbDict { get; set; } = new();
}

/// <summary>
/// Base class for all Tartube media objects (Video, Channel, Playlist, Folder)
/// Uses recursive structure where each object can contain children in its own db_dict
/// </summary>
public class TartubeMediaObject
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty; // "video", "channel", "playlist", "folder"

    [JsonPropertyName("dbid")]
    public int DbId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("nickname")]
    public string? Nickname { get; set; }

    [JsonPropertyName("source")]
    public string? Source { get; set; }

    [JsonPropertyName("vid")]
    public string? Vid { get; set; } // Video ID (e.g., YouTube ID)

    [JsonPropertyName("file")]
    public string? File { get; set; } // Filename with extension

    /// <summary>
    /// Recursive dictionary of child media objects
    /// This is how Tartube preserves hierarchy
    /// </summary>
    [JsonPropertyName("db_dict")]
    public Dictionary<string, TartubeMediaObject>? DbDict { get; set; }

    // Additional video-specific fields from extended schema
    [JsonPropertyName("file_name")]
    public string? FileName { get; set; }

    [JsonPropertyName("file_ext")]
    public string? FileExt { get; set; }

    [JsonPropertyName("file_dir")]
    public string? FileDir { get; set; }

    [JsonPropertyName("file_size")]
    public long? FileSize { get; set; }

    [JsonPropertyName("dl_flag")]
    public bool? DlFlag { get; set; }

    [JsonPropertyName("dl_sim_flag")]
    public bool? DlSimFlag { get; set; }

    /// <summary>"Don't add videos to the database": downloads are only saved to disk.</summary>
    [JsonPropertyName("dl_no_db_flag")]
    public bool? DlNoDbFlag { get; set; }

    [JsonPropertyName("upload_time")]
    public long? UploadTime { get; set; }

    [JsonPropertyName("receive_time")]
    public long? ReceiveTime { get; set; }

    [JsonPropertyName("duration")]
    public int? Duration { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("short_descrip")]
    public string? ShortDescription { get; set; }

    [JsonPropertyName("bookmark_flag")]
    public bool? BookmarkFlag { get; set; }

    [JsonPropertyName("fav_flag")]
    public bool? FavFlag { get; set; }

    [JsonPropertyName("archive_flag")]
    public bool? ArchiveFlag { get; set; }

    [JsonPropertyName("new_flag")]
    public bool? NewFlag { get; set; }

    [JsonPropertyName("waiting_flag")]
    public bool? WaitingFlag { get; set; }

    [JsonPropertyName("missing_flag")]
    public bool? MissingFlag { get; set; }

    [JsonPropertyName("block_flag")]
    public bool? BlockFlag { get; set; }

    [JsonPropertyName("live_mode")]
    public int? LiveMode { get; set; } // 0=not live, 1=upcoming, 2=live, 3=was live

    [JsonPropertyName("live_debut_flag")]
    public bool? LiveDebutFlag { get; set; }

    [JsonPropertyName("was_live_flag")]
    public bool? WasLiveFlag { get; set; }

    [JsonPropertyName("index")]
    public int? Index { get; set; }

    /// <summary>A folder Tartube made itself, which the user cannot delete (its system folders).</summary>
    [JsonPropertyName("fixed_flag")]
    public bool? FixedFlag { get; set; }

    /// <summary>A private folder, which Tartube hides some items from.</summary>
    [JsonPropertyName("priv_flag")]
    public bool? PrivFlag { get; set; }

    /// <summary>
    /// Tartube's alternative download destination: the dbid of the container whose folder is used
    /// (equals this container's own dbid when there is no alternative destination).
    /// </summary>
    [JsonPropertyName("master_dbid")]
    public int? MasterDbId { get; set; }

    /// <summary>Full path outside Tartube's data folder where this container saves videos, or empty.</summary>
    [JsonPropertyName("external_dir")]
    public string? ExternalDir { get; set; }

    // Channel/Playlist specific fields
    [JsonPropertyName("channel_id")]
    public string? ChannelId { get; set; }

    [JsonPropertyName("playlist_id")]
    public string? PlaylistId { get; set; }

    [JsonPropertyName("rss")]
    public string? Rss { get; set; }

    [JsonPropertyName("dl_disable_flag")]
    public bool? DownloadDisabled { get; set; }

    [JsonPropertyName("dl_auto_flag")]
    public bool? AutoDownload { get; set; }

    [JsonPropertyName("last_check")]
    public string? LastChecked { get; set; }

    [JsonPropertyName("uploader")]
    public string? Uploader { get; set; }

    [JsonPropertyName("uploader_url")]
    public string? UploaderUrl { get; set; }

    [JsonPropertyName("view_count")]
    public long? ViewCount { get; set; }

    [JsonPropertyName("like_count")]
    public long? LikeCount { get; set; }

    [JsonPropertyName("thumbnail")]
    public string? ThumbnailUrl { get; set; }

    // Helper properties - use smart detection that considers both Type and URL patterns
    public bool IsVideo => Type.Equals("video", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Detect if this is a playlist - check Type first, then URL patterns as fallback.
    /// Some items in Tartube may be misclassified as "channel" when they're actually playlists.
    /// </summary>
    public bool IsPlaylist =>
        Type.Equals("playlist", StringComparison.OrdinalIgnoreCase) ||
        (Type.Equals("channel", StringComparison.OrdinalIgnoreCase) && HasPlaylistUrl);

    /// <summary>
    /// Detect if this is a channel - check Type but exclude items with playlist URLs.
    /// </summary>
    public bool IsChannel =>
        Type.Equals("channel", StringComparison.OrdinalIgnoreCase) && !HasPlaylistUrl;

    public bool IsFolder => Type.Equals("folder", StringComparison.OrdinalIgnoreCase);
    public bool IsContainer => IsChannel || IsPlaylist || IsFolder;

    /// <summary>
    /// Check if the source URL is a playlist URL pattern (YouTube, etc.)
    /// </summary>
    private bool HasPlaylistUrl
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Source))
                return false;

            // YouTube playlist patterns
            if (Source.Contains("/playlist?list=", StringComparison.OrdinalIgnoreCase) ||
                Source.Contains("&list=", StringComparison.OrdinalIgnoreCase))
                return true;

            // Check PlaylistId field - if present, it's likely a playlist
            if (!string.IsNullOrWhiteSpace(PlaylistId))
                return true;

            return false;
        }
    }

    /// <summary>
    /// Convert Unix timestamp to DateTime
    /// </summary>
    public DateTime? GetUploadDateTime()
    {
        if (UploadTime == null) return null;
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(UploadTime.Value).DateTime;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Convert Unix timestamp to DateTime
    /// </summary>
    public DateTime? GetReceiveDateTime()
    {
        if (ReceiveTime == null) return null;
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(ReceiveTime.Value).DateTime;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Get duration as TimeSpan
    /// </summary>
    public TimeSpan? GetDurationTimeSpan()
    {
        if (Duration == null) return null;
        return TimeSpan.FromSeconds(Duration.Value);
    }
}

/// <summary>
/// Import statistics and results
/// </summary>
public class TartubeImportResult
{
    public int VideosImported { get; set; }
    public int ChannelsImported { get; set; }
    public int PlaylistsImported { get; set; }
    public int FoldersImported { get; set; }

    public int VideosSkipped { get; set; }
    public int Errors { get; set; }

    public List<string> ErrorMessages { get; set; } = new();
    public List<string> WarningMessages { get; set; } = new();

    public TimeSpan Duration { get; set; }

    public int TotalImported => VideosImported + ChannelsImported + PlaylistsImported + FoldersImported;
    public int TotalSkipped => VideosSkipped;
    public bool HasErrors => Errors > 0;
    public bool HasWarnings => WarningMessages.Count > 0;

    public string GetSummary()
    {
        return $"Imported: {TotalImported} items " +
               $"({VideosImported} videos, {ChannelsImported} channels, " +
               $"{PlaylistsImported} playlists, {FoldersImported} folders) " +
               $"| Skipped: {TotalSkipped} | Errors: {Errors} | Duration: {Duration.TotalSeconds:F1}s";
    }
}

/// <summary>
/// Import options/configuration
/// </summary>
public class TartubeImportOptions
{
    /// <summary>
    /// Path to Tartube JSON export file or tartube.db file
    /// </summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>
    /// Path to Tartube data directory (for resolving file paths)
    /// </summary>
    public string? TartubeDataDirectory { get; set; }

    /// <summary>
    /// Import videos
    /// </summary>
    public bool ImportVideos { get; set; } = true;

    /// <summary>
    /// Import channels
    /// </summary>
    public bool ImportChannels { get; set; } = true;

    /// <summary>
    /// Import playlists
    /// </summary>
    public bool ImportPlaylists { get; set; } = true;

    /// <summary>
    /// Import folders
    /// </summary>
    public bool ImportFolders { get; set; } = true;

    /// <summary>
    /// Import user flags (bookmarks, favorites, archive)
    /// </summary>
    public bool ImportUserFlags { get; set; } = true;

    /// <summary>
    /// Import metadata only (don't verify file existence)
    /// </summary>
    public bool MetadataOnly { get; set; } = false;

    /// <summary>
    /// Skip videos with missing files
    /// </summary>
    public bool SkipMissingFiles { get; set; } = true;

    /// <summary>
    /// Skip Tartube system folders (Temporary Videos, etc.)
    /// </summary>
    public bool SkipSystemFolders { get; set; } = true;

    /// <summary>
    /// Tartube system folders to skip during import
    /// </summary>
    public HashSet<string> SystemFoldersToSkip { get; set; } = new()
    {
        "Temporary Videos",
        "All Videos", // This is a virtual folder in Tartube
    };

    /// <summary>
    /// Target folder ID to import into (null = root)
    /// </summary>
    public int? TargetFolderId { get; set; }

    /// <summary>
    /// Handle conflicts when video already exists
    /// </summary>
    public ConflictResolution ConflictResolution { get; set; } = ConflictResolution.Skip;

    /// <summary>
    /// Maximum depth for nested folders (0 = unlimited)
    /// </summary>
    public int MaxFolderDepth { get; set; } = 0;

    /// <summary>
    /// Mark imported channels as subscribed
    /// </summary>
    public bool MarkChannelsAsSubscribed { get; set; } = true;

    /// <summary>
    /// Preserve auto-download settings from Tartube
    /// </summary>
    public bool PreserveAutoDownloadSettings { get; set; } = false;
}

/// <summary>
/// How to handle conflicts during import
/// </summary>
public enum ConflictResolution
{
    /// <summary>
    /// Skip importing if item already exists
    /// </summary>
    Skip,

    /// <summary>
    /// Update existing item with imported data
    /// </summary>
    Update,

    /// <summary>
    /// Create duplicate with suffix (e.g., "Video (2)")
    /// </summary>
    Duplicate,

    /// <summary>
    /// Ask user for each conflict
    /// </summary>
    Ask
}

/// <summary>
/// Mapping between Tartube DBIDs and Jo3ba IDs
/// Used to preserve relationships during import
/// </summary>
public class TartubeIdMapping
{
    private readonly Dictionary<int, int> _videoMapping = new();
    private readonly Dictionary<int, int> _channelMapping = new();
    private readonly Dictionary<int, int> _playlistMapping = new();
    private readonly Dictionary<int, int> _folderMapping = new();

    public void AddVideoMapping(int tartubeDbId, int makeItOfflineId)
    {
        _videoMapping[tartubeDbId] = makeItOfflineId;
    }

    public void AddChannelMapping(int tartubeDbId, int makeItOfflineId)
    {
        _channelMapping[tartubeDbId] = makeItOfflineId;
    }

    public void AddPlaylistMapping(int tartubeDbId, int makeItOfflineId)
    {
        _playlistMapping[tartubeDbId] = makeItOfflineId;
    }

    public void AddFolderMapping(int tartubeDbId, int makeItOfflineId)
    {
        _folderMapping[tartubeDbId] = makeItOfflineId;
    }

    public int? GetVideoId(int tartubeDbId)
    {
        return _videoMapping.TryGetValue(tartubeDbId, out var id) ? id : null;
    }

    public int? GetChannelId(int tartubeDbId)
    {
        return _channelMapping.TryGetValue(tartubeDbId, out var id) ? id : null;
    }

    public int? GetPlaylistId(int tartubeDbId)
    {
        return _playlistMapping.TryGetValue(tartubeDbId, out var id) ? id : null;
    }

    public int? GetFolderId(int tartubeDbId)
    {
        return _folderMapping.TryGetValue(tartubeDbId, out var id) ? id : null;
    }

    public int TotalMappings =>
        _videoMapping.Count + _channelMapping.Count +
        _playlistMapping.Count + _folderMapping.Count;
}

/// <summary>
/// Tartube live stream status enum
/// </summary>
public enum TartubeLiveStatus
{
    NotLive = 0,
    Upcoming = 1,
    Live = 2,
    WasLive = 3
}
