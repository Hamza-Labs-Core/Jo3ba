using System;
using System.Collections.Generic;
using System.IO;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// A file name chosen for one download in Add Download (Tartube's "Download with name..."). It follows the rules of
/// renaming a video (<see cref="LibraryRename.FileNameProblem"/>), so it works on every system; the extension comes
/// from yt-dlp, and one typed by habit ("Talk.mp4") is left out.
/// </summary>
public static class ChosenFileName
{
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".webm", ".mov", ".avi", ".flv", ".m4v", ".3gp",
        ".m4a", ".mp3", ".opus", ".ogg", ".wav", ".aac", ".flac"
    };

    internal static bool IsMediaExtension(string extension) => MediaExtensions.Contains(extension);

    /// <summary>The name without spaces around it and without a media extension; null when nothing was typed.</summary>
    public static string? Normalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var trimmed = name.Trim();
        var extension = Path.GetExtension(trimmed);
        if (extension.Length > 0 && MediaExtensions.Contains(extension) && trimmed.Length > extension.Length)
            trimmed = trimmed[..^extension.Length].TrimEnd();
        return trimmed;
    }

    /// <summary>Why <paramref name="name"/> cannot name the file, or null when it can (empty is allowed: the usual name).</summary>
    public static string? Validate(string? name)
    {
        var normalized = Normalize(name);
        if (normalized == null)
            return null;
        if (LibraryRename.FileNameProblem(normalized) is { } problem)
            return problem;
        return normalized.Contains("..", StringComparison.Ordinal) ? Loc.T("FileNames.TemplateHasDotDot") : null;
    }

    /// <summary>
    /// The file-name rules that give the file this name: a template of the name with "%" written as "%%" (so yt-dlp
    /// takes it as text) and the extension yt-dlp chooses. Null when the name is empty or cannot be used.
    /// </summary>
    public static FileNameRules? Rules(string? name)
    {
        if (Validate(name) != null)
            return null;
        var normalized = Normalize(name);
        return normalized == null
            ? null
            : new FileNameRules { Template = normalized.Replace("%", "%%", StringComparison.Ordinal) + ".%(ext)s" };
    }
}
