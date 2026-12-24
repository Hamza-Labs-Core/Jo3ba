using System;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// A video that a custom download left out when it read the video's details, so that its next runs do not read them
/// again. It counts only while the custom download has the same filters and the video the same livestream status.
/// Table added by SchemaRepair.
/// </summary>
public class CustomDownloadLeftOut
{
    /// <summary><see cref="CustomDownload.Id"/> of the custom download in Settings.</summary>
    public string CustomDownloadId { get; set; } = string.Empty;
    public int VideoId { get; set; }
    public Video? Video { get; set; }

    /// <summary>The filters that left it out (<see cref="Services.CustomDownloads.FilterKey"/>).</summary>
    public string Filters { get; set; } = string.Empty;

    /// <summary>The video's livestream status in the library then.</summary>
    public VideoLiveStatus LiveStatus { get; set; }

    /// <summary>Whether the reason can pass (subtitles can be added, a stream can end): a later run looks again.</summary>
    public bool LookAgain { get; set; }

    /// <summary>When it was left out, in UTC.</summary>
    public DateTime LeftOutAt { get; set; }
}
