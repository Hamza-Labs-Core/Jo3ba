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
    /// Whether a file stays where it is when its video moves: another video has it, or it is recorded and the user gave
    /// its type a folder that is not inside the video's folder.
    /// </summary>
    internal static bool StaysWhenMoved(Video video, string file, string videoFolder, IReadOnlyList<string> shared) =>
        shared.Any(s => AppPaths.SameStoredPath(s, file)) || (Contains(video, file) && !LibraryFolderRepair.IsInside(file, videoFolder));

    /// <summary>
    /// The video's files that another video of the library has recorded: a name such as "cover.%(ext)s" is the same file
    /// for every video in the folder, and another video's file can look named after this one ("Talk.b1.jpg" beside
    /// "Talk.mp4"). SQL only narrows the rows; the paths are compared in memory.
    /// </summary>
    /// <param name="together">Other entries of the same video, whose files go with it.</param>
    internal static async Task<IReadOnlyList<string>> SharedAsync(MakeItOfflineDbContext context, Video video,
        CancellationToken cancellationToken = default, IEnumerable<int>? together = null)
    {
        var own = new List<int>(together ?? []) { video.Id };
        var shared = new List<string>();
        foreach (var file in Read(video.SeparateFiles))
        {
            var like = AppPaths.FileNameLikePattern(Path.GetFileName(file)) + "%";
            var others = await context.Videos.AsNoTracking()
                .Where(v => !own.Contains(v.Id) && EF.Functions.Like(v.SeparateFiles!, like, AppPaths.LikeEscape))
                .Select(v => v.SeparateFiles)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (others.SelectMany(Read).Any(other => AppPaths.SameStoredPath(other, file)))
                shared.Add(file);
        }

        var byName = string.IsNullOrEmpty(video.FilePath) ? [] : MisplacedVideoMover.CompanionFiles(video.FilePath).ToList();
        if (byName.Count > 0)
        {
            // Every one of them starts with the video's name, so one question finds them all
            var like = AppPaths.FileNameLikePattern(Path.GetFileNameWithoutExtension(video.FilePath!)) + "%";
            var others = await context.Videos.AsNoTracking()
                .Where(v => !own.Contains(v.Id) && EF.Functions.Like(v.SeparateFiles!, like, AppPaths.LikeEscape))
                .Select(v => v.SeparateFiles)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var theirs = others.SelectMany(Read).ToList();
            shared.AddRange(byName.Where(f => theirs.Any(other => AppPaths.SameStoredPath(other, f)) && !shared.Any(s => AppPaths.SameStoredPath(s, f))));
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
    /// points the video's thumbnail, info file and subtitles at them. An earlier one stays recorded unless it was deleted.
    /// </summary>
    internal static void Record(Video video, string videoPath, IEnumerable<string> reported)
    {
        var byName = MisplacedVideoMover.CompanionFiles(videoPath).ToList();
        var separate = reported
            .Where(f => MisplacedVideoMover.IsCompanionExtension(f) && !IsUnfinished(f) && File.Exists(f))
            .Where(f => !byName.Any(b => AppPaths.SamePath(b, f)))
            .ToList();
        video.SeparateFiles = Write(Read(video.SeparateFiles).Where(f => !IsDeleted(f)).Concat(separate));
        CompanionFiles.Record(video, separate, replace: true);
    }

    // Without its folder nothing is known: the folder can be on a drive that is not connected now
    internal static bool IsDeleted(string file) => !File.Exists(file) && Directory.Exists(Path.GetDirectoryName(file));

    private static bool IsUnfinished(string file) =>
        Path.GetExtension(file) is var ext && (ext.Equals(".part", StringComparison.OrdinalIgnoreCase) ||
                                               ext.Equals(".ytdl", StringComparison.OrdinalIgnoreCase));
}
