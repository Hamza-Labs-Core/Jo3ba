using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Names of recordings kept beside the finished video of a stream.
/// </summary>
public static partial class LiveRecordingFiles
{
    /// <summary>What is added to the video's name: "Talk (live recording).ts" goes with "Talk.mp4".</summary>
    public const string Suffix = " (live recording)";

    /// <summary>The name a recording is kept under beside the finished video, in the same folder.</summary>
    public static string AsideName(string recording)
    {
        var folder = Path.GetDirectoryName(recording) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(recording);
        var extension = Path.GetExtension(recording);
        var aside = Path.Combine(folder, name + Suffix + extension);
        for (var i = 2; File.Exists(aside); i++)
            aside = Path.Combine(folder, $"{name}{Suffix} {i}{extension}");
        return aside;
    }

    /// <summary>The video name a kept recording belongs to ("Talk (live recording)" → "Talk"), or null.</summary>
    public static string? OwnerName(string nameWithoutExtension)
    {
        var index = nameWithoutExtension.LastIndexOf(Suffix, StringComparison.OrdinalIgnoreCase);
        return index > 0 ? nameWithoutExtension[..index] : null;
    }

    /// <summary>
    /// The unfinished files of one recording: <paramref name="partialFile"/> and those beside it for the other formats
    /// ("Talk.f299.mp4.part" and "Talk.f140.m4a.part"). Only files that exist.
    /// </summary>
    public static IReadOnlyList<string> PartsOf(string partialFile)
    {
        var folder = Path.GetDirectoryName(partialFile);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            return [];

        var name = PartEnding().Replace(Path.GetFileName(partialFile), string.Empty);
        return Directory.EnumerateFiles(folder)
            .Where(file => Path.GetFileName(file) is var other && (Path.GetFullPath(file) == Path.GetFullPath(partialFile) ||
                (PartEnding().Match(other) is { Success: true } ending && other[..ending.Index] == name)))
            .ToList();
    }

    /// <summary>What yt-dlp adds to the name of an unfinished file: ".mp4.part", ".f299.mp4.part" or ".f299.mp4".</summary>
    [GeneratedRegex(@"(?:(?:\.f[\w-]+)?\.\w+\.part|\.f\d[\w-]*\.\w+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PartEnding();
}
