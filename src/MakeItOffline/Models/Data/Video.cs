using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// Entity representing a video in the library
/// </summary>
public class Video : ShownItem
{
    public int Id { get; set; }
    public required string Url { get; set; }
    /// <summary>The title shown in the library and searched. The site's title, unless the video was renamed.</summary>
    public required string Title { get; set; }

    /// <summary>
    /// The site's title when the video was renamed in Jo3ba (then <see cref="Title"/> holds the new one); null when it
    /// was not renamed. Metadata refreshes update this one, so a rename is kept.
    /// </summary>
    public string? OriginalTitle { get; set; }

    [NotMapped]
    public bool IsRenamed => OriginalTitle != null;

    /// <summary>"Title on the site: …" when renamed, for a tooltip; null otherwise.</summary>
    [NotMapped]
    public string? TitleOnSiteText => IsRenamed ? Loc.F("Library.TitleOnSite", OriginalTitle) : null;

    /// <summary>The title, and the title on the site when it was renamed.</summary>
    [NotMapped]
    public string TitleTooltip => string.Join('\n', new[] { Title, TitleOnSiteText, OtherTitleText }.OfType<string>());

    /// <summary>
    /// The title the site lists the video with when it is not the one the library has: YouTube videos can have a title
    /// for each language, lists give the English one and downloads the uploader's own. Found by the search too. Added by
    /// SchemaRepair.
    /// </summary>
    public string? OtherTitle { get; set; }

    /// <summary>"Also titled: …" when the site has another title for the video; null otherwise.</summary>
    [NotMapped]
    public string? OtherTitleText => string.IsNullOrEmpty(OtherTitle) ? null : Loc.F("Library.OtherTitle", OtherTitle);

    /// <summary>
    /// What <see cref="OtherTitle"/> should be when a list gives <paramref name="listed"/>. Signs and spaces do not make
    /// another title (file names lose some of them), nor does a longer or shorter one.
    /// </summary>
    internal string? OtherTitleFrom(string? listed)
    {
        static string Letters(string? text) => new((text ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());
        var (own, other) = (Letters(OriginalTitle ?? Title), Letters(listed));
        if (other.Length == 0)
            return OtherTitle;
        return own.Contains(other, StringComparison.OrdinalIgnoreCase) || (own.Length > 0 && other.Contains(own, StringComparison.OrdinalIgnoreCase))
            ? null
            : listed;
    }

    /// <summary>
    /// Stores a title the site reported: in <see cref="OriginalTitle"/> when the video was renamed, so the new name
    /// stays, otherwise in <see cref="Title"/>. Blank titles are ignored.
    /// </summary>
    public void SetTitleFromSite(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return;

        if (IsRenamed)
            OriginalTitle = title;
        else
            Title = title;
    }

    public string? Description { get; set; }
    public string? ThumbnailUrl { get; set; }
    private string? _filePath;

    /// <summary>The downloaded file; null when the video is not downloaded. A new file replaces <see cref="UnlinkedFilePath"/>.</summary>
    public string? FilePath
    {
        get => _filePath;
        set
        {
            _filePath = value;
            // A temporary download goes again, and leaves the entry as it was
            if (string.IsNullOrEmpty(value) || TemporaryEntry != TemporaryEntry.None)
                return;
            UnlinkedFilePath = null;
            MarkedNotDownloadedAt = null;
        }
    }

    /// <summary>
    /// The file the video had when it was marked as not downloaded: it stays on disk, and marking the video as
    /// downloaded links it again. Null otherwise. Added by SchemaRepair.
    /// </summary>
    public string? UnlinkedFilePath { get; set; }

    /// <summary>
    /// When the video was marked as not downloaded, until it has a file or is marked as downloaded: yt-dlp's archive
    /// still lists it, and its next download must not be skipped for that. Added by SchemaRepair.
    /// </summary>
    public DateTime? MarkedNotDownloadedAt { get; set; }

    public string? PartialFilePath { get; set; }  // Path to .part file for resume capability
    public long? FileSizeBytes { get; set; }
    private TimeSpan? _duration;

    /// <summary>How long the video is. Setting it also sets <see cref="DurationSeconds"/>.</summary>
    public TimeSpan? Duration
    {
        get => _duration;
        set
        {
            _duration = value;
            DurationSeconds = ToSeconds(value);
        }
    }

    /// <summary>
    /// <see cref="Duration"/> in whole seconds, so that the Library can filter by length in SQL: a duration is stored
    /// as text, which does not compare correctly past 24 hours.
    /// </summary>
    public int? DurationSeconds { get; set; }

    public string? Format { get; set; }
    public string? Quality { get; set; }

    // Enhanced file metadata paths
    public string? ThumbnailFilePath { get; set; }      // Local thumbnail file path (.webp, .jpg in .thumbs)
    public string? InfoJsonPath { get; set; }           // Path to .info.json file (yt-dlp metadata)
    public string? FileHash { get; set; }               // SHA256 hash of video file for duplicate detection

    /// <summary>
    /// Files saved with the video under a name or in a folder of their own, one full path per line
    /// (see <see cref="MakeItOffline.Avalonia.Data.SeparateFiles"/>). Null when every file is found by the video's name.
    /// </summary>
    public string? SeparateFiles { get; set; }

    /// <summary>
    /// Returns the best available thumbnail path (local file takes priority over URL)
    /// </summary>
    public string? ThumbnailDisplay => !string.IsNullOrEmpty(ThumbnailFilePath) ? ThumbnailFilePath : ThumbnailUrl;

    // Metadata
    public string? Uploader { get; set; }
    private DateTime? _uploadDate;

    /// <summary>When the video came out. Setting it, also to the same date, ends <see cref="UploadDateFromFile"/>.</summary>
    public DateTime? UploadDate
    {
        get => _uploadDate;
        set
        {
            _uploadDate = value;
            UploadDateFromFile = false;
        }
    }

    /// <summary>
    /// <see cref="UploadDate"/> is only the date of the file a scan found, as Tartube takes it when nothing else says when
    /// the video came out. A date from the site or an .info.json replaces it. It is shown and sorted by, but nothing decides
    /// by it (<see cref="KnownUploadDate"/>). Added by SchemaRepair.
    /// </summary>
    public bool UploadDateFromFile { get; set; }

    /// <summary><see cref="UploadDate"/> unless it is only the date of the file.</summary>
    [NotMapped]
    public DateTime? KnownUploadDate => UploadDateFromFile ? null : UploadDate;

    public long? ViewCount { get; set; }

    /// <summary>The youngest age the site allows to watch it (yt-dlp's <c>age_limit</c>, 18 for adults only); null when unknown.</summary>
    public int? AgeLimit { get; set; }

    /// <summary>How big yt-dlp expects the download to be, from the formats a check listed; null when unknown.</summary>
    public long? ExpectedFileSizeBytes { get; set; }
    public long? LikeCount { get; set; }

    // Download tracking
    public DownloadStatus Status { get; set; }
    [NotMapped]
    public bool IsDownloaded => Status == DownloadStatus.Complete;

    // A library item can be marked downloaded without a path, or have an imported file
    // before its status has been reconciled. Neither needs the quick download action.
    [NotMapped]
    public bool ShowDownloadAction => !IsDownloaded && Status != DownloadStatus.Downloading &&
        string.IsNullOrWhiteSpace(FilePath) && !string.IsNullOrWhiteSpace(Url);

    /// <summary>Whether it can be downloaded, or downloaded again, under a file name typed for it: not while it downloads, and not a stream that has not ended.</summary>
    [NotMapped]
    public bool CanDownloadWithName => (IsDownloaded || ShowDownloadAction) && !string.IsNullOrWhiteSpace(Url) && !IsWaitingLivestream;

    public DateTime CreatedAt { get; set; }
    public DateTime? DownloadedAt { get; set; }

    /// <summary>When a check found this video and added it to the library; null for videos added another way. The Recent
    /// view shows it like Tartube's Recent Videos folder does.</summary>
    public DateTime? FoundAt { get; set; }

    /// <summary>
    /// When Jo3ba got a file that was downloaded earlier (<see cref="DownloadedAt"/>), as an import does: auto-delete
    /// counts from here, never from the old date. Null when both are the same. Added by SchemaRepair.
    /// </summary>
    public DateTime? FileAddedAt { get; set; }

    /// <summary>
    /// When Tartube's marks were taken over. Another import leaves the marks alone, so one that was taken off in Jo3ba
    /// does not come back. Added by SchemaRepair.
    /// </summary>
    public DateTime? TartubeMarksAt { get; set; }
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// What went wrong on the side of its last download (a missing subtitle or thumbnail, an error yt-dlp printed);
    /// null when it went without. A later download replaces it.
    /// </summary>
    public string? WarningMessage { get; set; }

    /// <summary>Whether its row shows the error and warning marker.</summary>
    [NotMapped]
    public bool HasErrorsOrWarnings => !string.IsNullOrWhiteSpace(ErrorMessage) || !string.IsNullOrWhiteSpace(WarningMessage);

    /// <summary>Its error and warnings, for the marker's tooltip and its details.</summary>
    [NotMapped]
    public string? ErrorsAndWarningsText => HasErrorsOrWarnings
        ? Loc.Join("\n\n", new[] { ErrorMessage, WarningMessage }.Where(t => !string.IsNullOrWhiteSpace(t)).Select(Loc.Shown))
        : null;

    // Livestreams: what the last check or the livestream watcher saw
    public VideoLiveStatus LiveStatus { get; set; }
    /// <summary>When an upcoming stream is scheduled to start (UTC).</summary>
    public DateTime? LiveStartsAt { get; set; }
    /// <summary>When <see cref="LiveStatus"/> last changed (UTC).</summary>
    public DateTime? LiveStatusChangedAt { get; set; }
    public LiveRecordingState LiveRecording { get; set; }

    /// <summary>Null follows the global livestream alarm setting.</summary>
    public bool? LiveAlarmOverride { get; set; }

    /// <summary>Notify when this stream starts; null follows the settings. This and the next three are set only by
    /// <see cref="Data.Repositories.IVideoRepository.SetLivestreamActionsAsync"/>.</summary>
    public bool? LiveNotifyOverride { get; set; }

    /// <summary>Open this stream in the browser when it starts; null follows the settings.</summary>
    public bool? LiveOpenOverride { get; set; }

    /// <summary>Record this stream when it starts; null follows the settings.</summary>
    public bool? LiveRecordOverride { get; set; }

    /// <summary>Download the finished video when this stream ends; null follows the settings.</summary>
    public bool? LiveDownloadOverride { get; set; }

    /// <summary>
    /// "Not a livestream" was chosen for it: checks and the watcher no longer take it for a stream, whatever the site says.
    /// </summary>
    public bool IsLiveStatusCorrected { get; set; }

    [NotMapped]
    public bool IsUpcoming => LiveStatus == VideoLiveStatus.Upcoming;

    /// <summary>An upcoming or live stream, or an ended one the site is still processing.</summary>
    [NotMapped]
    public bool IsWatchedLivestream => LiveStatus is VideoLiveStatus.Upcoming or VideoLiveStatus.Live or VideoLiveStatus.PostLive;

    /// <summary>Whether its menu has the Livestream part.</summary>
    [NotMapped]
    public bool HasLivestreamMenu => IsWatchedLivestream || HasUnfinishedRecording || IsLiveStatusCorrected;

    /// <summary>Its own choices for when it starts and ends.</summary>
    [NotMapped]
    public LivestreamActions LiveActions =>
        new(LiveNotifyOverride, LiveAlarmOverride, LiveOpenOverride, LiveRecordOverride, LiveDownloadOverride);

    /// <summary>A recording that stopped early and left an unfinished file, which "Finish recording" can keep.</summary>
    [NotMapped]
    public bool HasUnfinishedRecording => LiveRecording != LiveRecordingState.None && LiveRecording != LiveRecordingState.Complete &&
        !IsDownloaded && !string.IsNullOrEmpty(PartialFilePath);

    /// <summary>"Upcoming · starts Tue 18:00", "● Live" or "Was live"; null for an ordinary video.</summary>
    [NotMapped]
    public string? LiveBadge => Services.LiveStatusText.Badge(LiveStatus, LiveStartsAt);

    /// <summary>An upcoming or live stream, which a normal download cannot save yet.</summary>
    [NotMapped]
    public bool IsWaitingLivestream => LiveStatus is VideoLiveStatus.Upcoming or VideoLiveStatus.Live;

    // Choose playback from the stored path without probing a potentially disconnected drive on the UI thread.
    [NotMapped]
    public bool PlayOnline => string.IsNullOrWhiteSpace(FilePath) && Services.DownloadAndWatch.CanWatch(this);

    [NotMapped]
    public bool CanPlay => !string.IsNullOrWhiteSpace(FilePath) || (PlayOnline && !IsUpcoming);

    [NotMapped]
    public string PlayMenuLabel => Loc.T(PlayOnline ? "Action.PlayOnline" : "Action.Play");

    [NotMapped]
    public string PlayTip => Loc.T(PlayOnline ? "Action.PlayOnline" : "Action.PlayVideo");

    [NotMapped]
    public string PlaybackLabel => Loc.T(PlayOnline ? "Action.PlayOnline" : "Action.PlayOffline");

    // Favorites
    public bool IsFavorite { get; set; } = false;
    public DateTime? FavoriteChangedAt { get; set; }

    /// <summary>"Mark as favourite", or "Remove from favourites" when it is one.</summary>
    [NotMapped]
    public string FavoriteMenuHeader => Services.Loc.T(IsFavorite ? "Common.RemoveFromFavourites" : "Common.MarkAsFavourite");

    // Archive status
    public bool IsArchived { get; set; } = false;
    public DateTime? ArchivedAt { get; set; }
    public string? ArchivePath { get; set; }

    /// <summary>
    /// In the Temporary folder (Tartube: Temporary Videos): when Jo3ba closes the video leaves the library and its
    /// files in the Temporary folder are deleted, unless Settings turns that off. Added by SchemaRepair.
    /// </summary>
    public bool IsTemporary { get; set; }

    /// <summary>
    /// What stays of a temporary video when the Temporary folder is emptied: nothing, or the entry it had in the library
    /// before its temporary download. Added by SchemaRepair.
    /// </summary>
    public TemporaryEntry TemporaryEntry { get; set; }

    /// <summary>Not downloaded, with an address: "Download temporarily" can be chosen for it.</summary>
    [NotMapped]
    public bool CanDownloadTemporarily => !IsTemporary && (IsFileRemoved || !IsDownloaded && string.IsNullOrEmpty(FilePath)) && Status != DownloadStatus.Downloading &&
        !IsWaitingLivestream && Services.DownloadAndWatch.CanWatch(this);

    // States the user tracks, like Tartube's new, waiting and bookmark marks. Independent of the download status.

    /// <summary>Downloaded and not played since. Cleared by saved progress, Mark watched or Mark as not new.</summary>
    public bool IsNew { get; set; }
    public DateTime? NewSince { get; set; }

    /// <summary>In the watch-later list (Tartube: waiting). Never queues a download; watching removes it.</summary>
    public bool IsWatchLater { get; set; }
    public DateTime? WatchLaterSince { get; set; }

    /// <summary>Bookmarked to find again (Tartube: bookmark). Watching keeps it.</summary>
    public bool IsBookmarked { get; set; }
    public DateTime? BookmarkedAt { get; set; }

    /// <summary>
    /// When auto-delete removed the video's files, or a scan found its file gone. The row stays (Status Complete) so a channel check does not find
    /// the video again; the Library shows it as removed with Download again.
    /// </summary>
    public DateTime? FileRemovedAt { get; set; }

    /// <summary>The files were removed by auto-delete.</summary>
    [NotMapped]
    public bool IsFileRemoved => FileRemovedAt != null;

    /// <summary>
    /// True when the video was removed/made private online by its uploader or its downloaded file is missing on disk.
    /// </summary>
    public bool IsMissing { get; set; }
    public DateTime? MissingDetectedAt { get; set; }
    public string? MissingReason { get; set; }

    /// <summary>
    /// The video this one was cut from, when it is a clip made with Create clips (Tartube's Video Clips folder); null
    /// for an ordinary video. A plain number, not a link: a clip stays when its video is removed. Added by SchemaRepair.
    /// </summary>
    public int? ClipOfVideoId { get; set; }

    /// <summary>A clip cut from another video, shown in the Video clips view.</summary>
    [NotMapped]
    public bool IsClip => ClipOfVideoId != null;

    /// <summary>
    /// The video's timestamps (chapters) as edited in Timestamps…, stored as JSON by <see cref="Services.VideoTimestamps"/>;
    /// null when they were never saved, then they are read from the .info.json or the description. Added by SchemaRepair.
    /// </summary>
    public string? Timestamps { get; set; }

    /// <summary>
    /// The parts to cut out, as saved in Remove slices… (Tartube's <c>slice_list</c>), stored like
    /// <see cref="Timestamps"/>; null for none. Forgotten once they are cut out. Added by SchemaRepair.
    /// </summary>
    public string? Slices { get; set; }

    // Download options
    public string? VpnRoute { get; set; }

    public bool DontCheck { get; set; }
    public bool DontDownload { get; set; }

    /// <summary>"Always simulate": its downloads only fetch its details. Added by SchemaRepair.</summary>
    public bool AlwaysSimulate { get; set; }

    /// <summary>
    /// An older video found when checks began to read whole lists (<see cref="Services.OlderVideoHold"/>): automatic
    /// downloads leave it alone, and it can be downloaded by hand. Added by SchemaRepair.
    /// </summary>
    public bool IsHeldOlderVideo { get; set; }

    /// <summary>
    /// About when the site published the video, from a check's quick list. Used to sort a video whose exact
    /// <see cref="UploadDate"/> is not known yet, and never shown as its upload date. Added by SchemaRepair.
    /// </summary>
    public DateTime? ListedDate { get; set; }

    /// <summary>
    /// Its place in its channel's list on the site: higher is newer (<see cref="Services.ChannelListOrder"/>).
    /// Orders videos that have the same date or none. Added by SchemaRepair.
    /// </summary>
    public long? ListRank { get; set; }

    /// <summary>
    /// When the video's comments were last read into the database, also when it had none. Checks do not ask for them
    /// again (<see cref="Data.Repositories.IVideoRepository.AreCommentsReadAsync"/>). Added by SchemaRepair.
    /// </summary>
    public DateTime? CommentsReadAt { get; set; }

    // Applies only to this check. Moving the video or changing a parent must not set its own switch.
    [NotMapped] internal bool FolderBlocksDownload { get; set; }

    /// <summary>"Always simulate" counts for it and its details are here already, so an automatic download has nothing to do. Only for this check.</summary>
    [NotMapped] internal bool HasOnlyDetailsToGet { get; set; }

    /// <summary>Set on a video that a check found but that is in no library row: its source adds no videos (<see cref="Services.UnlistedDownloads"/>).</summary>
    [NotMapped] internal Models.UnlistedSource? Unlisted { get; set; }
    [NotMapped] internal bool SkipAutomaticDownload => DontDownload || FolderBlocksDownload || IsHeldOlderVideo || HasOnlyDetailsToGet;
    public int? DownloadProfileId { get; set; }
    public DownloadProfile? DownloadProfile { get; set; }

    // Relationships
    public int? ChannelId { get; set; }
    public Channel? Channel { get; set; }
    public int? FolderId { get; set; }
    public Folder? Folder { get; set; }
    public ICollection<PlaylistVideo> PlaylistVideos { get; set; } = new List<PlaylistVideo>();
    public ICollection<Tag> Tags { get; set; } = new List<Tag>();
    public ICollection<SubtitleFile> SubtitleFiles { get; set; } = new List<SubtitleFile>();
    public ICollection<Collection> Collections { get; set; } = new List<Collection>();

    /// <summary>
    /// Whether the video is marked watched. Shown in the Library; kept in <see cref="WatchHistory"/>, not in this table.
    /// </summary>
    [NotMapped]
    public bool IsWatched { get; set; }

    /// <summary>
    /// How much of the video was played (0-100). Shown in the Library; kept in <see cref="WatchHistory"/>.
    /// </summary>
    [NotMapped]
    public double WatchPercent { get; set; }

    /// <summary>Started but not finished: shown as a progress bar.</summary>
    public bool IsPartlyWatched => !IsWatched && WatchPercent > 0 && WatchPercent < 90;

    /// <summary>Whole seconds of a duration; none for no duration or a negative one.</summary>
    public static int? ToSeconds(TimeSpan? duration) => duration is { } d && d >= TimeSpan.Zero
        ? (int)Math.Min(int.MaxValue, Math.Floor(d.TotalSeconds))
        : null;
}

/// <summary>The library entry a temporary video leaves behind (<see cref="Video.TemporaryEntry"/>).</summary>
public enum TemporaryEntry
{
    /// <summary>None: the video leaves the library with the Temporary folder.</summary>
    None,

    /// <summary>It was listed and not downloaded, and is so again.</summary>
    NotDownloaded,

    /// <summary>Its file had been removed, and it is shown so again.</summary>
    FileRemoved
}

/// <summary>
/// Download status enum for database entities
/// </summary>
public enum DownloadStatus
{
    Queued,
    Downloading,
    Complete,
    Failed,
    Cancelled,
    Paused
}
