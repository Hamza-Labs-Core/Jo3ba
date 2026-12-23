using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A file name chosen for a download when a file has it already: yt-dlp would take that file for the video.</summary>
public partial class DownloadService
{
    /// <summary>Names (full paths without extension) chosen in this session: whose they are, and whether that download runs.</summary>
    private readonly Dictionary<string, (string Url, bool Runs)> _chosenNames =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private readonly SemaphoreSlim _choosingName = new(1, 1);

    /// <summary>What follows the name in a video's file or one of its unfinished ones: "mp4", "f137.mp4.part", "temp.mkv".</summary>
    [GeneratedRegex(@"^(?:temp\.|f(?:\d|hls|dash|http)[\w-]*\.)?(?<extension>\w+)(?<unfinished>\.(?:part|ytdl).*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex MediaFileEnding();

    /// <summary>
    /// The name to save under in <paramref name="folder"/>: <paramref name="name"/>, or with a number when another file or
    /// another running download has it. Held until <see cref="ReleaseChosenName"/>.
    /// </summary>
    private async Task<string> HoldFreeNameAsync(string folder, string? temporaryFolder, string name, Video video)
    {
        await _choosingName.WaitAsync();
        try
        {
            var free = name;
            for (var number = 2; await IsTakenAsync(folder, temporaryFolder, free, video); number++)
                free = $"{name} ({number})";
            _chosenNames[Path.Combine(folder, free)] = (video.Url, true);
            return free;
        }
        finally
        {
            _choosingName.Release();
        }
    }

    private async Task ReleaseChosenNameAsync(string? path)
    {
        if (path == null)
            return;
        await _choosingName.WaitAsync();
        try
        {
            if (_chosenNames.TryGetValue(path, out var holder))
                _chosenNames[path] = holder with { Runs = false };
        }
        finally
        {
            _choosingName.Release();
        }
    }

    private async Task<bool> IsTakenAsync(string folder, string? temporaryFolder, string name, Video video)
    {
        var path = Path.Combine(folder, name);
        var held = _chosenNames.TryGetValue(path, out var holder);
        if (held && holder.Runs && holder.Url != video.Url)
            return true;

        // Also one whose file is not there at the moment
        if (await _videoRepository.IsFileNameOfAnotherVideoAsync(folder, name, video.Id))
            return true;

        // What an earlier try of this video left is continued
        var isOwn = (held && holder.Url == video.Url) ||
                    (video.PartialFilePath is { } partial && Path.GetFileName(partial).StartsWith(name + ".", StringComparison.OrdinalIgnoreCase) &&
                     MediaFileEnding().IsMatch(Path.GetFileName(partial)[(name.Length + 1)..]));
        if (isOwn)
            return false;
        var ownFile = LibraryVideoRemover.FullPath(video.FilePath, DownloadFolder);
        return FilesNamed(folder, name).Concat(temporaryFolder == null ? [] : FilesNamed(temporaryFolder, name))
            .Any(file => !AppPaths.SameStoredPath(ownFile, file));
    }

    private static IEnumerable<string> FilesNamed(string folder, string name)
    {
        if (!Directory.Exists(folder))
            return [];
        return Directory.EnumerateFiles(folder).Where(file =>
            Path.GetFileName(file) is var full && full.Length > name.Length + 1 && full[name.Length] == '.' &&
            full.StartsWith(name, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
            MediaFileEnding().Match(full[(name.Length + 1)..]) is { Success: true } ending &&
            (ending.Groups["unfinished"].Success || ChosenFileName.IsMediaExtension("." + ending.Groups["extension"].Value)));
    }
}
