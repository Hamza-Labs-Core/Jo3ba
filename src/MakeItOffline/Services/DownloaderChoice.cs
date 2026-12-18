using System;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Which downloader programs Jo3ba can run. Every download uses options only yt-dlp has (<c>--print</c>,
/// <c>--force-overwrites</c>, <c>--progress-template</c>, <c>--remux-video</c>, SponsorBlock, sections and more), so
/// youtube-dl and yt-dlc, which stopped before them, cannot run its downloads. Tartube offers them; Jo3ba offers yt-dlp
/// builds only and says so where the program is chosen and when a download would start.
/// </summary>
public static class DownloaderChoice
{
    /// <summary>
    /// Program names that are not yt-dlp: youtube-dl and yt-dlc, with or without an extension or a folder.
    /// </summary>
    private static readonly string[] Unsupported = ["youtube-dl", "youtube_dl", "yt-dlc", "yt_dlc", "youtube-dlc", "youtube_dlc"];

    /// <summary>
    /// Whether <paramref name="program"/> (a name on the PATH or a path) is youtube-dl or yt-dlc. A bare name or path
    /// of yt-dlp (yt-dlp, yt-dlp_x86, yt-dlp_linux, a renamed copy) counts as yt-dlp.
    /// </summary>
    public static bool IsUnsupported(string? program)
    {
        if (string.IsNullOrWhiteSpace(program))
            return false;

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

        foreach (var unsupported in Unsupported)
        {
            if (name.Equals(unsupported, StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith(unsupported + "_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith(unsupported + "-", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>What is wrong with choosing <paramref name="program"/>, or null when Jo3ba can run it.</summary>
    public static string? Problem(string? program) =>
        IsUnsupported(program) ? Loc.T("Settings.Tools.OnlyYtDlpCanRun") : null;
}
