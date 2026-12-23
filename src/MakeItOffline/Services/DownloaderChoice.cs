using System;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Which kind of downloader a program is (DL24). yt-dlp is what Jo3ba is made for. youtube-dl and yt-dlc run too, as in
/// Tartube: what they do not know is left out or put in their words (<see cref="YoutubeDlOptions"/>).
/// </summary>
public static class DownloaderChoice
{
    /// <summary>Program names of youtube-dl and yt-dlc, the longer ones of a kind first.</summary>
    private static readonly string[] YoutubeDlNames = ["youtube-dlc", "youtube_dlc", "youtube-dl", "youtube_dl", "yt-dlc", "yt_dlc"];

    /// <summary>
    /// Whether <paramref name="program"/> (a name on the PATH or a path) is youtube-dl or yt-dlc, which lack yt-dlp's
    /// own options. Anything else (yt-dlp, yt-dlp_x86, yt-dlp_linux, a renamed copy) counts as yt-dlp.
    /// </summary>
    public static bool IsYoutubeDl(string? program) => YoutubeDlName(program) != null;

    /// <summary>The downloader's name for the user: "youtube-dl", "yt-dlc", or "yt-dlp".</summary>
    public static string Name(string? program) => YoutubeDlName(program)?.Replace('_', '-') ?? "yt-dlp";

    /// <summary>What to know about choosing <paramref name="program"/>, or null for yt-dlp.</summary>
    public static string? Note(string? program) =>
        IsYoutubeDl(program) ? Loc.F("Settings.Tools.YoutubeDlNote", Name(program)) : null;

    private static string? YoutubeDlName(string? program)
    {
        if (string.IsNullOrWhiteSpace(program))
            return null;

        // Either slash, so a Windows path is read the same on every system
        var path = program.Trim().Trim('"').TrimEnd('/', '\\');
        var name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
        foreach (var extension in new[] { ".exe", ".cmd", ".bat", ".py", ".sh" })
        {
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^extension.Length];
                break;
            }
        }

        foreach (var known in YoutubeDlNames)
        {
            if (name.Equals(known, StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith(known + "_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith(known + "-", StringComparison.OrdinalIgnoreCase))
                return known;
        }

        return null;
    }
}
