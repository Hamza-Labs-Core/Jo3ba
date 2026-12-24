using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>The files on disk that removing some videos with their files would delete.</summary>
/// <param name="VideoCount">The videos asked about that are still in the library.</param>
/// <param name="FileCount">Files that would be deleted.</param>
/// <param name="TotalBytes">Their total size.</param>
/// <param name="SharedFiles">Files kept because another library video uses them.</param>
public sealed record VideoFilesPlan(int VideoCount, int FileCount, long TotalBytes, int SharedFiles)
{
    public static readonly VideoFilesPlan Empty = new(0, 0, 0, 0);
}

/// <summary>What removing videos did.</summary>
/// <param name="RemovedIds">Videos taken out of the library.</param>
/// <param name="FilesTrashed">Files moved to the Recycle Bin or Trash.</param>
/// <param name="FilesDeleted">Files deleted for good.</param>
/// <param name="BytesFreed">Size of all files that went.</param>
/// <param name="Problems">One line for each video kept in the library, and why.</param>
public sealed record VideoRemovalResult(
    IReadOnlyList<int> RemovedIds,
    int FilesTrashed,
    int FilesDeleted,
    long BytesFreed,
    IReadOnlyList<string> Problems);

/// <summary>
/// Removes videos from the library and, when asked, their files from disk: the video file, the side files next to it
/// that belong to it by name (as <see cref="Data.MisplacedVideoMover"/> finds them), and the thumbnail, info file,
/// subtitles and unfinished download the library recorded for it. Nothing else is touched. A file another library
/// video uses is kept. Files go to the Recycle Bin or Trash where the system allows (<see cref="IFileTrash"/>).
/// When the video file can't be deleted, or its drive is not connected, the video stays in the library.
/// </summary>
public sealed class LibraryVideoRemover
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly IFileTrash _trash;
    private readonly ILoggerService _logger;
    private readonly Func<string?> _downloadFolder;
    private readonly Func<int, Task>? _removeRow;
    private readonly Func<string, bool>? _mayDelete;
    private readonly Func<IReadOnlyCollection<string>, Task>? _leaveQueue;

    /// <param name="removeRow">Takes one video out of the library; by default its row is deleted here.</param>
    /// <param name="mayDelete">
    /// Which files may be deleted; any other is kept and does not keep the video in the library (the Temporary folder
    /// deletes only what is inside it). By default every file of the video.
    /// </param>
    /// <param name="leaveQueue">Takes the videos' downloads off the queue before the videos are removed.</param>
    public LibraryVideoRemover(
        IDbContextFactory<MakeItOfflineDbContext> contextFactory,
        IFileTrash trash,
        ILoggerService logger,
        Func<string?>? downloadFolder = null,
        Func<int, Task>? removeRow = null,
        Func<string, bool>? mayDelete = null,
        Func<IReadOnlyCollection<string>, Task>? leaveQueue = null)
    {
        _leaveQueue = leaveQueue;
        _mayDelete = mayDelete;
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _trash = trash ?? throw new ArgumentNullException(nameof(trash));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _downloadFolder = downloadFolder ?? (() => null);
        _removeRow = removeRow;
    }

    /// <summary>How many files removing these videos with their files would delete, and their size.</summary>
    public async Task<VideoFilesPlan> PlanAsync(IReadOnlyCollection<int> videoIds, CancellationToken cancellationToken = default) =>
        (await PreviewAsync(videoIds, cancellationToken).ConfigureAwait(false)).Summary;

    internal Task<(VideoFilesPlan Summary, Dictionary<string, long> Paths)> PreviewAsync(
        IReadOnlyCollection<int> videoIds, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var (videos, usedElsewhere) = await LoadAsync(videoIds, cancellationToken).ConfigureAwait(false);
            var paths = new Dictionary<string, long>(StringComparer.Ordinal);
            var shared = 0;
            long bytes = 0;
            var counted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var video in videos)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var owned = FilesOf(video, _downloadFolder());
                foreach (var file in owned.Files.Where(counted.Add))
                {
                    if (usedElsewhere(file) || (owned.VideoFile != null && usedElsewhere(owned.VideoFile)))
                    {
                        shared++;
                        continue;
                    }

                    paths[file] = SizeOf(file);
                    bytes += paths[file];
                }
            }

            return (new VideoFilesPlan(videos.Count, paths.Count, bytes, shared), paths);
        }, cancellationToken);

    /// <summary>Removes the videos from the library; with <paramref name="deleteFiles"/> also their files.</summary>
    public Task<VideoRemovalResult> RemoveAsync(
        IReadOnlyCollection<int> videoIds,
        bool deleteFiles,
        IProgress<BatchOperationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        RemoveAsync(videoIds, deleteFiles, progress, cancellationToken, null);

    internal async Task<VideoRemovalResult> RemoveAsync(
        IReadOnlyCollection<int> videoIds, bool deleteFiles, IProgress<BatchOperationProgress>? progress,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, long>? confirmedFiles)
    {
        _logger.LogInformation("Removing {Count} videos from the library: DeleteFiles={DeleteFiles}", videoIds.Count, deleteFiles);
        // Before the files are looked up: a running download still changes them
        await RemovedVideoDownloads.LeaveQueueAsync(_contextFactory, videoIds, _leaveQueue, cancellationToken).ConfigureAwait(false);
        var (videos, usedElsewhere) = await LoadAsync(videoIds, cancellationToken).ConfigureAwait(false);

        var removed = new List<int>();
        var problems = new List<string>();
        int trashed = 0, deleted = 0;
        long freed = 0;
        for (var i = 0; i < videos.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var video = videos[i];
            progress?.Report(new BatchOperationProgress
            {
                TotalItems = videos.Count,
                CompletedItems = i,
                CurrentItem = video.Title,
                Status = Loc.T(deleteFiles ? "Library.RemovingVideosAndFiles" : "Library.RemovingVideosStatus")
            });

            if (deleteFiles)
            {
                var outcome = await Task.Run(() => DeleteFiles(video, usedElsewhere, confirmedFiles), cancellationToken).ConfigureAwait(false);
                trashed += outcome.Trashed;
                deleted += outcome.Deleted;
                freed += outcome.Bytes;
                if (outcome.Problem != null)
                {
                    problems.Add($"{video.Title}: {outcome.Problem}");
                    _logger.LogWarning("Kept VideoId={VideoId} in the library: {Problem}", video.Id, outcome.Problem);
                    continue;
                }
            }

            try
            {
                await RemoveRowAsync(video.Id, cancellationToken).ConfigureAwait(false);
                removed.Add(video.Id);
                _gone.Add(video.Id);
                _logger.LogInformation("Removed from the library: VideoId={VideoId}, Title={Title}", video.Id, video.Title);
            }
            catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException)
            {
                problems.Add(Loc.F("Library.CouldNotRemoveFromLibrary", video.Title, ex.Message));
                _logger.LogError(ex, "Could not remove VideoId={VideoId} from the library", video.Id);
            }
        }

        progress?.Report(new BatchOperationProgress
        {
            TotalItems = videos.Count,
            CompletedItems = videos.Count,
            Status = Loc.T("Library.RemoveComplete")
        });
        _logger.LogInformation(
            "Removed {Removed} of {Count} videos from the library: FilesTrashed={Trashed}, FilesDeleted={Deleted}, Freed={Freed}, Kept={Kept}",
            removed.Count, videos.Count, trashed, deleted, DiskSpace.Format(freed), problems.Count);
        return new VideoRemovalResult(removed, trashed, deleted, freed, problems);
    }

    /// <summary>
    /// Deletes only the video files of these videos and their unfinished downloads, and keeps the videos in the
    /// library with their details, thumbnail, info file, description and subtitles. Each video is then shown as not
    /// downloaded (<see cref="Video.FileRemovedAt"/>), and Download again gets it back. A file another library video
    /// uses is kept; that video keeps it. When a video file can't be deleted, or its drive is not connected, the video
    /// is left as it was. <see cref="VideoRemovalResult.RemovedIds"/> lists the videos whose file went.
    /// </summary>
    public async Task<VideoRemovalResult> DeleteVideoFilesAsync(
        IReadOnlyCollection<int> videoIds,
        IProgress<BatchOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Deleting the video files of {Count} videos, keeping them in the library", videoIds.Count);
        var (videos, usedElsewhere) = await LoadAsync(videoIds, cancellationToken).ConfigureAwait(false);

        var changed = new List<int>();
        var problems = new List<string>();
        int trashed = 0, deleted = 0;
        long freed = 0;
        for (var i = 0; i < videos.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var video = videos[i];
            progress?.Report(new BatchOperationProgress
            {
                TotalItems = videos.Count,
                CompletedItems = i,
                CurrentItem = video.Title,
                Status = Loc.T("Library.DeletingVideoFiles")
            });

            if (string.IsNullOrWhiteSpace(video.FilePath) && string.IsNullOrWhiteSpace(video.PartialFilePath))
            {
                _logger.LogInformation("VideoId={VideoId} has no video file to delete", video.Id);
                continue;
            }

            var outcome = await Task.Run(() => DeleteVideoFileOnly(video, usedElsewhere), cancellationToken).ConfigureAwait(false);
            trashed += outcome.Trashed;
            deleted += outcome.Deleted;
            freed += outcome.Bytes;
            if (outcome.Problem != null)
            {
                problems.Add($"{video.Title}: {outcome.Problem}");
                _logger.LogWarning("Kept the file of VideoId={VideoId}: {Problem}", video.Id, outcome.Problem);
                continue;
            }

            try
            {
                await MarkFileRemovedAsync(video.Id, cancellationToken).ConfigureAwait(false);
                changed.Add(video.Id);
                _logger.LogInformation("Deleted the video file of VideoId={VideoId}, Title={Title}; it stays in the library",
                    video.Id, video.Title);
            }
            catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException)
            {
                problems.Add(Loc.F("Library.CouldNotDeleteVideoFiles", $"{video.Title}: {ex.Message}"));
                _logger.LogError(ex, "Could not mark VideoId={VideoId} as not downloaded", video.Id);
            }
        }

        progress?.Report(new BatchOperationProgress
        {
            TotalItems = videos.Count,
            CompletedItems = videos.Count,
            Status = Loc.T("Library.RemoveComplete")
        });
        _logger.LogInformation(
            "Deleted the video files of {Changed} of {Count} videos: FilesTrashed={Trashed}, FilesDeleted={Deleted}, Freed={Freed}, Kept={Kept}",
            changed.Count, videos.Count, trashed, deleted, DiskSpace.Format(freed), problems.Count);
        return new VideoRemovalResult(changed, trashed, deleted, freed, problems);
    }

    /// <summary>The files "delete the video file only" deletes: the video file and its unfinished download.</summary>
    internal static (string? VideoFile, List<string> Files, string? Problem) VideoFilesOf(Video video, string? downloadFolder)
    {
        var files = new List<string>();
        var full = FullPath(video.FilePath, downloadFolder);
        if (full != null)
        {
            var root = DiskSpace.RootOf(full);
            var folder = Path.GetDirectoryName(full);
            if (root == null || !Directory.Exists(root) || folder == null || !Directory.Exists(folder))
                return (full, files, $"{Data.MisplacedVideoMover.DriveUnavailable} ({folder ?? full})");
            if (File.Exists(full))
                files.Add(full);
        }

        // An unfinished download is only ever a .part or .ytdl file, or a piece next to the video
        var partial = FullPath(video.PartialFilePath, downloadFolder);
        if (partial != null && File.Exists(partial) && IsUnfinishedDownload(partial))
            files.Add(partial);
        files.AddRange(WholeVideoForParts.FilesWith(partial));

        return (full, files.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), null);
    }

    /// <summary>A .part or .ytdl file, or a piece that is not a thumbnail, subtitle or other companion file.</summary>
    private static bool IsUnfinishedDownload(string file) =>
        Path.GetExtension(file) is var ext &&
        (ext.Equals(".part", StringComparison.OrdinalIgnoreCase) || ext.Equals(".ytdl", StringComparison.OrdinalIgnoreCase) ||
         !Data.MisplacedVideoMover.IsCompanionExtension(file));

    private FileOutcome DeleteVideoFileOnly(Video video, Func<string, bool> usedElsewhere)
    {
        var (videoFile, files, problem) = VideoFilesOf(video, _downloadFolder());
        if (problem != null)
            return new FileOutcome(problem, 0, 0, 0);

        int trashed = 0, deleted = 0;
        long bytes = 0;
        var failures = new List<string>();
        foreach (var file in files)
        {
            if (usedElsewhere(file))
            {
                _logger.LogInformation("Kept {File}: another library video uses it", file);
                continue;
            }

            try
            {
                var size = SizeOf(file);
                var outcome = _trash.Delete(file);
                bytes += size;
                if (outcome == TrashOutcome.Trashed)
                    trashed++;
                else
                    deleted++;
                _logger.LogInformation("{Action} {File} ({Size}) of VideoId={VideoId}",
                    outcome == TrashOutcome.Trashed ? "Moved to the trash" : "Deleted", file, DiskSpace.Format(size), video.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{Path.GetFileName(file)}: {ex.Message}");
                _logger.LogWarning("Could not delete {File} of VideoId={VideoId}: {Error}", file, video.Id, ex.Message);
            }
        }

        WholeVideoForParts.DeleteEmpty(FullPath(video.PartialFilePath, _downloadFolder()));
        if (videoFile != null && File.Exists(videoFile) && !usedElsewhere(videoFile))
            return new FileOutcome(Loc.F("Library.CouldNotDeleteTheFile", string.Join("; ", failures)), trashed, deleted, bytes);
        return new FileOutcome(null, trashed, deleted, bytes);
    }

    /// <summary>The video stays, shown as not downloaded: no file, no unfinished download, not missing.</summary>
    private async Task MarkFileRemovedAsync(int videoId, CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var video = await context.Videos.FindAsync(new object[] { videoId }, cancellationToken).ConfigureAwait(false);
        if (video == null)
            return;
        video.FileRemovedAt = DateTime.UtcNow;
        video.FilePath = null;
        video.PartialFilePath = null;
        video.IsMissing = false;
        video.MissingDetectedAt = null;
        video.MissingReason = null;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RemoveRowAsync(int videoId, CancellationToken cancellationToken)
    {
        if (_removeRow != null)
        {
            await _removeRow(videoId).ConfigureAwait(false);
            return;
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var video = await context.Videos.FindAsync(new object[] { videoId }, cancellationToken).ConfigureAwait(false);
        if (video == null)
            return;
        context.Videos.Remove(video);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The files, with their full paths, that library videos other than this one use.</summary>
    internal async Task<IReadOnlyList<string>> UsedByOthersAsync(int videoId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return [.. await UsedElsewhereAsync(context, [videoId], _downloadFolder(), cancellationToken).ConfigureAwait(false)];
    }

    private async Task<(List<Video> Videos, Func<string, bool> UsedElsewhere)> LoadAsync(
        IReadOnlyCollection<int> videoIds, CancellationToken cancellationToken)
    {
        var ids = videoIds.Distinct().ToList();
        if (ids.Count == 0)
            return (new List<Video>(), _ => false);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var videos = await context.Videos.AsNoTracking()
            .Include(v => v.SubtitleFiles)
            .Where(v => ids.Contains(v.Id))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Keep the order the user picked them in
        var order = ids.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
        videos.Sort((a, b) => order[a.Id].CompareTo(order[b.Id]));

        if (_videosOfFile is { } videosOfFile)
            return (videos, file => videosOfFile[file].Any(id => !order.ContainsKey(id) && !_gone.Contains(id)));
        return (videos, (await UsedElsewhereAsync(context, ids, _downloadFolder(), cancellationToken).ConfigureAwait(false)).Contains);
    }

    /// <summary>
    /// The files, with their full paths, that library videos other than <paramref name="ids"/> use: a file another video
    /// still uses (the same download listed twice) is never deleted.
    /// </summary>
    internal static async Task<HashSet<string>> UsedElsewhereAsync(
        MakeItOfflineDbContext context, IReadOnlyCollection<int> ids, string? downloadFolder, CancellationToken cancellationToken = default) =>
        (await UsedFilesAsync(context, ids, downloadFolder, cancellationToken).ConfigureAwait(false))
            .Select(f => f.File)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every file, with its full path, that a video other than <paramref name="except"/> uses.</summary>
    private static async Task<List<(int VideoId, string File)>> UsedFilesAsync(
        MakeItOfflineDbContext context, IReadOnlyCollection<int> except, string? downloadFolder, CancellationToken cancellationToken)
    {
        var idSet = except.ToHashSet();
        var others = await context.Videos.AsNoTracking()
            .Where(v => !idSet.Contains(v.Id) && (v.FilePath != null || v.UnlinkedFilePath != null || v.ThumbnailFilePath != null || v.InfoJsonPath != null || v.PartialFilePath != null || v.SeparateFiles != null))
            .Select(v => new { v.Id, v.FilePath, v.UnlinkedFilePath, v.ThumbnailFilePath, v.InfoJsonPath, v.PartialFilePath, v.SeparateFiles })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var subtitles = await context.SubtitleFiles.AsNoTracking().Where(s => !idSet.Contains(s.VideoId))
            .Select(s => new { s.VideoId, s.FilePath }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return others
            .SelectMany(v => new[] { v.FilePath, v.UnlinkedFilePath, v.ThumbnailFilePath, v.InfoJsonPath, v.PartialFilePath }
                .Concat(Data.SeparateFiles.Read(v.SeparateFiles)).Select(p => (v.Id, Path: p)))
            .Concat(subtitles.Select(s => (Id: s.VideoId, Path: (string?)s.FilePath)))
            .Select(f => (f.Id, File: FullPath(f.Path, downloadFolder)))
            .Where(f => f.File != null)
            .Select(f => (f.Id, f.File!))
            .ToList();
    }

    /// <summary>The videos that use each file, for a remover from <see cref="WithFilesReadOnceAsync"/>.</summary>
    private ILookup<string, int>? _videosOfFile;

    /// <summary>The videos this remover took out of the library since then.</summary>
    private readonly HashSet<int> _gone = [];

    /// <summary>
    /// A remover for many channels and playlists in a row, which reads the files of all videos once, now: a large
    /// library is otherwise read again for each.
    /// </summary>
    internal async Task<LibraryVideoRemover> WithFilesReadOnceAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var files = await UsedFilesAsync(context, [], _downloadFolder(), cancellationToken).ConfigureAwait(false);
        return new LibraryVideoRemover(_contextFactory, _trash, _logger, _downloadFolder, _removeRow, _mayDelete, _leaveQueue)
        {
            _videosOfFile = files.ToLookup(f => f.File, f => f.VideoId, StringComparer.OrdinalIgnoreCase)
        };
    }

    /// <summary>A video's files that are on disk now; <c>Problem</c> is set when its drive or folder is not there.</summary>
    internal static (string? VideoFile, List<string> Files, string? Problem) FilesOf(Video video, string? downloadFolder)
    {
        var files = new List<string>();
        var full = FullPath(string.IsNullOrEmpty(video.FilePath) ? video.UnlinkedFilePath : video.FilePath, downloadFolder);
        if (full != null)
        {
            var root = DiskSpace.RootOf(full);
            var folder = Path.GetDirectoryName(full);
            if (root == null || !Directory.Exists(root) || folder == null || !Directory.Exists(folder))
                return (full, files, $"{Data.MisplacedVideoMover.DriveUnavailable} ({folder ?? full})");

            if (File.Exists(full))
                files.Add(full);
            files.AddRange(Data.MisplacedVideoMover.CompanionFiles(full).Select(Path.GetFullPath));
        }

        foreach (var recorded in new[] { video.ThumbnailFilePath, video.InfoJsonPath, video.PartialFilePath }
                     .Concat(video.SubtitleFiles.Select(s => s.FilePath))
                     .Concat(Data.SeparateFiles.Read(video.SeparateFiles)))
        {
            // Only side files: a recorded path that points at anything else is not ours to delete
            var path = FullPath(recorded, downloadFolder);
            if (path != null && File.Exists(path) && Data.MisplacedVideoMover.IsCompanionExtension(path))
                files.Add(path);
        }

        files.AddRange(WholeVideoForParts.FilesWith(FullPath(video.PartialFilePath, downloadFolder)));
        return (full, files.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), null);
    }

    private sealed record FileOutcome(string? Problem, int Trashed, int Deleted, long Bytes);

    private FileOutcome DeleteFiles(Video video, Func<string, bool> usedElsewhere, IReadOnlyDictionary<string, long>? confirmedFiles)
    {
        var (videoFile, files, problem) = FilesOf(video, _downloadFolder());
        if (videoFile != null && usedElsewhere(videoFile))
            return new FileOutcome(null, 0, 0, 0);
        if (problem != null)
            return new FileOutcome(problem, 0, 0, 0);

        if (confirmedFiles != null && files.Any(file => !usedElsewhere(file) &&
            (!confirmedFiles.TryGetValue(file, out var expected) || expected != SizeOf(file))))
            return new FileOutcome(Loc.T("Library.SourceChanged"), 0, 0, 0);

        int trashed = 0, deleted = 0;
        long bytes = 0;
        var failures = new List<string>();
        foreach (var file in files)
        {
            if (usedElsewhere(file))
            {
                _logger.LogInformation("Kept {File}: another library video uses it", file);
                continue;
            }

            if (_mayDelete != null && !_mayDelete(file))
            {
                _logger.LogInformation("Kept {File} of VideoId={VideoId}: it is outside the folder being emptied", file, video.Id);
                continue;
            }

            try
            {
                var size = SizeOf(file);
                if (confirmedFiles != null && (!confirmedFiles.TryGetValue(file, out var expected) || expected != size))
                    return new FileOutcome(Loc.T("Library.SourceChanged"), trashed, deleted, bytes);
                var outcome = _trash.Delete(file);
                bytes += size;
                if (outcome == TrashOutcome.Trashed)
                    trashed++;
                else
                    deleted++;
                _logger.LogInformation("{Action} {File} ({Size}) of VideoId={VideoId}",
                    outcome == TrashOutcome.Trashed ? "Moved to the trash" : "Deleted", file, DiskSpace.Format(size), video.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{Path.GetFileName(file)}: {ex.Message}");
                _logger.LogWarning("Could not delete {File} of VideoId={VideoId}: {Error}", file, video.Id, ex.Message);
                if (file == videoFile)
                    break;
            }
        }

        WholeVideoForParts.DeleteEmpty(FullPath(video.PartialFilePath, _downloadFolder()));
        if (failures.Count != 0 || (videoFile != null && File.Exists(videoFile) &&
            (_mayDelete == null || _mayDelete(videoFile))))
            return new FileOutcome(Loc.F("Library.CouldNotDeleteTheFile", string.Join("; ", failures)), trashed, deleted, bytes);

        return new FileOutcome(null, trashed, deleted, bytes);
    }

    internal static string? FullPath(string? path, string? downloadFolder)
    {
        var resolved = VideoPlayerService.ResolveVideoFilePath(path, downloadFolder);
        if (resolved == null)
            return null;
        try
        {
            return Path.GetFullPath(resolved);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static long SizeOf(string file)
    {
        try
        {
            return new FileInfo(file).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
