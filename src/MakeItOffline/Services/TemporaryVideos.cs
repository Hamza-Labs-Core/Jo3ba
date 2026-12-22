using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What emptying the Temporary folder did.</summary>
/// <param name="Removed">Videos taken out of the library.</param>
/// <param name="Kept">Temporary videos kept because their file is outside the Temporary folder (no longer temporary).</param>
/// <param name="FilesDeleted">Files deleted from the Temporary folder.</param>
/// <param name="Problems">One line for each video that could not be removed, and why.</param>
public sealed record TemporaryEmptyResult(int Removed, int Kept, int FilesDeleted, IReadOnlyList<string> Problems)
{
    public static readonly TemporaryEmptyResult Nothing = new(0, 0, 0, []);
}

/// <summary>What moving videos into or out of the Temporary folder did.</summary>
/// <param name="Moved">Videos whose mark (and files) changed.</param>
/// <param name="Skipped">One line for each video left as it was, and why.</param>
public sealed record TemporaryMoveResult(int Moved, IReadOnlyList<string> Skipped);

/// <summary>
/// The Temporary folder of the library, like Tartube's Temporary Videos folder: a folder named
/// <see cref="FolderName"/> inside the app's download folder. Videos are downloaded into it (Add Download → Temporary
/// download) or moved into it from the Library. When the app closes it is emptied (Settings → Library &amp; storage):
/// its videos leave the library and their files in the folder are deleted for good. A file outside the folder is
/// never touched: a temporary video whose file is somewhere else stays in the library and stops being temporary.
/// </summary>
public sealed class TemporaryVideos
{
    /// <summary>The folder's name inside the app's download folder (Tartube calls it "Temporary Videos" too).</summary>
    public const string FolderName = "Temporary Videos";

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;
    private readonly Func<string> _downloadFolder;
    private readonly IFileTrash _deleter;
    private readonly Func<int, Task>? _removeRow;

    /// <param name="downloadFolder">The app's download folder; the Temporary folder is inside it.</param>
    /// <param name="deleter">Deletes one file; by default for good (<see cref="PermanentDelete"/>).</param>
    /// <param name="removeRow">Takes one video out of the library; by default its row is deleted.</param>
    public TemporaryVideos(
        IDbContextFactory<MakeItOfflineDbContext> contextFactory,
        ILoggerService logger,
        Func<string> downloadFolder,
        IFileTrash? deleter = null,
        Func<int, Task>? removeRow = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _downloadFolder = downloadFolder ?? throw new ArgumentNullException(nameof(downloadFolder));
        _deleter = deleter ?? new PermanentDelete();
        _removeRow = removeRow;
    }

    /// <summary>The Temporary folder inside <paramref name="downloadFolder"/>.</summary>
    public static string FolderIn(string downloadFolder) => Path.Combine(downloadFolder, FolderName);

    /// <summary>The Temporary folder now (it follows the download folder in Settings).</summary>
    public string Folder => FolderIn(_downloadFolder());

    /// <summary>
    /// Whether <paramref name="path"/> is inside <paramref name="folder"/> (not the folder itself). Paths are compared
    /// in memory after <see cref="Path.GetFullPath(string)"/>, so other slashes and, on Windows, other casing match.
    /// </summary>
    public static bool IsInside(string? path, string folder)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(folder))
            return false;
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            return full.StartsWith(root, comparison) && full.Length > root.Length;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// Empties the Temporary folder: every temporary video whose file is in it (or that has no file) leaves the
    /// library, and its files in the folder are deleted. Temporary videos whose file is elsewhere are kept and stop
    /// being temporary. Never throws for one video: its problem is listed.
    /// </summary>
    public async Task<TemporaryEmptyResult> EmptyAsync(CancellationToken cancellationToken = default)
    {
        var folder = Folder;
        _logger.LogInformation("Emptying the Temporary folder: {Folder}", folder);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var temporary = await context.Videos.AsNoTracking()
            .Where(v => v.IsTemporary)
            .Select(v => new { v.Id, v.Title, v.FilePath })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (temporary.Count == 0)
        {
            _logger.LogInformation("The Temporary folder has no videos");
            return TemporaryEmptyResult.Nothing;
        }

        // Paths are compared here, in memory, never in SQL (stored paths can differ in casing and slashes)
        var outside = temporary.Where(v => !string.IsNullOrEmpty(v.FilePath) && !IsInside(v.FilePath, folder)).ToList();
        var inside = temporary.Except(outside).Select(v => v.Id).ToList();
        if (outside.Count > 0)
        {
            var keep = outside.Select(v => v.Id).ToList();
            await context.Videos.Where(v => keep.Contains(v.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.IsTemporary, false), cancellationToken)
                .ConfigureAwait(false);
            foreach (var video in outside)
                _logger.LogWarning("Kept temporary VideoId={VideoId} ({Title}): its file is outside the Temporary folder ({File})",
                    video.Id, video.Title, video.FilePath ?? string.Empty);
        }

        var remover = new LibraryVideoRemover(_contextFactory, _deleter, _logger, () => _downloadFolder(), _removeRow,
            mayDelete: file => IsInside(file, folder));
        // The folder deleted by hand (its drive still there): nothing is left to delete, the entries still go
        var folderGone = !Directory.Exists(folder) && DiskSpace.RootOf(folder) is { } root && Directory.Exists(root);
        var result = await remover.RemoveAsync(inside, deleteFiles: !folderGone, cancellationToken: cancellationToken).ConfigureAwait(false);
        RemoveEmptyFolders(folder);

        _logger.LogInformation(
            "Emptied the Temporary folder: Removed={Removed} of {Count}, FilesDeleted={Files}, KeptOutside={Kept}, Problems={Problems}",
            result.RemovedIds.Count, inside.Count, result.FilesDeleted + result.FilesTrashed, outside.Count, result.Problems.Count);
        return new TemporaryEmptyResult(result.RemovedIds.Count, outside.Count, result.FilesDeleted + result.FilesTrashed, result.Problems);
    }

    /// <summary>
    /// Moves videos into the Temporary folder: their file and the files that go with it move into it, and they are
    /// marked temporary. A video without a file on disk is only marked. A video is skipped, not overwritten, when a
    /// file of the same name is already there.
    /// </summary>
    public Task<TemporaryMoveResult> MoveInAsync(IReadOnlyCollection<int> videoIds, CancellationToken cancellationToken = default) =>
        MoveAsync(videoIds, temporary: true, cancellationToken);

    /// <summary>
    /// Keeps videos: they stop being temporary, and files in the Temporary folder move back to the download folder.
    /// </summary>
    public Task<TemporaryMoveResult> KeepAsync(IReadOnlyCollection<int> videoIds, CancellationToken cancellationToken = default) =>
        MoveAsync(videoIds, temporary: false, cancellationToken);

    private async Task<TemporaryMoveResult> MoveAsync(IReadOnlyCollection<int> videoIds, bool temporary, CancellationToken cancellationToken)
    {
        var folder = Folder;
        var target = temporary ? folder : _downloadFolder();
        _logger.LogInformation("{Action} {Count} videos: Folder={Folder}", temporary ? "Moving into the Temporary folder" : "Keeping",
            videoIds.Count, target);

        var moved = 0;
        var skipped = new List<string>();
        foreach (var id in videoIds.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var video = await context.Videos.Include(v => v.SubtitleFiles)
                .FirstOrDefaultAsync(v => v.Id == id, cancellationToken).ConfigureAwait(false);
            if (video == null || video.IsTemporary == temporary)
                continue;

            // Into the folder: files from anywhere. Out of it: only files that are in the folder move out
            var moveFiles = !string.IsNullOrEmpty(video.FilePath) && File.Exists(video.FilePath) &&
                            (temporary ? !IsInside(video.FilePath, folder) : IsInside(video.FilePath, folder));
            var done = new List<(string From, string To)>();
            try
            {
                var problem = moveFiles ? MoveFiles(video, target, done) : null;
                if (problem != null)
                {
                    skipped.Add($"{video.Title}: {problem}");
                    _logger.LogWarning("Did not move VideoId={VideoId} to {Folder}: {Reason}", video.Id, target, problem);
                    continue;
                }

                video.IsTemporary = temporary;
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                moved++;
                _logger.LogInformation("VideoId={VideoId} ({Title}) is {State}; files moved: {Moved}",
                    video.Id, video.Title, temporary ? "temporary" : "kept", moveFiles);
            }
            catch (Exception ex)
            {
                // The library still has the old paths, also when the save failed or was cancelled
                PutBack(done);
                if (ex is not (IOException or UnauthorizedAccessException or DbUpdateException))
                    throw;
                skipped.Add($"{video.Title}: {ex.Message}");
                _logger.LogError(ex, "Could not move VideoId={VideoId} to {Folder}", video.Id, target);
            }
        }

        _logger.LogInformation("{Action}: Moved={Moved}, Skipped={Skipped}", temporary ? "Moved into the Temporary folder" : "Kept",
            moved, skipped.Count);
        return new TemporaryMoveResult(moved, skipped);
    }

    /// <summary>
    /// Moves a video's file and its side files into <paramref name="targetFolder"/> and records the new paths on
    /// <paramref name="video"/> (not saved). What was moved is added to <paramref name="done"/>, also when a move
    /// fails, so that the caller can put it back (<see cref="PutBack"/>).
    /// </summary>
    /// <returns>Null when moved, otherwise why not.</returns>
    private string? MoveFiles(Video video, string targetFolder, List<(string From, string To)> done)
    {
        var videoFolder = Path.GetDirectoryName(video.FilePath!)!;
        var moves = new List<(string From, string To, Action<string> Save)>
        {
            (video.FilePath!, MisplacedVideoMover.Destination(video.FilePath!, videoFolder, targetFolder), path => video.FilePath = path)
        };
        AddIfPresent(video.ThumbnailFilePath, path => video.ThumbnailFilePath = path);
        AddIfPresent(video.InfoJsonPath, path => video.InfoJsonPath = path);
        AddIfPresent(video.PartialFilePath, path => video.PartialFilePath = path);
        foreach (var subtitle in video.SubtitleFiles)
            AddIfPresent(subtitle.FilePath, path => subtitle.FilePath = path);
        foreach (var companion in MisplacedVideoMover.CompanionFiles(video.FilePath!))
            AddIfPresent(companion, _ => { });

        var taken = moves.FirstOrDefault(m => File.Exists(m.To));
        if (taken.To != null)
            return Loc.F("Library.TemporaryNameTaken", taken.To);

        foreach (var (from, to, save) in moves)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to);
            done.Add((from, to));
            save(to);
            _logger.LogInformation("Moved {From} to {To}", from, to);
        }

        MisplacedVideoMover.RecordCompanions(video,
            done.Select(d => d.To).Where(to => !string.Equals(to, video.FilePath, StringComparison.OrdinalIgnoreCase)));
        return null;

        void AddIfPresent(string? path, Action<string> save)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path) &&
                !moves.Any(m => string.Equals(m.From, path, StringComparison.OrdinalIgnoreCase)))
                moves.Add((path, MisplacedVideoMover.Destination(path, videoFolder, targetFolder), save));
        }
    }

    private void PutBack(IEnumerable<(string From, string To)> done)
    {
        foreach (var (from, to) in done.Reverse())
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
    }

    /// <summary>Removes empty folders inside the Temporary folder (such as .thumbs); the folder itself stays.</summary>
    private void RemoveEmptyFolders(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                if (!Directory.EnumerateFileSystemEntries(sub).Any())
                    Directory.Delete(sub);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not tidy the Temporary folder {Folder}: {Error}", folder, ex.Message);
        }
    }
}

/// <summary>Deletes files for good, for the Temporary folder (as Tartube does), without the Recycle Bin or Trash.</summary>
public sealed class PermanentDelete : IFileTrash
{
    public TrashOutcome Delete(string path)
    {
        File.Delete(path);
        return TrashOutcome.Deleted;
    }
}
