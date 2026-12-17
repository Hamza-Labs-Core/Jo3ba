using System.Text.Json.Serialization;

namespace MakeItOffline.Avalonia.Models;

/// <summary>What plays a video when you click Play, Play All or Shuffle (Settings → General → Playback).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VideoPlayerChoice>))]
public enum VideoPlayerChoice
{
    /// <summary>Jo3ba's own player window. Saves where you stopped and marks videos watched.</summary>
    BuiltIn,

    /// <summary>The app the system opens video files with.</summary>
    SystemDefault,

    /// <summary>A player program the user chose, such as mpv or VLC, with its own arguments.</summary>
    External
}
