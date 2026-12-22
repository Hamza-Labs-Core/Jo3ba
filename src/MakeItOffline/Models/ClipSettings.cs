using System.Text.Json.Serialization;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// How the files of clips are named (Tartube: <c>split_video_name_mode</c>). Tartube's "original title" alone is the
/// same as with the number there, so it is not a choice of its own.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClipNameFormat>))]
public enum ClipNameFormat
{
    /// <summary><c>01 Intro</c></summary>
    NumberTitle,

    /// <summary><c>01</c></summary>
    Number,

    /// <summary><c>Intro</c></summary>
    Title,

    /// <summary><c>Intro 01</c></summary>
    TitleNumber,

    /// <summary><c>My video 01</c></summary>
    VideoNumber,

    /// <summary><c>My video Intro</c></summary>
    VideoTitle,

    /// <summary><c>My video 01 Intro</c></summary>
    VideoNumberTitle,

    /// <summary><c>My video Intro 01</c></summary>
    VideoTitleNumber
}

/// <summary>Where clips are saved (Tartube: <c>split_video_clips_dir_flag</c> and <c>split_video_subdir_flag</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClipDestination>))]
public enum ClipDestination
{
    /// <summary>A folder beside the video, <c>My video - clips</c>.</summary>
    FolderBesideVideo,

    /// <summary>The video's own folder.</summary>
    WithVideo,

    /// <summary>The <c>Video clips</c> folder of the download folder.</summary>
    ClipsFolder,

    /// <summary>A folder for each video in the <c>Video clips</c> folder.</summary>
    ClipsFolderPerVideo
}

/// <summary>Clips cut from downloaded videos: Settings → Library &amp; storage → Clips.</summary>
public sealed class ClipSettings
{
    public ClipNameFormat NameFormat { get; set; } = ClipNameFormat.NumberTitle;

    public ClipDestination Destination { get; set; } = ClipDestination.FolderBesideVideo;

    /// <summary>The title of a clip that has none (<c>split_video_custom_title</c>); empty uses the video's title and the times.</summary>
    public string? UntitledName { get; set; }

    /// <summary>Re-encode for cuts at the exact times: how the cutting windows start, and what custom downloads use.</summary>
    public bool ExactCuts { get; set; }

    /// <summary>Open the folder once Create clips is done. Not for clips that a custom download makes.</summary>
    public bool OpenFolder { get; set; }
}
