using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>yt-dlp's download archive when each folder has its own (<see cref="ArchivePlace.BesideVideos"/>), and what is written to one.</summary>
internal static class DownloadArchive
{
    /// <summary>Tartube's name for it, so the archives of an imported library stay in use.</summary>
    public const string FileName = "ytdl-archive.txt";

    /// <summary>What a download says that ended without a file because the archive lists its video.</summary>
    public const string SkippedInfo = "Complete: already in the download archive, nothing was downloaded";

    private const string Option = "--download-archive";

    public static bool IsBesideVideos(DownloadSettings? settings) =>
        settings is { UseDownloadArchive: true, ArchivePlace: ArchivePlace.BesideVideos };

    /// <summary>
    /// Whether a download uses the archive: one outside the library, or of a source that adds no videos to it, only when
    /// Settings say so; a temporary one never, or its video could not be downloaded to keep later.
    /// </summary>
    public static bool AppliesTo(DownloadSettings? settings, Models.DownloadItem item) =>
        !item.IsTemporary && (!item.SkipLibrary || settings?.ArchiveOutsideLibrary == true);

    public static bool IsUsedBy(OptionSet options) =>
        options.CustomOptions.Any(o => o.OptionStrings.Contains(Option, StringComparer.Ordinal));

    /// <summary>
    /// Adds the archive of the folder the video is saved in. Called once <see cref="OptionSet.Output"/> is final.
    /// yt-dlp makes the file with the first download.
    /// </summary>
    public static void ApplyBesideVideos(OptionSet options, DownloadSettings? settings, Models.DownloadItem? item = null)
    {
        if (IsBesideVideos(settings) && (item == null || AppliesTo(settings, item)) && PathBeside(options.Output) is { } path)
            options.AddCustomOption(Option, EscapePath(path));
    }

    /// <summary>
    /// The path as yt-dlp needs it. It expands variables in this one as in an output template, but on Windows "$$" and "%%"
    /// also become "$" and "%" here, outside single quotes, which an output keeps: the folder "A$$AP" would be another one,
    /// and the download fail once its video is saved. Elsewhere both are read alike.
    /// </summary>
    internal static string EscapePath(string path)
    {
        if (!OperatingSystem.IsWindows())
            return path;
        var parts = path.Split('\'');
        for (var i = 0; i < parts.Length; i += 2)
            parts[i] = parts[i].Replace("$$", "$$$$", StringComparison.Ordinal).Replace("%%", "%%%%", StringComparison.Ordinal);
        return string.Join('\'', parts);
    }

    /// <summary>Takes the archive out of a download's options. Returns its file, or null when there is none.</summary>
    public static string? TakeOut(OptionSet options)
    {
        var value = options.CustomOptions.LastOrDefault(o => o.OptionStrings.Contains(Option, StringComparer.Ordinal)) is Option<string> { Value: { } path } ? path : null;
        options.DeleteCustomOption(Option);
        if (value == null || !OperatingSystem.IsWindows())
            return value;
        var parts = value.Split('\'');
        for (var i = 0; i < parts.Length; i += 2)
            parts[i] = parts[i].Replace("$$$$", "$$", StringComparison.Ordinal).Replace("%%%%", "%%", StringComparison.Ordinal);
        return string.Join('\'', parts);
    }

    /// <summary>The archive beside the videos of an output template: in its last folder with a fixed name.</summary>
    public static string? PathBeside(string? output)
    {
        var folder = Path.GetDirectoryName(output);
        while (folder?.Contains("%(", StringComparison.Ordinal) == true)
            folder = Path.GetDirectoryName(folder);
        return string.IsNullOrEmpty(folder) ? null : Path.Combine(folder, FileName);
    }

    /// <summary>Lists a video in the archive as yt-dlp does ("youtube dQw4w9WgXcQ"). False when it already was.</summary>
    public static bool Add(string path, string extractor, string id)
    {
        var line = $"{extractor.Trim().ToLowerInvariant()} {id.Trim()}";
        if (File.Exists(path) && File.ReadLines(path).Any(l => l.Trim() == line))
            return false;
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder)
            Directory.CreateDirectory(folder);
        File.AppendAllText(path, line + "\n", new UTF8Encoding(false));
        return true;
    }

    /// <summary>The entries of an archive: the site and the ID of a video each.</summary>
    public static IEnumerable<string> Read(string path) =>
        File.ReadLines(path).Select(l => l.Trim()).Where(l => l.Split(' ') is [{ Length: > 0 }, { Length: > 0 }]);

    /// <summary>Adds the entries that are not in the archive yet, in one go. Returns how many there were.</summary>
    public static int Merge(string path, IEnumerable<string> entries)
    {
        var text = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        var known = text.Split('\n').Select(l => l.Trim()).ToHashSet(StringComparer.Ordinal);
        var added = entries.Where(known.Add).ToList();
        if (added.Count == 0)
            return 0;
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder)
            Directory.CreateDirectory(folder);
        var start = text.Length == 0 || text.EndsWith('\n') ? string.Empty : "\n";
        File.AppendAllText(path, start + string.Join('\n', added) + "\n", new UTF8Encoding(false));
        return added.Count;
    }

    /// <summary>The archives beside the videos in <paramref name="folders"/> and the folders inside them.</summary>
    public static IEnumerable<string> FindBesideVideos(IEnumerable<string> folders) =>
        folders.SelectMany(folder => Directory.EnumerateFiles(folder, FileName, new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        }));
}
