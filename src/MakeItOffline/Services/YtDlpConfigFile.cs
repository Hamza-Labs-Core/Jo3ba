using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// yt-dlp's own config file. Jo3ba runs yt-dlp with <c>--ignore-config</c> (YoutubeDLSharp's choice), so the file is
/// read only when Settings asks for it, by naming it with <c>--config-locations</c>.
/// </summary>
public static class YtDlpConfigFile
{
    /// <summary>
    /// The places yt-dlp looks for a user's config file, in its order: the XDG config folder (~/.config), %APPDATA%
    /// and the home folder.
    /// </summary>
    public static IReadOnlyList<string> Candidates(string? xdgConfigHome, string? appData, string? home)
    {
        var places = new List<string>();
        void Add(string? folder, params string[] names)
        {
            if (string.IsNullOrWhiteSpace(folder))
                return;
            places.AddRange(names.Select(name => Path.Combine(folder, name)));
        }

        var xdg = string.IsNullOrWhiteSpace(xdgConfigHome) && !string.IsNullOrWhiteSpace(home) ? Path.Combine(home, ".config") : xdgConfigHome;
        Add(xdg, "yt-dlp.conf", Path.Combine("yt-dlp", "config"), Path.Combine("yt-dlp", "config.txt"));
        Add(appData, "yt-dlp.conf", Path.Combine("yt-dlp", "config"), Path.Combine("yt-dlp", "config.txt"));
        Add(home, "yt-dlp.conf", "yt-dlp.conf.txt", Path.Combine(".yt-dlp", "config"), Path.Combine(".yt-dlp", "config.txt"));
        return places;
    }

    /// <summary>The first config file yt-dlp would read for this user, or null when there is none.</summary>
    public static string? FindDefault(Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        return Candidates(
                Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            .FirstOrDefault(fileExists);
    }

    /// <summary>
    /// The config file to read: the one chosen, else the usual one. Null when neither exists, so nothing is passed.
    /// </summary>
    public static string? Resolve(string? chosen, Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        if (!string.IsNullOrWhiteSpace(chosen))
            return fileExists(chosen.Trim()) ? chosen.Trim() : null;
        return FindDefault(fileExists);
    }
}
