using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data;

/// <summary>A channel's video the app downloaded into its own download folder instead of the channel's folder.</summary>
public sealed record MisplacedVideo(int VideoId, string Title, int ChannelId, string ChannelName, string FilePath, string TargetFolder);

/// <summary>
/// A thumbnail, subtitle or info file left in the app's download folder while its video is already in its
/// channel's folder (moved without it, or downloaded there by Tartube).
/// </summary>
public sealed record LeftoverFile(int VideoId, string ChannelName, string FilePath, string TargetPath);

/// <summary>What moving misplaced videos did. Each skipped entry says which video or file and why.</summary>
public sealed record MisplacedMoveResult(int Moved, IReadOnlyList<string> Skipped, int FilesMoved = 0);

/// <summary>
/// Moves videos the app downloaded into its own download folder (for example Videos\Jo3ba) into
/// their channel's folder, with their thumbnail, info file, subtitles and unfinished download, and updates
/// the library to the new paths. Never overwrites a file and moves nothing to a drive that is not available.
/// </summary>
public sealed class MisplacedVideoMover
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;

    public MisplacedVideoMover(IDbContextFactory<MakeItOfflineDbContext> contextFactory, ILoggerService logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    /// <summary>
    /// The channel videos whose file is inside the app's download folder while their channel has (or gets) a
    /// folder outside it. Changes nothing.
    /// </summary>
    /// <param name="appDownloadFolder">The app's own download folder.</param>
    /// <param name="fallbackLibraryFolder">Tartube's data folder, for channels without any folder to go by.</param>
    /// <param name="channelId">Only this channel's videos; all channels when null.</param>
    public async Task<IReadOnlyList<MisplacedVideo>> FindAsync(
        string appDownloadFolder,
        string? fallbackLibraryFolder,
        int? channelId = null,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var videos = (await context.Videos.AsNoTracking()
                .Where(v => v.ChannelId != null && v.FilePath != null && v.FilePath != "" && !v.IsArchived)
                .Where(v => channelId == null || v.ChannelId == channelId)
                .Select(v => new { v.Id, v.Title, ChannelId = v.ChannelId!.Value, FilePath = v.FilePath! })
                .ToListAsync(cancellationToken))
            .Where(v => LibraryFolderRepair.IsInside(v.FilePath, appDownloadFolder))
            .ToList();
        if (videos.Count == 0)
            return Array.Empty<MisplacedVideo>();

        var channels = await context.Channels.AsNoTracking()
            .Select(c => new { c.Id, c.Name, c.DownloadFolder })
            .ToListAsync(cancellationToken);
        var libraryRoot = LibraryFolderRepair.PickLibraryRoot(channels
                .Where(c => !string.IsNullOrWhiteSpace(c.DownloadFolder) && !LibraryFolderRepair.IsInside(c.DownloadFolder!, appDownloadFolder))
                .Select(c => c.DownloadFolder!))
            ?? fallbackLibraryFolder;

        var result = new List<MisplacedVideo>();
        foreach (var group in videos.GroupBy(v => v.ChannelId))
        {
            var channel = channels.FirstOrDefault(c => c.Id == group.Key);
            if (channel == null)
                continue;
            var target = await ChannelFolderAsync(context, channel.Id, channel.Name, channel.DownloadFolder,
                appDownloadFolder, libraryRoot, cancellationToken);
            if (target == null || LibraryFolderRepair.IsInside(target, appDownloadFolder))
            {
                _logger.LogInformation("Misplaced videos of channel {Channel} stay: it has no folder outside {AppFolder}",
                    channel.Name, appDownloadFolder);
                continue;
            }

            result.AddRange(group.Select(v => new MisplacedVideo(v.Id, v.Title, channel.Id, channel.Name, v.FilePath, target)));
        }

        _logger.LogInformation("Found {Count} misplaced videos in {Channels} channels inside {AppFolder}",
            result.Count, result.Select(v => v.ChannelId).Distinct().Count(), appDownloadFolder);
        return result;
    }

    /// <summary>
    /// Moves each video's files into its channel's folder and saves the new paths. A video is skipped, not
    /// overwritten, when a file of the same name is already there, and skipped when the channel's drive is not
    /// available. The channel keeps the folder for its next downloads. Empty folders left in the app's
    /// download folder are removed.
    /// </summary>
    public async Task<MisplacedMoveResult> MoveAsync(
        IReadOnlyList<MisplacedVideo> videos,
        string appDownloadFolder,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<LeftoverFile>? leftovers = null)
    {
        var skipped = new List<string>();
        var moved = 0;
        var filesMoved = 0;
        var emptied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var done = 0;

        foreach (var item in videos)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var outcome = await MoveOneAsync(item, appDownloadFolder, emptied, cancellationToken);
                if (outcome == null)
                {
                    moved++;
                }
                else
                {
                    skipped.Add($"{item.Title}: {outcome}");
                    _logger.LogWarning("Did not move {File} to {Folder}: {Reason}", item.FilePath, item.TargetFolder, outcome);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbUpdateException)
            {
                skipped.Add($"{item.Title}: {ex.Message}");
                _logger.LogError(ex, "Could not move {File} to {Folder}", item.FilePath, item.TargetFolder);
            }

            progress?.Report(++done);
        }

        foreach (var leftover in leftovers ?? Array.Empty<LeftoverFile>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var outcome = await MoveLeftoverAsync(leftover, cancellationToken);
                if (outcome == null)
                {
                    filesMoved++;
                    emptied.Add(Path.GetDirectoryName(leftover.FilePath)!);
                }
                else
                {
                    skipped.Add($"{Path.GetFileName(leftover.FilePath)}: {outcome}");
                    _logger.LogWarning("Did not move {File} to {Target}: {Reason}", leftover.FilePath, leftover.TargetPath, outcome);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbUpdateException)
            {
                skipped.Add($"{Path.GetFileName(leftover.FilePath)}: {ex.Message}");
                _logger.LogError(ex, "Could not move {File} to {Target}", leftover.FilePath, leftover.TargetPath);
            }

            progress?.Report(++done);
        }

        foreach (var folder in emptied)
            RemoveEmptyFolders(folder, appDownloadFolder);

        _logger.LogInformation("Moved {Moved} misplaced videos and {Files} left-behind files into their channel folders, skipped {Skipped}",
            moved, filesMoved, skipped.Count);
        return new MisplacedMoveResult(moved, skipped, filesMoved);
    }

    /// <summary>
    /// Thumbnails, subtitles and info files inside the app's download folder whose video is already outside it
    /// (in its channel's folder). Matched by name: "Talk.webp", "Talk.en.vtt" and "Talk.info.json" belong to
    /// "Talk.mp4". A file whose video is still next to it is not listed: it moves with that video.
    /// </summary>
    public async Task<IReadOnlyList<LeftoverFile>> FindLeftoversAsync(
        string appDownloadFolder,
        int? channelId = null,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(appDownloadFolder))
            return Array.Empty<LeftoverFile>();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var all = await context.Videos.AsNoTracking()
            .Where(v => v.FilePath != null && v.FilePath != "" && !v.IsArchived)
            .Select(v => new { v.Id, v.ChannelId, FilePath = v.FilePath!, v.SeparateFiles, Channel = v.Channel != null ? v.Channel.Name : null })
            .ToListAsync(cancellationToken);
        // Videos the library has inside the app's folder: their files move with them, not on their own
        var trackedHere = all.Where(v => LibraryFolderRepair.IsInside(v.FilePath, appDownloadFolder))
            .Select(v => v.FilePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Files with a name or folder of their own are where the user wants them
        var separate = all.SelectMany(v => SeparateFiles.Read(v.SeparateFiles)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var videos = all
            .Where(v => channelId == null || v.ChannelId == channelId)
            .Where(v => !LibraryFolderRepair.IsInside(v.FilePath, appDownloadFolder))
            .ToList();
        // Several videos with the same file name in different folders: which one a file belongs to is unknown
        var byName = videos
            .GroupBy(v => Path.GetFileNameWithoutExtension(v.FilePath), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.OrdinalIgnoreCase);

        var result = new List<LeftoverFile>();
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(appDownloadFolder, "*", SearchOption.AllDirectories).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not list {Folder}: {Error}", appDownloadFolder, ex.Message);
            return result;
        }

        foreach (var file in files)
        {
            if (!IsCompanionExtension(file) || separate.Contains(file))
                continue;
            var folder = Path.GetDirectoryName(file)!;
            var inSubFolder = Services.CompanionFilePlacer.IsSubFolderName(Path.GetFileName(folder));
            var videoFolder = inSubFolder ? Path.GetDirectoryName(folder)! : folder;
            var owner = OwnerName(Path.GetFileName(file), byName.ContainsKey);
            if (owner == null || HasTrackedVideoNamed(videoFolder, owner, trackedHere))
                continue;

            var video = byName[owner];
            var target = Path.Combine(Path.GetDirectoryName(video.FilePath)!,
                inSubFolder ? Path.Combine(Path.GetFileName(folder), Path.GetFileName(file)) : Path.GetFileName(file));
            result.Add(new LeftoverFile(video.Id, video.Channel ?? "", file, target));
        }

        _logger.LogInformation("Found {Count} thumbnails, subtitles and info files left in {AppFolder} by videos already in their folders",
            result.Count, appDownloadFolder);
        return result;
    }

    private async Task<string?> MoveLeftoverAsync(LeftoverFile leftover, CancellationToken cancellationToken)
    {
        if (!File.Exists(leftover.FilePath))
            return "it is no longer there";
        var targetFolder = Path.GetDirectoryName(leftover.TargetPath)!;
        var videoFolder = Services.CompanionFilePlacer.IsSubFolderName(Path.GetFileName(targetFolder))
            ? Path.GetDirectoryName(targetFolder)!
            : targetFolder;
        if (!Directory.Exists(videoFolder))
            return $"{DriveUnavailable} ({videoFolder})";
        if (File.Exists(leftover.TargetPath))
            return $"a file with the same name is already there ({leftover.TargetPath})";

        Directory.CreateDirectory(targetFolder);
        File.Move(leftover.FilePath, leftover.TargetPath);
        _logger.LogInformation("Moved {From} to {To}", leftover.FilePath, leftover.TargetPath);

        // The library may have recorded the file at its old place
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var video = await context.Videos.Include(v => v.SubtitleFiles)
            .FirstOrDefaultAsync(v => v.Id == leftover.VideoId, cancellationToken);
        if (video != null)
        {
            bool Same(string? path) => string.Equals(path, leftover.FilePath, StringComparison.OrdinalIgnoreCase);
            if (Same(video.ThumbnailFilePath))
                video.ThumbnailFilePath = leftover.TargetPath;
            if (Same(video.InfoJsonPath))
                video.InfoJsonPath = leftover.TargetPath;
            foreach (var subtitle in video.SubtitleFiles.Where(s => Same(s.FilePath)))
                subtitle.FilePath = leftover.TargetPath;
            RecordCompanions(video, [leftover.TargetPath]);
            await context.SaveChangesAsync(cancellationToken);
        }

        return null;
    }

    /// <summary>
    /// Records a video's thumbnail, info file and subtitles in the library: the thumbnail and info file when
    /// none is recorded (or the recorded one is gone), each subtitle file not recorded yet with its language
    /// from its name ("Talk.en.vtt" is English).
    /// </summary>
    internal static void RecordCompanions(Models.Data.Video video, IEnumerable<string> files) =>
        global::MakeItOffline.Avalonia.Data.CompanionFiles.Record(video, files, replace: false);

    private static readonly HashSet<string> CompanionExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".gif",
        ".vtt", ".srt", ".ass", ".ssa", ".sub", ".lrc", ".ttml", ".srv1", ".srv2", ".srv3", ".json3",
        ".json", ".description", ".xml", ".part", ".ytdl",
        // A livestream recording kept beside the finished video
        ".ts"
    };

    internal static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".mkv", ".mov", ".avi", ".flv", ".m4v", ".m4a", ".mp3", ".opus", ".ogg", ".wav", ".aac", ".flac", ".3gp"
    };

    /// <summary>
    /// Whether a file is a thumbnail, subtitle, info file or unfinished download, by its extension, or a dubbed audio
    /// track by its name ("Talk.es.m4a", see <see cref="LanguageFiles"/>).
    /// </summary>
    internal static bool IsCompanionExtension(string file) =>
        CompanionExtensions.Contains(Path.GetExtension(file)) || LanguageFiles.IsDubName(file);

    /// <summary>
    /// The video name a companion file belongs to: its name with endings taken off one by one ("Talk.en.vtt" →
    /// "Talk.en" → "Talk") until a known video name is found. The longest match wins.
    /// </summary>
    internal static string? OwnerName(string fileName, Func<string, bool> isVideoName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        // Labels can contain dots. Stop at the marker even if the video is missing, so
        // Talk.Part2.cc-lesson.ar.srt never becomes a companion of Talk.mp4.
        var marker = Services.FileTypeNames.MarkerPosition(fileName);
        for (var i = 0; !string.IsNullOrEmpty(name); i++)
        {
            if (marker is int boundary ? name.Length < boundary : i >= 4)
                return null;
            if (isVideoName(name))
                return name;
            // A stream's recording kept beside its finished video: "Talk (live recording).ts" goes with "Talk"
            if (Services.LiveRecordingFiles.OwnerName(name) is { } recorded && isVideoName(recorded))
                return recorded;
            if (!Path.HasExtension(name))
                return null;
            name = Path.GetFileNameWithoutExtension(name);
        }

        return null;
    }

    /// <summary>Whether a video of this name that the library tracks is in the folder (its files move with it).</summary>
    private static bool HasTrackedVideoNamed(string folder, string name, HashSet<string> tracked)
    {
        try
        {
            return Directory.Exists(folder) && Directory.EnumerateFiles(folder)
                .Any(f => VideoExtensions.Contains(Path.GetExtension(f)) &&
                          string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase) &&
                          tracked.Contains(f));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Files next to a video (and in .thumbs beside it) that belong to it by name: thumbnails, subtitles and dubbed
    /// audio tracks in every language, info files and unfinished downloads. A file belongs to the longest video name it starts with, so the
    /// files of "Talk.Part2.mp4" never go with "Talk.mp4".
    /// </summary>
    internal static IEnumerable<string> CompanionFiles(string videoPath)
    {
        var folder = Path.GetDirectoryName(videoPath);
        if (folder == null || !Directory.Exists(folder))
            return Array.Empty<string>();
        var name = Path.GetFileNameWithoutExtension(videoPath);
        try
        {
            // A dubbed track ("Talk.es.m4a") is part of its video, not a video of its own
            var videoNames = LanguageFiles.VideoNames(Directory.EnumerateFiles(folder)
                .Where(f => VideoExtensions.Contains(Path.GetExtension(f))));
            videoNames.Add(name);
            // Also the sub-folders files can be put in (.thumbs, .data, .subs; see CompanionFilePlacer)
            var candidates = Directory.EnumerateFiles(folder)
                .Concat(Services.CompanionFilePlacer.SubFolders
                    .Select(sub => Path.Combine(folder, sub))
                    .Where(Directory.Exists)
                    .SelectMany(sub => Directory.EnumerateFiles(sub)));
            return candidates
                .Where(f => !string.Equals(f, videoPath, StringComparison.OrdinalIgnoreCase) && IsCompanionExtension(f))
                .Where(f => string.Equals(OwnerName(Path.GetFileName(f), n => videoNames.Contains(n!)), name, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// The files that belong to a video: those found by its name (<see cref="CompanionFiles(string)"/>) and those the
    /// library recorded because they have a name or folder of their own (<see cref="SeparateFiles"/>).
    /// </summary>
    internal static IReadOnlyList<string> CompanionFiles(Models.Data.Video video)
    {
        var files = string.IsNullOrEmpty(video.FilePath) ? [] : CompanionFiles(video.FilePath).ToList();
        files.AddRange(SeparateFiles.OnDisk(video).Where(f => !files.Any(known => AppPaths.SamePath(known, f))).ToList());
        return files;
    }

    internal const string DriveUnavailable = "its folder's drive is not available";

    /// <returns>Null when moved, otherwise why not.</returns>
    private async Task<string?> MoveOneAsync(
        MisplacedVideo item,
        string appDownloadFolder,
        HashSet<string> emptied,
        CancellationToken cancellationToken)
    {
        // The channel folder, or the library folder it goes in, must already be there: when it is not, its drive
        // (an external disk or network share) is not connected and nothing may be created in its place
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(item.TargetFolder));
        if (!Directory.Exists(item.TargetFolder) && (parent == null || !Directory.Exists(parent)))
            return $"{DriveUnavailable} ({item.TargetFolder})";

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var video = await context.Videos
            .Include(v => v.SubtitleFiles)
            .Include(v => v.Channel)
            .FirstOrDefaultAsync(v => v.Id == item.VideoId, cancellationToken);
        if (video == null)
            return "it is no longer in the library";
        if (string.IsNullOrEmpty(video.FilePath) || !string.Equals(video.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase))
            return "it moved since the list was made";
        if (!File.Exists(video.FilePath))
            return $"its file is missing ({video.FilePath})";

        var videoFolder = Path.GetDirectoryName(video.FilePath)!;
        var shared = await SeparateFiles.SharedAsync(context, video, cancellationToken);
        var moves = new List<(string From, string To, Action<string> Save)>
        {
            (video.FilePath, Destination(video.FilePath, videoFolder, item.TargetFolder), path => video.FilePath = path)
        };
        AddIfPresent(video.ThumbnailFilePath, path => video.ThumbnailFilePath = path);
        AddIfPresent(video.InfoJsonPath, path => video.InfoJsonPath = path);
        AddIfPresent(video.PartialFilePath, path => video.PartialFilePath = path);
        foreach (var subtitle in video.SubtitleFiles)
            AddIfPresent(subtitle.FilePath, path => subtitle.FilePath = path);
        // Thumbnails, subtitles and info files written next to it that the library did not record
        foreach (var companion in CompanionFiles(video))
            AddIfPresent(companion, _ => { });

        var taken = moves.FirstOrDefault(m => File.Exists(m.To));
        if (taken.To != null)
            return $"a file with the same name is already there ({taken.To})";

        var done = new List<(string From, string To)>();
        try
        {
            foreach (var (from, to, save) in moves)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(from, to);
                done.Add((from, to));
                save(to);
                _logger.LogInformation("Moved {From} to {To}", from, to);
            }

            // The library keeps track of every thumbnail, subtitle and info file that moved with it
            SeparateFiles.Follow(video, done);
            RecordCompanions(video, done.Select(d => d.To).Where(to => !string.Equals(to, video.FilePath, StringComparison.OrdinalIgnoreCase)));

            // The channel downloads into this folder from now on
            if (video.Channel != null &&
                (string.IsNullOrWhiteSpace(video.Channel.DownloadFolder) ||
                 LibraryFolderRepair.IsInside(video.Channel.DownloadFolder, appDownloadFolder)))
            {
                _logger.LogInformation("Channel {Channel} now downloads to {Folder}", video.Channel.Name, item.TargetFolder);
                video.Channel.DownloadFolder = item.TargetFolder;
            }

            await context.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // Put back what was moved, so the library and the files keep matching
            foreach (var (from, to) in done.AsEnumerable().Reverse())
            {
                try
                {
                    File.Move(to, from);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogError(ex, "Could not move {To} back to {From}", to, from);
                }
            }

            throw;
        }

        foreach (var (from, _) in done)
            emptied.Add(Path.GetDirectoryName(from)!);
        return null;

        void AddIfPresent(string? path, Action<string> save)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path) && !SeparateFiles.StaysWhenMoved(video, path, videoFolder, shared) &&
                !moves.Any(m => string.Equals(m.From, path, StringComparison.OrdinalIgnoreCase)))
                moves.Add((path, Destination(path, videoFolder, item.TargetFolder), save));
        }
    }

    /// <summary>
    /// Where a file goes in the channel folder: at the same place relative to the video's folder (a thumbnail
    /// in .thumbs stays in .thumbs), or directly in the channel folder when it was somewhere else.
    /// </summary>
    internal static string Destination(string file, string videoFolder, string targetFolder)
    {
        var relative = Path.GetRelativePath(videoFolder, file);
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? Path.Combine(targetFolder, Path.GetFileName(file))
            : Path.Combine(targetFolder, relative);
    }

    /// <summary>
    /// The channel's folder: its saved folder unless that is inside the app's folder, else where most of its
    /// other videos are, else a folder named after it in the library. Null when there is nothing to go by.
    /// </summary>
    private static async Task<string?> ChannelFolderAsync(
        MakeItOfflineDbContext context,
        int channelId,
        string name,
        string? saved,
        string appDownloadFolder,
        string? libraryRoot,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(saved) && !LibraryFolderRepair.IsInside(saved, appDownloadFolder))
            return saved;

        var paths = await context.Videos.AsNoTracking()
            .Where(v => v.ChannelId == channelId && v.FilePath != null && v.FilePath != "")
            .Select(v => v.FilePath!)
            .ToListAsync(cancellationToken);
        return LibraryFolderRepair.PickFolder(paths, appDownloadFolder)
               ?? (libraryRoot == null ? null : LibraryFolderRepair.ChannelFolderInLibrary(libraryRoot, name));
    }

    /// <summary>Removes the folder and its parents while they are empty and inside (not equal to) the app's folder.</summary>
    private void RemoveEmptyFolders(string folder, string appDownloadFolder)
    {
        var appRoot = Path.TrimEndingDirectorySeparator(appDownloadFolder);
        var current = Path.TrimEndingDirectorySeparator(folder);
        while (!string.Equals(current, appRoot, StringComparison.OrdinalIgnoreCase) &&
               LibraryFolderRepair.IsInside(current, appDownloadFolder))
        {
            try
            {
                if (!Directory.Exists(current) || Directory.EnumerateFileSystemEntries(current).Any())
                    return;
                Directory.Delete(current);
                _logger.LogInformation("Removed empty folder {Folder}", current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Could not remove empty folder {Folder}: {Error}", current, ex.Message);
                return;
            }

            current = Path.GetDirectoryName(current);
            if (current == null)
                return;
        }
    }
}
