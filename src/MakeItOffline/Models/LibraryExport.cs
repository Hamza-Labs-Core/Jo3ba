using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Root model for library export/import operations
/// Contains all exportable data from the video library
/// </summary>
public class LibraryExport
{
    /// <summary>
    /// Metadata about the export
    /// </summary>
    public required ExportMetadata Metadata { get; set; }

    /// <summary>
    /// Application settings
    /// </summary>
    public AppSettings? Settings { get; set; }

    /// <summary>
    /// All videos in the library
    /// </summary>
    public List<ExportVideo> Videos { get; set; } = new();

    /// <summary>
    /// All channels
    /// </summary>
    public List<ExportChannel> Channels { get; set; } = new();

    /// <summary>
    /// All playlists
    /// </summary>
    public List<ExportPlaylist> Playlists { get; set; } = new();

    /// <summary>
    /// All tags
    /// </summary>
    public List<ExportTag> Tags { get; set; } = new();

    /// <summary>
    /// All collections
    /// </summary>
    public List<ExportCollection> Collections { get; set; } = new();

    /// <summary>
    /// All download profiles
    /// </summary>
    public List<ExportDownloadProfile> DownloadProfiles { get; set; } = new();

    /// <summary>Library folders (the folder tree of the Library screen), parents before children. Since 2.0.</summary>
    public List<ExportFolder> Folders { get; set; } = new();

    /// <summary>Download rules. Since 2.0.</summary>
    public List<ExportDownloadRule> DownloadRules { get; set; } = new();

    /// <summary>Scheduled downloads. Since 2.0.</summary>
    public List<ExportScheduledDownload> ScheduledDownloads { get; set; } = new();

    /// <summary>
    /// Read from a list (CSV, plain text or Tartube's export) that holds little more than names and addresses: what
    /// the library already has is only added to.
    /// </summary>
    [JsonIgnore]
    public bool NamesOnly { get; set; }

    /// <summary>Only a part of the file was chosen: a schedule the library has keeps its other targets.</summary>
    [JsonIgnore]
    public bool IsPart { get; set; }

    /// <summary>Videos such a list names without an address or a file; they cannot be imported.</summary>
    [JsonIgnore]
    public int VideosWithoutAddress { get; set; }

    /// <summary>Sets the counts of <see cref="Metadata"/> to what is here.</summary>
    internal void CountItems()
    {
        Metadata.VideoCount = Videos.Count;
        Metadata.ChannelCount = Channels.Count;
        Metadata.PlaylistCount = Playlists.Count;
        Metadata.TagCount = Tags.Count;
        Metadata.CollectionCount = Collections.Count;
        Metadata.FolderCount = Folders.Count;
        Metadata.DownloadRuleCount = DownloadRules.Count;
        Metadata.ScheduledDownloadCount = ScheduledDownloads.Count;
    }
}

/// <summary>
/// Metadata about the export
/// </summary>
public class ExportMetadata
{
    /// <summary>
    /// Version of the export format
    /// </summary>
    public required string Version { get; set; } = "1.0";

    /// <summary>
    /// When the export was created
    /// </summary>
    public DateTime ExportedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Application version that created the export
    /// </summary>
    public string? ApplicationVersion { get; set; }

    /// <summary>
    /// Total number of videos exported
    /// </summary>
    public int VideoCount { get; set; }

    /// <summary>
    /// Total number of channels exported
    /// </summary>
    public int ChannelCount { get; set; }

    /// <summary>
    /// Total number of playlists exported
    /// </summary>
    public int PlaylistCount { get; set; }

    /// <summary>
    /// Total number of tags exported
    /// </summary>
    public int TagCount { get; set; }

    /// <summary>
    /// Total number of collections exported
    /// </summary>
    public int CollectionCount { get; set; }

    public int FolderCount { get; set; }

    public int DownloadRuleCount { get; set; }

    public int ScheduledDownloadCount { get; set; }

    /// <summary>
    /// Optional description/notes about the export
    /// </summary>
    public string? Description { get; set; }

    /// <summary>The program a list or a Tartube export comes from; null for this format.</summary>
    [JsonIgnore]
    public string? Source { get; set; }

    /// <summary>The library folders, channels and playlists of the file, to choose from when importing.</summary>
    [JsonIgnore]
    public IReadOnlyList<Services.Import.ImportItem> Items { get; set; } = [];
}

/// <summary>
/// Simplified video model for export (excludes navigation properties)
/// </summary>
public class ExportVideo
{
    public bool DontCheck { get; set; }
    public bool DontDownload { get; set; }

    /// <summary>"Always simulate": a download only fetches the details. Older files leave it off.</summary>
    public bool AlwaysSimulate { get; set; }
    public required string Url { get; set; }
    public required string Title { get; set; }
    public string? Description { get; set; }
    public string? ThumbnailUrl { get; set; }
    public string? FilePath { get; set; }

    /// <summary>The file on disk of a video marked as not downloaded (<see cref="Video.UnlinkedFilePath"/>).</summary>
    public string? UnlinkedFilePath { get; set; }
    public string? PartialFilePath { get; set; }
    public long? FileSizeBytes { get; set; }
    public TimeSpan? Duration { get; set; }
    public string? Format { get; set; }
    public string? Quality { get; set; }
    public string? ThumbnailFilePath { get; set; }
    public string? InfoJsonPath { get; set; }
    public string? SeparateFiles { get; set; }
    public string? FileHash { get; set; }
    public string? Uploader { get; set; }
    public DateTime? UploadDate { get; set; }

    /// <summary>The upload date is only that of the file (<see cref="Video.UploadDateFromFile"/>).</summary>
    public bool UploadDateFromFile { get; set; }
    public DateTime? ListedDate { get; set; }
    public long? ListRank { get; set; }
    public long? ViewCount { get; set; }
    public long? LikeCount { get; set; }
    public Data.DownloadStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? DownloadedAt { get; set; }

    /// <summary>When Jo3ba got a file that was downloaded earlier (<see cref="Video.FileAddedAt"/>).</summary>
    public DateTime? FileAddedAt { get; set; }

    /// <summary>When Tartube's marks were taken over (<see cref="Video.TartubeMarksAt"/>).</summary>
    public DateTime? TartubeMarksAt { get; set; }

    /// <summary>The site's other title (<see cref="Video.OtherTitle"/>).</summary>
    public string? OtherTitle { get; set; }

    /// <summary>When it was marked as not downloaded (<see cref="Video.MarkedNotDownloadedAt"/>).</summary>
    public DateTime? MarkedNotDownloadedAt { get; set; }
    public string? ErrorMessage { get; set; }
    public string? WarningMessage { get; set; }
    public bool IsFavorite { get; set; }
    public DateTime? FavoriteChangedAt { get; set; }

    /// <summary>Kept in the archive: never deleted to free space. Since 2.0.</summary>
    public bool IsArchived { get; set; }
    public DateTime? ArchivedAt { get; set; }

    /// <summary>New: downloaded and not watched since. Since 2.0.</summary>
    public bool IsNew { get; set; }
    public DateTime? NewSince { get; set; }

    /// <summary>In the watch-later list. Since 2.0.</summary>
    public bool IsWatchLater { get; set; }
    public DateTime? WatchLaterSince { get; set; }

    /// <summary>Bookmarked. Since 2.0.</summary>
    public bool IsBookmarked { get; set; }
    public DateTime? BookmarkedAt { get; set; }

    /// <summary>The timestamps and slices saved for the video, as JSON (<see cref="Video.Timestamps"/>).</summary>
    public string? Timestamps { get; set; }
    public string? Slices { get; set; }

    /// <summary>
    /// The video a clip was cut from (its <see cref="Reference"/>); empty when that video is gone, null when this is
    /// no clip.
    /// </summary>
    public string? ClipOf { get; set; }

    /// <summary>Its livestream state and choices; null in files that do not hold them.</summary>
    public ExportLivestream? Livestream { get; set; }

    /// <summary>Removed online or missing on disk; null in files that do not say.</summary>
    public bool? IsMissing { get; set; }
    public DateTime? MissingDetectedAt { get; set; }
    public string? MissingReason { get; set; }

    /// <summary>When auto-delete removed its files.</summary>
    public DateTime? FileRemovedAt { get; set; }

    /// <summary>The VPN route its download uses.</summary>
    public string? VpnRoute { get; set; }

    /// <summary>
    /// What playlists, collections and clips of the file call this video: its address, or for a video whose address
    /// is not known its file (or its title).
    /// </summary>
    [JsonIgnore]
    public string Reference => ReferenceOf(Url, FilePath, UnlinkedFilePath, Title);

    internal const string FileReference = "file:";
    internal const string TitleReference = "title:";

    internal static string ReferenceOf(string url, string? filePath, string? unlinkedFilePath, string title)
    {
        if (!string.IsNullOrWhiteSpace(url))
            return url;
        var file = string.IsNullOrEmpty(filePath) ? unlinkedFilePath : filePath;
        return string.IsNullOrEmpty(file) ? TitleReference + title : FileReference + file;
    }

    // Foreign key references (URLs/names instead of IDs)
    public string? ChannelUrl { get; set; }
    public string? FolderPath { get; set; }
    public string? DownloadProfileName { get; set; }
    public List<string> TagNames { get; set; } = new();
    public List<string> CollectionNames { get; set; } = new();
    public List<string> PlaylistUrls { get; set; } = new();
}

/// <summary>The livestream state of a video and its own choices (<see cref="Video.LiveStatus"/> and what follows it).</summary>
public class ExportLivestream
{
    public VideoLiveStatus Status { get; set; }
    public DateTime? StartsAt { get; set; }
    public DateTime? ChangedAt { get; set; }
    public LiveRecordingState Recording { get; set; }
    public bool IsCorrected { get; set; }
    public bool? Alarm { get; set; }
    public bool? Notify { get; set; }
    public bool? Open { get; set; }
    public bool? Record { get; set; }
    public bool? Download { get; set; }
}

/// <summary>
/// Simplified channel model for export
/// </summary>
public class ExportChannel
{
    public required string Url { get; set; }
    public required string Name { get; set; }
    public string? ChannelId { get; set; }
    public string? Description { get; set; }
    public string? ThumbnailUrl { get; set; }
    public long? SubscriberCount { get; set; }
    public string? ThumbnailFilePath { get; set; }
    public bool IsSubscribed { get; set; }
    public bool AutoDownload { get; set; }

    /// <summary>"Don't check": checks of many and schedules skip it. Older files leave it off.</summary>
    public bool DontCheck { get; set; }

    /// <summary>"Don't download": nothing downloads its new videos by itself. Older files leave it off.</summary>
    public bool DontDownload { get; set; }

    /// <summary>"Always simulate": a download only fetches the details. Older files leave it off.</summary>
    public bool AlwaysSimulate { get; set; }

    /// <summary>"Don't add videos to the library": downloads are only saved to disk. Older files leave it off.</summary>
    public bool DontAddVideos { get; set; }
    public DateTime? LastChecked { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? DownloadProfileName { get; set; }

    /// <summary>The feed read for new livestreams, when it is not the site's own.</summary>
    public string? FeedUrl { get; set; }

    /// <summary>Where its videos are saved. Since 2.0; never blanks a folder that is set when imported.</summary>
    public string? DownloadFolder { get; set; }

    /// <summary>Its other addresses, one per line (Channel.ExtraUrls). Since 2.0.</summary>
    public string? ExtraUrls { get; set; }

    /// <summary>The VPN route its checks and downloads use. Since 2.0.</summary>
    public string? VpnRoute { get; set; }

    /// <summary>Its own file-name rules as JSON (<see cref="FileNameRules"/>); null follows its profile and Settings.</summary>
    public string? FileNames { get; set; }

    /// <summary>The library folder it is in, as "Parent/Child" (<see cref="ExportFolder.Path"/>). Since 2.0.</summary>
    public string? LibraryFolderPath { get; set; }

    /// <summary>Whether auto-delete is on for it. Since 2.0; see <see cref="LibraryExportService"/> for when it is restored.</summary>
    public bool AutoDelete { get; set; }

    /// <summary>Its own auto-delete "older than" days; null uses the default in Settings. Since 2.0.</summary>
    public int? AutoDeleteOlderThanDays { get; set; }
}

/// <summary>
/// Simplified playlist model for export
/// </summary>
public class ExportPlaylist
{
    public required string Url { get; set; }
    public required string Name { get; set; }
    public string? PlaylistId { get; set; }
    public string? Description { get; set; }
    public string? ThumbnailUrl { get; set; }
    public bool IsSubscribed { get; set; }
    public bool AutoDownload { get; set; }

    /// <summary>"Don't check": checks of many and schedules skip it. Older files leave it off.</summary>
    public bool DontCheck { get; set; }

    /// <summary>"Don't download": nothing downloads its new videos by itself. Older files leave it off.</summary>
    public bool DontDownload { get; set; }

    /// <summary>"Always simulate": a download only fetches the details. Older files leave it off.</summary>
    public bool AlwaysSimulate { get; set; }

    /// <summary>"Don't add videos to the library": downloads are only saved to disk. Older files leave it off.</summary>
    public bool DontAddVideos { get; set; }
    public DateTime? LastChecked { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? ChannelUrl { get; set; }
    public string? DownloadProfileName { get; set; }
    public List<string> VideoUrls { get; set; } = new();

    /// <summary>The feed read for new livestreams, when it is not the site's own.</summary>
    public string? FeedUrl { get; set; }

    /// <summary>Where its videos are saved. Since 2.0.</summary>
    public string? DownloadFolder { get; set; }

    /// <summary>The VPN route its checks and downloads use. Since 2.0.</summary>
    public string? VpnRoute { get; set; }

    /// <summary>Its own file-name rules as JSON (<see cref="FileNameRules"/>); null follows its profile and Settings.</summary>
    public string? FileNames { get; set; }

    /// <summary>The library folder it is in, as "Parent/Child" (<see cref="ExportFolder.Path"/>). Since 2.0.</summary>
    public string? LibraryFolderPath { get; set; }

    /// <summary>Whether auto-delete is on for it. Since 2.0.</summary>
    public bool AutoDelete { get; set; }

    /// <summary>Its own auto-delete "older than" days; null uses the default in Settings. Since 2.0.</summary>
    public int? AutoDeleteOlderThanDays { get; set; }
}

/// <summary>A library folder; <see cref="Path"/> is "Parent/Child", which is how videos refer to it.</summary>
public class ExportFolder
{
    public bool DontCheck { get; set; }
    public bool DontDownload { get; set; }

    /// <summary>"Always simulate": a download only fetches the details. Older files leave it off.</summary>
    public bool AlwaysSimulate { get; set; }

    /// <summary>"Don't add videos to the library": downloads are only saved to disk. Older files leave it off.</summary>
    public bool DontAddVideos { get; set; }
    public required string Path { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public string? Color { get; set; }
    public string? Icon { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; }

    /// <summary>Whether auto-delete is on for it. Since 2.0.</summary>
    public bool AutoDelete { get; set; }

    /// <summary>Its own auto-delete "older than" days; null uses the default in Settings. Since 2.0.</summary>
    public int? AutoDeleteOlderThanDays { get; set; }
}

public class ExportDownloadRule
{
    public required string Name { get; set; }
    public string? Description { get; set; }
    public bool IsEnabled { get; set; }
    public int Priority { get; set; }
    public string LogicOperator { get; set; } = "All";
    public required string ConditionsJson { get; set; }
    public required string ActionsJson { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class ExportScheduledDownload
{
    public required string Name { get; set; }
    public string? Url { get; set; }
    public string? ChannelUrl { get; set; }
    public string ScheduleType { get; set; } = "Daily";
    public string? CronExpression { get; set; }
    public DateTime NextRunTime { get; set; }
    public bool IsEnabled { get; set; }
    public string? DownloadProfileName { get; set; }
    public DateTime CreatedAt { get; set; }

    /// <summary>What it checks: "Chosen" (the target addresses), "All" subscriptions, or "Url". Since 2.0.</summary>
    public string TargetKind { get; set; } = "Chosen";

    /// <summary>The channels it checks, by address. Since 2.0.</summary>
    public List<string> TargetChannelUrls { get; set; } = new();

    /// <summary>The playlists it checks, by address. Since 2.0.</summary>
    public List<string> TargetPlaylistUrls { get; set; } = new();

    /// <summary>The library folders it checks, by path ("Music/Live"). Files before 1.0.0-beta.29 leave it out.</summary>
    public List<string> TargetFolderPaths { get; set; } = new();

    /// <summary>"Normal", "High" or "Low".</summary>
    public string Priority { get; set; } = "Normal";

    /// <summary>Its own speed limit in KB/s and downloads at once; null follows Settings and the queue.</summary>
    public int? SpeedLimitKbps { get; set; }
    public int? MaxDownloadsAtOnce { get; set; }

    /// <summary>Waits for its next time while downloads run.</summary>
    public bool SkipWhenBusy { get; set; }

    /// <summary>Runs alone among the exclusive schedules due in the same minute.</summary>
    public bool Exclusive { get; set; }

    /// <summary>Reads each list to the end, whatever the settings say about known videos.</summary>
    public bool ReadWholeList { get; set; }

    /// <summary>"CheckAndDownload", "CheckOnly" or "CustomDownload". Since 2.0.</summary>
    public string Mode { get; set; } = "CheckAndDownload";

    /// <summary>For "CustomDownload": the id and name of the custom download in Settings it runs.</summary>
    public string? CustomDownloadId { get; set; }
    public string? CustomDownloadName { get; set; }

    /// <summary>Minutes between runs of an Interval schedule. Since 2.0.</summary>
    public int IntervalMinutes { get; set; }

    /// <summary>The days a weekly schedule runs on, e.g. "Monday, Friday"; "None" is the day of its date. Since 2.0.</summary>
    public string Weekdays { get; set; } = "None";

    /// <summary>Its own batch limits; null uses Settings. Since 2.0.</summary>
    public int? LimitVideos { get; set; }
    public int? LimitMegabytes { get; set; }
    public int? LimitMinutes { get; set; }

    /// <summary>Quit Jo3ba when a run has finished.</summary>
    public bool QuitWhenFinished { get; set; }

    /// <summary>For an At-startup schedule: minutes after the app starts before it runs.</summary>
    public int StartDelayMinutes { get; set; }
}

/// <summary>
/// Simplified tag model for export
/// </summary>
public class ExportTag
{
    public required string Name { get; set; }
    public string? Color { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// Simplified collection model for export
/// </summary>
public class ExportCollection
{
    public required string Name { get; set; }
    public string? Description { get; set; }
    public string? Color { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public List<string> VideoUrls { get; set; } = new();
}

/// <summary>
/// Simplified download profile model for export
/// </summary>
public class ExportDownloadProfile
{
    public required string Name { get; set; }
    public string? Format { get; set; }
    public string? VideoQuality { get; set; }
    public string? AudioQuality { get; set; }
    public bool AudioOnly { get; set; }
    public string? AudioFormat { get; set; }
    public bool EmbedSubtitles { get; set; }
    public string? SubtitleLanguages { get; set; }
    public bool IncludeAutoGeneratedSubtitles { get; set; }
    public bool DownloadAllSubtitles { get; set; }
    public ProfileSubtitleMode SubtitleMode { get; set; }
    public SubtitleFormat? SubtitleFormat { get; set; }
    public string? SubtitleFormatList { get; set; }
    public SponsorBlockMode? SponsorBlockMode { get; set; }
    public bool SplitChapters { get; set; }
    public string? RemoveChapters { get; set; }
    public string? FormatString { get; set; }
    public string? RemuxVideo { get; set; }
    public string? RecodeVideo { get; set; }
    public string? ConvertThumbnails { get; set; }
    public int? ConcurrentFragments { get; set; }
    public bool KeepVideo { get; set; }
    public string? FixupPolicy { get; set; }
    public string? PostProcessorArguments { get; set; }
    public int? SocketTimeoutSeconds { get; set; }
    public int? Retries { get; set; }
    public int? ExtractorRetries { get; set; }
    public string? SourceAddress { get; set; }
    public IpVersion? IpVersion { get; set; }
    public int? PlaylistStart { get; set; }
    public int? PlaylistEnd { get; set; }
    public int? MaxNewDownloads { get; set; }
    public string? PlaylistItems { get; set; }
    public PlaylistOrder PlaylistOrder { get; set; }
    public bool BreakOnExisting { get; set; }
    public bool BreakOnReject { get; set; }
    public int? SkipPlaylistAfterErrors { get; set; }
    public bool WritePlaylistMetafiles { get; set; }
    public string? ThrottledRate { get; set; }
    public bool VideoMultistreams { get; set; }
    public bool PreferFreeFormats { get; set; }
    public bool AllowUnplayableFormats { get; set; }
    public bool KeepFullInfoJson { get; set; }
    public bool HlsSplitDiscontinuity { get; set; }
    public bool ForceWriteArchive { get; set; }
    public string? ExtractorArguments { get; set; }
    public CompanionPlacement? ThumbnailPlacement { get; set; }
    public CompanionPlacement? DescriptionPlacement { get; set; }
    public CompanionPlacement? InfoJsonPlacement { get; set; }
    public CompanionPlacement? SubtitlePlacement { get; set; }
    public bool OnlyCustomArguments { get; set; }
    public bool EmbedThumbnail { get; set; }
    public bool EmbedMetadata { get; set; }
    public bool IsBuiltIn { get; set; }
    public bool IsDefault { get; set; }
    public string? OutputTemplate { get; set; }
    public bool RestrictFileNames { get; set; }
    public bool WindowsFileNames { get; set; }
    public int? MaxFileNameLength { get; set; }
    public string? ReplaceCharacters { get; set; }
    public string? ReplaceCharactersWith { get; set; }
    public string? FileTypeTemplates { get; set; }
    public string? FileTypeFolders { get; set; }
    public bool ExactFileTypeNames { get; set; }
    public string? CustomArguments { get; set; }
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
