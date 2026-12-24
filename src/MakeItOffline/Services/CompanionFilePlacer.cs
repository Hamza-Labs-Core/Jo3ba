using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Puts the files saved with a video where Settings → Downloads → Saved with each video says, once the download is
/// done: next to the video, in a sub-folder next to it, or deleted. The sub-folders are Tartube's: <c>.data</c> for
/// the description and video details, <c>.thumbs</c> for thumbnails, and <c>.subs</c> for subtitles. The library
/// records where each file ended up, so moving, renaming and deleting the video take them along.
/// </summary>
public static class CompanionFilePlacer
{
    /// <summary>The sub-folder for .description and .info.json files (Tartube's).</summary>
    public const string DataFolder = ".data";

    /// <summary>The sub-folder for thumbnails (Tartube's).</summary>
    public const string ThumbnailFolder = ".thumbs";

    /// <summary>The sub-folder for subtitle files.</summary>
    public const string SubtitleFolder = ".subs";

    /// <summary>The kinds of file saved with a video.</summary>
    public enum Kind
    {
        Thumbnail,
        Description,
        InfoJson,
        Subtitles
    }

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".gif" };

    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".vtt", ".srt", ".ass", ".ssa", ".lrc", ".ttml", ".srv1", ".srv2", ".srv3", ".json3" };

    /// <summary>The names of the sub-folders files can be put in.</summary>
    public static IReadOnlyList<string> SubFolders { get; } = [DataFolder, ThumbnailFolder, SubtitleFolder];

    /// <summary>Whether a folder name is one of <see cref="SubFolders"/>.</summary>
    public static bool IsSubFolderName(string? name) =>
        name != null && SubFolders.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>What kind of companion file <paramref name="file"/> is, by its name; null for any other file.</summary>
    public static Kind? KindOf(string file)
    {
        var name = Path.GetFileName(file);
        if (name.EndsWith(".info.json", StringComparison.OrdinalIgnoreCase))
            return Kind.InfoJson;
        var extension = Path.GetExtension(name);
        if (extension.Equals(".description", StringComparison.OrdinalIgnoreCase))
            return Kind.Description;
        if (ImageExtensions.Contains(extension))
            return Kind.Thumbnail;
        return SubtitleExtensions.Contains(extension) ? Kind.Subtitles : null;
    }

    /// <summary>The sub-folder a kind of file goes in.</summary>
    public static string SubFolderFor(Kind kind) => kind switch
    {
        Kind.Thumbnail => ThumbnailFolder,
        Kind.Subtitles => SubtitleFolder,
        _ => DataFolder
    };

    /// <summary>What the video's download profile says to do with a kind of file, or Settings where it says nothing.</summary>
    public static CompanionPlacement PlacementFor(Kind kind, DownloadSettings? settings, DownloadProfile? profile = null) => kind switch
    {
        Kind.Thumbnail => profile?.ThumbnailPlacement ?? settings?.ThumbnailPlacement ?? CompanionPlacement.NextToVideo,
        Kind.Description => profile?.DescriptionPlacement ?? settings?.DescriptionPlacement ?? CompanionPlacement.NextToVideo,
        Kind.InfoJson => profile?.InfoJsonPlacement ?? settings?.InfoJsonPlacement ?? CompanionPlacement.NextToVideo,
        _ => profile?.SubtitlePlacement ?? settings?.SubtitlePlacement ?? CompanionPlacement.NextToVideo
    };

    /// <summary>Whether every kind stays next to the video, so there is nothing to do.</summary>
    public static bool AllNextToVideo(DownloadSettings? settings, DownloadProfile? profile = null) =>
        Enum.GetValues<Kind>().All(kind => PlacementFor(kind, settings, profile) == CompanionPlacement.NextToVideo);

    /// <summary>
    /// The .info.json of a video file: next to it, else in its <c>.data</c> sub-folder. Null when there is none.
    /// </summary>
    public static string? FindInfoJson(string videoPath)
    {
        var folder = Path.GetDirectoryName(videoPath) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(videoPath) + ".info.json";
        var nextTo = Path.Combine(folder, name);
        if (File.Exists(nextTo))
            return nextTo;
        var inData = Path.Combine(folder, DataFolder, name);
        return File.Exists(inData) ? inData : null;
    }

    /// <summary>What happened to one file.</summary>
    public sealed record Placed(string From, string? To, Kind Kind);

    /// <summary>
    /// Moves or deletes the files next to <paramref name="videoPath"/> (<paramref name="companions"/>) as
    /// <paramref name="profile"/> or else <paramref name="settings"/> say, and records the result in <paramref name="video"/>: a moved file's new path,
    /// no path for a deleted one. Files already in a sub-folder, or in the folder the user gave their type, stay where they
    /// are; "delete after the download" holds for the latter too. A file that cannot be moved or
    /// deleted stays next to the video, with a warning.
    /// </summary>
    public static IReadOnlyList<Placed> Arrange(Video video, string videoPath, IEnumerable<string> companions,
        DownloadSettings? settings, ILoggerService logger, DownloadProfile? profile = null)
    {
        var done = new List<Placed>();
        if (AllNextToVideo(settings, profile))
            return done;

        var videoFolder = Path.GetDirectoryName(videoPath);
        if (string.IsNullOrEmpty(videoFolder))
            return done;

        foreach (var file in companions.ToList())
        {
            if (KindOf(file) is not { } kind)
                continue;

            var placement = PlacementFor(kind, settings, profile);
            if (!string.Equals(Path.GetDirectoryName(file), videoFolder, StringComparison.OrdinalIgnoreCase) &&
                !(placement == CompanionPlacement.DeleteAfterDownload && Data.SeparateFiles.Contains(video, file)))
                continue;
            try
            {
                if (placement == CompanionPlacement.SubFolder)
                {
                    var folder = Path.Combine(videoFolder, SubFolderFor(kind));
                    Directory.CreateDirectory(folder);
                    var target = Path.Combine(folder, Path.GetFileName(file));
                    // A new download of the same video replaces what an earlier one left there
                    File.Move(file, target, overwrite: true);
                    Record(video, file, target, kind);
                    done.Add(new Placed(file, target, kind));
                    logger.LogInformation("Moved {Kind} {From} to {To} (in a sub-folder)", kind, file, target);
                }
                else if (placement == CompanionPlacement.DeleteAfterDownload)
                {
                    File.Delete(file);
                    Record(video, file, null, kind);
                    done.Add(new Placed(file, null, kind));
                    logger.LogInformation("Deleted {Kind} {File} after the download", kind, file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Could not {Action} {File}; it stays next to the video: {Error}",
                    placement == CompanionPlacement.SubFolder ? "move" : "delete", file, ex.Message);
            }
        }

        return done;
    }

    /// <summary>Points the library's record of <paramref name="from"/> at <paramref name="to"/>, or drops it when null.</summary>
    private static void Record(Video video, string from, string? to, Kind kind)
    {
        bool Same(string? path) => string.Equals(path, from, StringComparison.OrdinalIgnoreCase);
        video.SeparateFiles = Data.SeparateFiles.Map(video.SeparateFiles, path => Same(path) ? to : path);
        switch (kind)
        {
            case Kind.Thumbnail when Same(video.ThumbnailFilePath):
                video.ThumbnailFilePath = to;
                break;
            case Kind.InfoJson when Same(video.InfoJsonPath):
                video.InfoJsonPath = to;
                break;
            case Kind.Subtitles:
                foreach (var subtitle in video.SubtitleFiles.Where(s => Same(s.FilePath)).ToList())
                {
                    if (to == null)
                        video.SubtitleFiles.Remove(subtitle);
                    else
                        subtitle.FilePath = to;
                }

                break;
        }
    }
}
