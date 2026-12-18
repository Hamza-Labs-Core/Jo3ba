using System.Text.Json.Serialization;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Settings → Downloads → "Audio tracks": which audio tracks go into a downloaded video when the site offers it in
/// several languages (Tartube issue 773; yt-dlp's <c>--audio-multistreams</c>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<AudioTrackChoice>))]
public enum AudioTrackChoice
{
    /// <summary>One track, the one yt-dlp picks (as before the setting).</summary>
    Best,

    /// <summary>The best track of every language, all in the video file.</summary>
    All,

    /// <summary>The best track of each language in <see cref="DownloadSettings.AudioLanguages"/>, in that order.</summary>
    Languages
}
