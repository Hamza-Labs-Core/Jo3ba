using System;
using System.Linq;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Which kind of downloader a program is (DL24). yt-dlp is what Jo3ba is made for. youtube-dl and its forks run too, as in
/// Tartube: what youtube-dl does not know is left out or put in its words (<see cref="YoutubeDlOptions"/>), unless
/// <see cref="AppSettings.FilterYtDlpOptions"/> is off.
/// </summary>
public static class DownloaderChoice
{
    /// <summary>Program names of youtube-dl and yt-dlc, which are known to lack yt-dlp's options, the longer ones of a kind first.</summary>
    private static readonly string[] YoutubeDlNames = ["youtube-dlc", "youtube_dlc", "youtube-dl", "youtube_dl", "yt-dlc", "yt_dlc"];

    /// <summary>
    /// Whether <paramref name="program"/> (a name on the PATH or a path) is youtube-dl or another fork than yt-dlp. Its name
    /// tells: one with "yt-dlp" in it (yt-dlp_x86, yt-dlp_linux, ytdlp-nightly) is yt-dlp, and so is one in a folder with such
    /// a name (yt-dlp\main.exe) unless its own name says youtube-dl. Every other one is a fork.
    /// </summary>
    public static bool IsYoutubeDl(string? program) => ForkName(program) != null;

    /// <summary>
    /// Whether <paramref name="program"/> gets only the options youtube-dl has: any downloader but yt-dlp, unless Settings
    /// give those yt-dlp's own options too (Tartube's <c>ytdlp_filter_options_flag</c>).
    /// </summary>
    public static bool IsFiltered(string? program, AppSettings? settings) =>
        settings?.FilterYtDlpOptions != false && IsYoutubeDl(program);

    /// <summary><see cref="IsFiltered(string?, AppSettings?)"/> for the program in Settings.</summary>
    public static bool IsFiltered(AppSettings? settings) => IsFiltered(settings?.YtDlpPath, settings);

    /// <summary>The downloader's name for the user: "yt-dlp", "youtube-dl", "yt-dlc" or the name of another fork.</summary>
    public static string Name(string? program) => ForkName(program) ?? "yt-dlp";

    /// <summary>What to know about the chosen program, or null when it gets every option.</summary>
    public static string? Note(string? program, AppSettings? settings = null)
    {
        if (!IsFiltered(program, settings))
            return null;
        var name = Name(program);
        return Loc.F(IsKnown(name) ? "Settings.Tools.YoutubeDlNote" : "Settings.Tools.OtherForkNote", name);
    }

    /// <summary>
    /// Whether <paramref name="program"/> counts as another fork only since every unknown name does. Up to 1.0.0-beta.34 it
    /// got yt-dlp's own options, and it may be a renamed yt-dlp (<see cref="SettingsService"/>).
    /// </summary>
    public static bool WasYtDlpBefore(string? program) => ForkName(program) is { } name && !IsKnown(name);

    private static bool IsKnown(string name) => YoutubeDlNames.Contains(name);

    private static string? ForkName(string? program)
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
                return known.Replace('_', '-');
        }

        // "yt-dlp", "yt_dlp" and "ytdlp" are written alike
        var letters = Letters(name);
        var folders = path.Split('/', '\\');
        if (letters.Length == 0 || letters.Contains("ytdlp", StringComparison.OrdinalIgnoreCase) ||
            (folders.Length > 1 && Letters(folders[^2]).Contains("ytdlp", StringComparison.OrdinalIgnoreCase) &&
             !letters.Contains("youtubedl", StringComparison.OrdinalIgnoreCase)))
            return null;
        return name;
    }

    private static string Letters(string name) => string.Concat(name.Where(char.IsLetterOrDigit));
}
