using System;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// Database entity for persisted download queue items
/// </summary>
public class DownloadQueueItem
{
    public int Id { get; set; }
    public Guid QueueId { get; set; }
    public string Url { get; set; } = string.Empty;
    public string? VpnRoute { get; set; }

    /// <summary>The download profile chosen when it was added; null follows Settings. Added by SchemaRepair.</summary>
    public int? ProfileId { get; set; }

    /// <summary>Optional yt-dlp <c>--download-sections</c> range (e.g. <c>*01:30-03:00</c>). Added by SchemaRepair.</summary>
    public string? DownloadSections { get; set; }

    /// <summary>The file name chosen for this download, without extension; null names it as usual. Added by SchemaRepair.</summary>
    public string? FileName { get; set; }
    public bool SkipLibrary { get; set; }
    public string? SaveFolder { get; set; }

    /// <summary>The channel it was found in, which adds no videos to the library (<see cref="UnlistedSource"/>). Added by SchemaRepair.</summary>
    public int? UnlistedChannelId { get; set; }

    /// <summary>The playlist it was found in, which adds no videos to the library. Added by SchemaRepair.</summary>
    public int? UnlistedPlaylistId { get; set; }

    /// <summary>Its place in that list; 0 for every other download. Added by SchemaRepair.</summary>
    public int UnlistedPosition { get; set; }

    /// <summary>Downloaded into the Temporary folder, emptied when the app closes. Added by SchemaRepair.</summary>
    public bool IsTemporary { get; set; }

    /// <summary>The yt-dlp <c>-f</c> picked or typed for this download in Add Download; null follows the profile. Added by SchemaRepair.</summary>
    public string? FormatSelector { get; set; }

    /// <summary>Subtitle languages picked in Add Download (comma-separated); null follows the profile. Added by SchemaRepair.</summary>
    public string? SubtitleLanguages { get; set; }

    /// <summary>Whether a picked subtitle language is auto-generated, so auto subtitles are asked for. Added by SchemaRepair.</summary>
    public bool AutoSubtitles { get; set; }

    /// <summary>The custom download that queued it (its id in Settings); null for any other download. Added by SchemaRepair.</summary>
    public string? CustomDownloadId { get; set; }

    /// <summary>Downloads a library video again, in place of its old copy. Added by SchemaRepair.</summary>
    public bool IsRedownload { get; set; }

    /// <summary>Only puts the video in the library with its details, and downloads nothing. Added by SchemaRepair.</summary>
    public bool CheckOnly { get; set; }

    /// <summary>The library folder the video goes in when it is added to the library; null for none. Added by SchemaRepair.</summary>
    public int? LibraryFolderId { get; set; }

    /// <summary>Its own speed limit in KB/s (a schedule's), instead of Settings'; null follows Settings. Added by SchemaRepair.</summary>
    public int? SpeedLimitKbps { get; set; }

    /// <summary>The batch it was queued in, see <see cref="DownloadBatchState"/>; null for a single download. Added by SchemaRepair.</summary>
    public Guid? BatchId { get; set; }
    public string? OutputFilePath { get; set; }
    public string? Title { get; set; }
    public string? ThumbnailUrl { get; set; }
    public DownloadStatus Status { get; set; }
    public DownloadPriority Priority { get; set; }
    public int RetryCount { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTime QueuedDate { get; set; }
    public DateTime? StartedDate { get; set; }
    public DateTime? CompletedDate { get; set; }
    public long? FileSizeBytes { get; set; }
    public int? VideoId { get; set; }
    public Video? Video { get; set; }

    // Queue ordering
    public int QueuePosition { get; set; }

    /// <summary>Records a livestream instead of downloading a finished video.</summary>
    public bool IsLiveRecording { get; set; }

    /// <summary>Why no file was downloaded: "Always simulate" is on and the video was only checked. Null for every other row.</summary>
    public string? CheckedOnlyReason { get; set; }
}

/// <summary>
/// Download priority levels for queue management
/// </summary>
public enum DownloadPriority
{
    Low = 0,
    Normal = 1,
    High = 2
}
