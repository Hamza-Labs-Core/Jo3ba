using System.Text.Json.Serialization;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Where a file saved with a video (thumbnail, description, video details, subtitles) ends up once the download is
/// done, as Tartube's "move to sub-folder" and "keep" options do.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<CompanionPlacement>))]
public enum CompanionPlacement
{
    /// <summary>Next to the video, named after it.</summary>
    NextToVideo,

    /// <summary>In a sub-folder next to the video (see <see cref="Services.CompanionFilePlacer"/> for the names).</summary>
    SubFolder,

    /// <summary>Used during the download (to embed or read it), then deleted.</summary>
    DeleteAfterDownload
}
