using System;
using System.Collections.Generic;
using System.Text.Json;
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

    /// <summary>What names the items that could not be read, written by convert_tartube_db.py and added to when the file is read.</summary>
    [JsonPropertyName("skipped_items")]
    public List<string>? SkippedItems { get; set; }

    /// <summary>Tartube's scheduled downloads, written by convert_tartube_db.py; Tartube's own exports have none.</summary>
    [JsonPropertyName("scheduled_list")]
    public List<TartubeSchedule>? Schedules { get; set; }

    /// <summary>Tartube's sets of download options, written by convert_tartube_db.py; Tartube's own exports have none.</summary>
    [JsonPropertyName("download_options")]
    public List<TartubeOptions>? Options { get; set; }

    /// <summary>Tartube's custom downloads, written by convert_tartube_db.py; Tartube's own exports have none.</summary>
    [JsonPropertyName("custom_downloads")]
    public List<TartubeCustomDownload>? CustomDownloads { get; set; }
}

/// <summary>A custom download of Tartube (downloads.CustomDLManager).</summary>
public class TartubeCustomDownload
{
    [JsonPropertyName("uid")]
    public int Uid { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>The one that runs where no other is chosen.</summary>
    [JsonPropertyName("general")]
    public bool? IsGeneral { get; set; }

    /// <summary>Each video is a download of its own; without it Tartube ignores most of the others.</summary>
    [JsonPropertyName("dl_by_video_flag")]
    public bool? ByVideo { get; set; }

    [JsonPropertyName("dl_precede_flag")]
    public bool? CheckFirst { get; set; }

    /// <summary>Ignored without <see cref="CheckFirst"/>.</summary>
    [JsonPropertyName("dl_if_subs_flag")]
    public bool? OnlyWithSubtitles { get; set; }

    [JsonPropertyName("dl_if_subs_list")]
    public List<string>? SubtitleLanguages { get; set; }

    [JsonPropertyName("split_flag")]
    public bool? Split { get; set; }

    /// <summary>Removes the parts SponsorBlock names; ignored with <see cref="Split"/>.</summary>
    [JsonPropertyName("slice_flag")]
    public bool? Slice { get; set; }

    [JsonPropertyName("delay_flag")]
    public bool? Delay { get; set; }

    /// <summary>Minutes.</summary>
    [JsonPropertyName("delay_min")]
    public double? DelayMin { get; set; }

    [JsonPropertyName("delay_max")]
    public double? DelayMax { get; set; }

    /// <summary>default, hooktube, invidious or other: the website YouTube videos are downloaded from.</summary>
    [JsonPropertyName("divert_mode")]
    public string? DivertMode { get; set; }

    [JsonPropertyName("ignore_stream_flag")]
    public bool? SkipBroadcasting { get; set; }

    [JsonPropertyName("ignore_old_stream_flag")]
    public bool? SkipFinished { get; set; }

    [JsonPropertyName("dl_if_stream_flag")]
    public bool? OnlyBroadcasting { get; set; }

    [JsonPropertyName("dl_if_old_stream_flag")]
    public bool? OnlyFinished { get; set; }
}

/// <summary>A set of Tartube's download options (options.OptionsManager), without its logins, cookies and proxies.</summary>
public class TartubeOptions
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("descrip")]
    public string? Description { get; set; }

    /// <summary>The set for everything without one of its own.</summary>
    [JsonPropertyName("general")]
    public bool? IsGeneral { get; set; }

    /// <summary>The dbid of each channel, playlist, folder and video it was applied to.</summary>
    [JsonPropertyName("used_by")]
    public List<int>? UsedBy { get; set; }

    /// <summary>The options by Tartube's names.</summary>
    [JsonPropertyName("options")]
    public Dictionary<string, JsonElement>? Values { get; set; }

    /// <summary>The names of those that are set but not in <see cref="Values"/>.</summary>
    [JsonPropertyName("left_out")]
    public List<string>? LeftOut { get; set; }
}

/// <summary>A scheduled download of Tartube (media.Scheduled).</summary>
public class TartubeSchedule
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>"sim" (check), "real" (check and download) or "custom_real".</summary>
    [JsonPropertyName("dl_mode")]
    public string? DlMode { get; set; }

    /// <summary>"disabled", "start", "start_after", "repeat" or "timetable".</summary>
    [JsonPropertyName("start_mode")]
    public string? StartMode { get; set; }

    [JsonPropertyName("wait_value")]
    public double? WaitValue { get; set; }

    [JsonPropertyName("wait_unit")]
    public string? WaitUnit { get; set; }

    /// <summary>Pairs of a day ("every_day", "weekdays", "monday") and a time ("14:30").</summary>
    [JsonPropertyName("timetable_list")]
    public List<List<string>>? Timetable { get; set; }

    /// <summary>What to do while downloads run: "join", "priority" or "skip".</summary>
    [JsonPropertyName("join_mode")]
    public string? JoinMode { get; set; }

    [JsonPropertyName("exclusive_flag")]
    public bool? ExclusiveFlag { get; set; }

    [JsonPropertyName("autostop_time_flag")]
    public bool? AutostopTimeFlag { get; set; }

    [JsonPropertyName("autostop_time_value")]
    public double? AutostopTimeValue { get; set; }

    [JsonPropertyName("autostop_time_unit")]
    public string? AutostopTimeUnit { get; set; }

    [JsonPropertyName("autostop_videos_flag")]
    public bool? AutostopVideosFlag { get; set; }

    [JsonPropertyName("autostop_videos_value")]
    public double? AutostopVideosValue { get; set; }

    [JsonPropertyName("autostop_size_flag")]
    public bool? AutostopSizeFlag { get; set; }

    [JsonPropertyName("autostop_size_value")]
    public double? AutostopSizeValue { get; set; }

    [JsonPropertyName("autostop_size_unit")]
    public string? AutostopSizeUnit { get; set; }

    [JsonPropertyName("shutdown_flag")]
    public bool? ShutdownFlag { get; set; }

    [JsonPropertyName("ignore_limits_flag")]
    public bool? IgnoreLimitsFlag { get; set; }

    [JsonPropertyName("scheduled_num_worker")]
    public double? Workers { get; set; }

    [JsonPropertyName("scheduled_num_worker_apply_flag")]
    public bool? WorkersFlag { get; set; }

    /// <summary>In KiB/s.</summary>
    [JsonPropertyName("scheduled_bandwidth")]
    public double? Bandwidth { get; set; }

    [JsonPropertyName("scheduled_bandwidth_apply_flag")]
    public bool? BandwidthFlag { get; set; }

    /// <summary>It checks everything; <see cref="MediaList"/> is not used then.</summary>
    [JsonPropertyName("all_flag")]
    public bool? AllFlag { get; set; }

    /// <summary>The dbids of its channels, playlists and folders.</summary>
    [JsonPropertyName("media_list")]
    public List<int>? MediaList { get; set; }

    /// <summary>The custom download a "custom_real" schedule runs; null is the general one.</summary>
    [JsonPropertyName("custom_dl_uid")]
    public int? CustomDownloadUid { get; set; }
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

    /// <summary>The whole description; Tartube's <c>short</c> is only its first line.</summary>
    [JsonPropertyName("descrip")]
    public string? Description { get; set; }

    /// <summary>The uploader's name.</summary>
    [JsonPropertyName("author")]
    public string? Uploader { get; set; }

    /// <summary>Groups of three: start and stop as "1:15:52" (stop may be null) and a title (may be null).</summary>
    [JsonPropertyName("stamp_list")]
    public JsonElement? StampList { get; set; }

    /// <summary>Objects with category, action, start_time and stop_time in seconds (stop_time may be null).</summary>
    [JsonPropertyName("slice_list")]
    public JsonElement? SliceList { get; set; }

    /// <summary>Objects with id, text, parent, timestamp, author, likes, fav_flag and ul_flag.</summary>
    [JsonPropertyName("comment_list")]
    public JsonElement? CommentList { get; set; }

    /// <summary>Errors of the last check or download.</summary>
    [JsonPropertyName("error_list")]
    public JsonElement? ErrorList { get; set; }

    /// <summary>Warnings of the last check or download.</summary>
    [JsonPropertyName("warning_list")]
    public JsonElement? WarningList { get; set; }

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
    public int? LiveMode { get; set; } // 0=not live, 1=upcoming, 2=live

    [JsonPropertyName("live_debut_flag")]
    public bool? LiveDebutFlag { get; set; }

    [JsonPropertyName("was_live_flag")]
    public bool? WasLiveFlag { get; set; }

    /// <summary>When an upcoming stream starts, in Unix time; 0 when not known.</summary>
    [JsonPropertyName("live_time")]
    public double? LiveTime { get; set; }

    /// <summary>The place of a video in its playlist, as the site gives it.</summary>
    [JsonPropertyName("index")]
    public int? Index { get; set; }

    /// <summary>The place in Tartube's list of its parent, written by convert_tartube_db.py; not Tartube's own field.</summary>
    [JsonPropertyName("child_position")]
    public int? ChildPosition { get; set; }

    /// <summary>A folder Tartube made itself, which the user cannot delete (its system folders).</summary>
    [JsonPropertyName("fixed_flag")]
    public bool? FixedFlag { get; set; }

    /// <summary>A private folder, which Tartube hides some items from.</summary>
    [JsonPropertyName("priv_flag")]
    public bool? PrivFlag { get; set; }

    /// <summary>A folder whose videos Tartube may delete when it starts or closes.</summary>
    [JsonPropertyName("temp_flag")]
    public bool? TempFlag { get; set; }

    /// <summary>A folder hidden from Tartube's list.</summary>
    [JsonPropertyName("hidden_flag")]
    public bool? HiddenFlag { get; set; }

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
    [JsonPropertyName("rss")]
    public string? Rss { get; set; }

    [JsonPropertyName("dl_disable_flag")]
    public bool? DownloadDisabled { get; set; }

    /// <summary>
    /// Whether downloads are only saved to disk. The three switches turn each other off in Tartube; where a database has
    /// more than one, the stricter one counts.
    /// </summary>
    public bool DontAddVideos => DlNoDbFlag == true && DownloadDisabled != true && DlSimFlag != true;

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
        if (Duration is null or < 0) return null;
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
/// Mapping between Tartube DBIDs and Jo3ba IDs
/// Used to preserve relationships during import
/// </summary>
public class TartubeIdMapping
{
    private readonly Dictionary<int, int> _videoMapping = new();
    private readonly Dictionary<int, int> _channelMapping = new();
    private readonly Dictionary<int, int> _playlistMapping = new();
    private readonly Dictionary<int, int> _folderMapping = new();
    private readonly Dictionary<int, string?> _customDownloads = new();
    private int? _generalCustomDownload;

    /// <summary>What a custom download of Tartube is in Settings; null is a usual download.</summary>
    public void AddCustomDownload(TartubeCustomDownload source, string? id)
    {
        _customDownloads[source.Uid] = id;
        if (source.IsGeneral == true)
            _generalCustomDownload = source.Uid;
    }

    /// <summary>Whether the custom download a schedule runs was read, and its id. Without a number it is the general one.</summary>
    public bool TryGetCustomDownload(int? uid, out string? id)
    {
        id = null;
        return (uid ?? _generalCustomDownload) is { } key && _customDownloads.TryGetValue(key, out id);
    }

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
