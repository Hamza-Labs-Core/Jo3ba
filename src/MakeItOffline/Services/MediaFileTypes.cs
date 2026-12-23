using System;
using System.Collections.Generic;
using System.IO;

namespace MakeItOffline.Avalonia.Services;

/// <summary>The kinds of file a scan takes for a video or an audio download: Tartube's formats, and others in use.</summary>
public static class MediaFileTypes
{
    public static readonly HashSet<string> Video = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".mkv", ".avi", ".mov", ".flv", ".m4v", ".wmv", ".3gp", ".ogv"
    };

    /// <summary>Tartube lists .ogg with the video formats; sites use it for audio.</summary>
    public static readonly HashSet<string> Audio = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".m4a", ".opus", ".ogg", ".flac", ".wav", ".aac", ".vorbis", ".mka"
    };

    public static readonly HashSet<string> All = new([.. Video, .. Audio], StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the file name has a video or audio extension.</summary>
    public static bool IsMedia(string file) => All.Contains(Path.GetExtension(file));
}
