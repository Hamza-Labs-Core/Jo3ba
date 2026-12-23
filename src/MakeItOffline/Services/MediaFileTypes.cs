using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The extensions of finished video and audio files: all of Tartube's (<c>formats.VIDEO_FORMAT_LIST</c> and
/// <c>AUDIO_FORMAT_LIST</c>), and the other video types Jo3ba's file scan knows. Most common first.
/// </summary>
public static class MediaFileTypes
{
    public static IReadOnlyList<string> Video { get; } =
        [".mp4", ".webm", ".mkv", ".avi", ".flv", ".ogg", ".3gp", ".mov", ".m4v", ".wmv", ".ogv"];

    public static IReadOnlyList<string> Audio { get; } =
        [".mp3", ".m4a", ".opus", ".flac", ".wav", ".aac", ".vorbis"];

    public static IReadOnlyList<string> All { get; } = [.. Video, .. Audio];

    private static readonly HashSet<string> Known = new(All, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the file name has a video or audio extension.</summary>
    public static bool IsMedia(string file) => Known.Contains(Path.GetExtension(file));
}
