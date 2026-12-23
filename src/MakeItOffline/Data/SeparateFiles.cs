using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data;

/// <summary>
/// The files saved with a video that cannot be found by its name: a type with a name or a folder of its own (Settings →
/// Downloads → File names). yt-dlp reports where it saved them, and the library keeps the paths
/// (<see cref="Video.SeparateFiles"/>, one per line), so moving, renaming and deleting the video take them along.
/// </summary>
internal static class SeparateFiles
{
    /// <summary>The recorded paths.</summary>
    internal static IReadOnlyList<string> Read(string? stored) =>
        stored?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    /// <summary>The paths as the library keeps them; null for none.</summary>
    internal static string? Write(IEnumerable<string> paths)
    {
        var kept = new List<string>();
        foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            if (!kept.Any(k => AppPaths.SameStoredPath(k, path)))
                kept.Add(path);
        }

        return kept.Count == 0 ? null : string.Join('\n', kept);
    }

    /// <summary>Changes every recorded path; null takes one out.</summary>
    internal static string? Map(string? stored, Func<string, string?> change) =>
        Write(Read(stored).Select(change).OfType<string>());

    /// <summary>
    /// The recorded files that are on disk and are of a kind saved with a video: a path that names anything else is
    /// never moved or deleted with it.
    /// </summary>
    internal static IEnumerable<string> OnDisk(Video video) =>
        Read(video.SeparateFiles).Where(f => MisplacedVideoMover.IsCompanionExtension(f) && File.Exists(f));

    internal static bool Contains(Video video, string? path) =>
        !string.IsNullOrEmpty(path) && Read(video.SeparateFiles).Any(f => AppPaths.SameStoredPath(f, path));

    /// <summary>
    /// Whether a recorded file stays where it is when its video moves: the user gave its type a folder that is not
    /// inside the video's folder, or another video has the same file.
    /// </summary>
    internal static bool StaysWhenMoved(Video video, string file, string videoFolder, IReadOnlyList<string> shared) =>
        Contains(video, file) && (!LibraryFolderRepair.IsInside(file, videoFolder) || shared.Any(s => AppPaths.SameStoredPath(s, file)));

    /// <summary>
    /// The video's recorded files that another video of the library also has: a name such as "cover.%(ext)s" is the same
    /// file for every video in the folder. SQL only narrows the rows; the paths are compared in memory.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> SharedAsync(MakeItOfflineDbContext context, Video video,
        CancellationToken cancellationToken = default)
    {
        var shared = new List<string>();
        foreach (var file in Read(video.SeparateFiles))
        {
            var like = AppPaths.FileNameLikePattern(Path.GetFileName(file)) + "%";
            var others = await context.Videos.AsNoTracking()
                .Where(v => v.Id != video.Id && EF.Functions.Like(v.SeparateFiles!, like, AppPaths.LikeEscape))
                .Select(v => v.SeparateFiles)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (others.SelectMany(Read).Any(other => AppPaths.SameStoredPath(other, file)))
                shared.Add(file);
        }

        return shared;
    }

    /// <summary>Follows files that moved.</summary>
    internal static void Follow(Video video, IEnumerable<(string From, string To)> moves)
    {
        var moved = moves.ToList();
        video.SeparateFiles = Map(video.SeparateFiles, path =>
        {
            var move = moved.FirstOrDefault(m => AppPaths.SameStoredPath(m.From, path));
            return move.To ?? path;
        });
    }

    /// <summary>
    /// Records the files a download reported (<paramref name="reported"/>) that cannot be found by the video's name, and
    /// points the video's thumbnail, info file and subtitles at them. Earlier ones still on disk stay recorded.
    /// </summary>
    internal static void Record(Video video, string videoPath, IEnumerable<string> reported)
    {
        var byName = MisplacedVideoMover.CompanionFiles(videoPath).ToList();
        var separate = reported
            .Where(f => MisplacedVideoMover.IsCompanionExtension(f) && !IsUnfinished(f) && File.Exists(f))
            .Where(f => !byName.Any(b => AppPaths.SamePath(b, f)))
            .ToList();
        video.SeparateFiles = Write(OnDisk(video).Concat(separate));
        CompanionFiles.Record(video, separate, replace: true);
    }

    private static bool IsUnfinished(string file) =>
        Path.GetExtension(file) is var ext && (ext.Equals(".part", StringComparison.OrdinalIgnoreCase) ||
                                               ext.Equals(".ytdl", StringComparison.OrdinalIgnoreCase));
}
