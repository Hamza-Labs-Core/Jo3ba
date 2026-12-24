using System;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// What <see cref="CustomDownloadLeftOut"/> is for videos of the library, for one without a library row: known by its
/// address. Table added by SchemaRepair.
/// </summary>
public class UnlistedLeftOut
{
    /// <summary><see cref="CustomDownload.Id"/> of the custom download in Settings.</summary>
    public string CustomDownloadId { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;

    /// <summary>The filters that left it out (<see cref="Services.CustomDownloads.FilterKey"/>).</summary>
    public string Filters { get; set; } = string.Empty;

    /// <summary>Whether the reason can pass (subtitles can be added, a stream can end): a later run looks again.</summary>
    public bool LookAgain { get; set; }

    /// <summary>When it was left out, in UTC.</summary>
    public DateTime LeftOutAt { get; set; }
}
