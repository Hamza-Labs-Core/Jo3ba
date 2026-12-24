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

/// <summary>What moving the files of videos to their library folder did.</summary>
/// <param name="Folder">The folder on disk.</param>
/// <param name="Moved">Videos whose files moved.</param>
/// <param name="Problems">One line for each video whose files stayed, and why.</param>
public sealed record FolderFilesResult(string Folder, int Moved, IReadOnlyList<string> Problems);

/// <summary>
/// Moves the files of videos into the folder on disk of their library folder (LI4), as Tartube does: the library
/// folder "Music › Live" is <c>Music/Live</c> in the download folder. Used only while Settings → Library &amp; storage →
/// Move files with their library folder is on. A file is never overwritten: a video whose name is taken there stays.
/// </summary>
public sealed class LibraryFolderFiles
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly Func<string> _downloadFolder;
    private readonly ILoggerService _logger;
    private readonly VideoFileMover _mover;

    public LibraryFolderFiles(IDbContextFactory<MakeItOfflineDbContext> contextFactory, Func<string> downloadFolder, ILoggerService logger)
    {
        _contextFactory = contextFactory;
        _downloadFolder = downloadFolder;
        _logger = logger;
        _mover = new VideoFileMover(logger);
    }

    /// <summary>The folder on disk of a library folder, or null when the library folder is gone.</summary>
    public async Task<string?> FolderForAsync(int libraryFolderId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var folders = await context.Folders.AsNoTracking()
            .Select(f => new { f.Id, f.Name, f.ParentFolderId })
            .ToDictionaryAsync(f => f.Id, cancellationToken).ConfigureAwait(false);
        var names = new List<string>();
        var seen = new HashSet<int>();
        for (int? id = libraryFolderId; id is { } current && seen.Add(current) && folders.TryGetValue(current, out var folder); id = folder.ParentFolderId)
            names.Insert(0, DownloadService.SanitizeFolderName(folder.Name));
        return names.Count == 0 ? null : Path.Combine([_downloadFolder(), .. names]);
    }

    /// <summary>
    /// Moves the files of <paramref name="videoIds"/> into the folder on disk of <paramref name="libraryFolderId"/>.
    /// Videos without a file on disk, or already there, are left as they are. A temporary video moved out of the
    /// Temporary folder is kept from then on. Never throws for one video: its problem is listed.
    /// </summary>
    public async Task<FolderFilesResult> MoveAsync(IReadOnlyCollection<int> videoIds, int libraryFolderId, CancellationToken cancellationToken = default)
    {
        if (await FolderForAsync(libraryFolderId, cancellationToken).ConfigureAwait(false) is not { } target)
            return new FolderFilesResult(string.Empty, 0, []);

        _logger.LogInformation("Moving the files of {Count} videos to {Folder}", videoIds.Count, target);
        var moved = 0;
        var problems = new List<string>();
        foreach (var id in videoIds.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var video = await context.Videos.Include(v => v.SubtitleFiles)
                .FirstOrDefaultAsync(v => v.Id == id, cancellationToken).ConfigureAwait(false);
            if (video == null || LibraryVideoRemover.FullPath(video.FilePath, _downloadFolder()) is not { } file || !File.Exists(file) ||
                AppPaths.SamePath(Path.GetDirectoryName(file) ?? string.Empty, target))
                continue;
            // One that is not a full path is in the download folder
            video.FilePath = file;

            var done = new List<(string From, string To)>();
            try
            {
                if (_mover.MoveFiles(video, target, done, await SeparateFiles.SharedAsync(context, video, cancellationToken).ConfigureAwait(false)) is { } problem)
                {
                    problems.Add($"{video.Title}: {problem}");
                    _logger.LogWarning("Did not move VideoId={VideoId} to {Folder}: {Reason}", video.Id, target, problem);
                    continue;
                }

                video.IsTemporary = false;
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                moved++;
            }
            catch (Exception ex)
            {
                // The library still has the old paths, also when the save failed or was cancelled
                _mover.PutBack(done);
                if (ex is not (IOException or UnauthorizedAccessException or DbUpdateException))
                    throw;
                problems.Add($"{video.Title}: {ex.Message}");
                _logger.LogError(ex, "Could not move VideoId={VideoId} to {Folder}", video.Id, target);
            }
        }

        _logger.LogInformation("Moved the files of {Moved} videos to {Folder}; {Problems} stayed", moved, target, problems.Count);
        return new FolderFilesResult(target, moved, problems);
    }
}
