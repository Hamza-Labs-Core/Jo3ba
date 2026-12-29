using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A library video in a group of duplicates; marked when it is a favourite, bookmarked or to watch later.</summary>
public sealed record DuplicateVideo(
    int Id,
    string Title,
    string Url,
    string? Channel,
    string? FilePath,
    long? SizeBytes,
    bool? FileExistsOnDisk = null,
    bool IsMarked = false)
{
    public string? Folder => string.IsNullOrEmpty(FilePath) ? null : Path.GetDirectoryName(FilePath);
}

/// <summary>Videos that are the same: by video ID, or by file contents.</summary>
public sealed record DuplicateGroup(string Reason, IReadOnlyList<DuplicateVideo> Videos);

/// <summary>
/// Finds the same video more than once in the library (after a Tartube import it can sit in two channels or
/// folders): by video ID, and on request by the contents of the files. Only files with no stored hash, and only
/// those whose size another file shares, are hashed; hashes are stored, so the next search is quick.
/// Removing a duplicate removes the library row; with "also delete files", the video and the side files the
/// library recorded or that belong to it by name (as <see cref="Data.MisplacedVideoMover"/> finds them), nothing else.
/// </summary>
public sealed class LibraryDuplicateFinder
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly IHashService _hashService;
    private readonly ILoggerService _logger;

    private readonly LibraryVideoRemover _remover;

    /// <param name="leaveQueue">Takes a removed duplicate's download off the queue.</param>
    public LibraryDuplicateFinder(IDbContextFactory<MakeItOfflineDbContext> contextFactory, IHashService hashService, ILoggerService logger,
        Func<IReadOnlyCollection<string>, Task>? leaveQueue = null, IFileTrash? trash = null, Func<string?>? downloadFolder = null)
    {
        _remover = new LibraryVideoRemover(contextFactory, trash ?? new FileTrash(logger), logger, downloadFolder, leaveQueue: leaveQueue);
        _contextFactory = contextFactory;
        _hashService = hashService;
        _logger = logger;
    }

    /// <summary>Loads a full video record by ID (e.g. to open it in the built-in player).</summary>
    public async Task<Models.Data.Video?> GetVideoAsync(int videoId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.Videos.AsNoTracking()
            .Include(v => v.Channel)
            .Include(v => v.SubtitleFiles)
            .FirstOrDefaultAsync(v => v.Id == videoId, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <param name="compareFiles">Also hash files of the same size and group identical ones.</param>
    /// <param name="progress">Files hashed so far, and how many will be.</param>
    /// <param name="cancellationToken">Cancels the scan.</param>
    /// <param name="checkFilesExist">Also verify on disk whether each duplicate's file exists.</param>
    public Task<IReadOnlyList<DuplicateGroup>> FindAsync(
        bool compareFiles,
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default,
        bool checkFilesExist = false) =>
        Task.Run(() => FindCoreAsync(compareFiles, checkFilesExist, progress, cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<DuplicateGroup>> FindCoreAsync(
        bool compareFiles,
        bool checkFilesExist,
        IProgress<(int Done, int Total)>? progress,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("Finding duplicate videos: CompareFiles={CompareFiles}, CheckFilesExist={CheckFilesExist}", compareFiles, checkFilesExist);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.Videos.AsNoTracking()
            .Select(v => new { v.Id, v.Title, v.Url, v.FilePath, v.FileHash, v.FileSizeBytes, IsMarked = v.IsFavorite || v.IsBookmarked || v.IsWatchLater, Channel = v.Channel != null ? v.Channel.Name : null })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var groups = new List<DuplicateGroup>();
        var byId = rows
            .Select(r => (Row: r, VideoId: DuplicateDetectionService.ExtractId(r.Url)))
            .Where(x => x.VideoId != null)
            .GroupBy(x => x.VideoId!, StringComparer.Ordinal)
            .Where(g => g.Count() > 1);

        foreach (var group in byId)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var videos = group.Select(x =>
            {
                bool? exists = checkFilesExist
                    ? (!string.IsNullOrEmpty(x.Row.FilePath) && File.Exists(x.Row.FilePath))
                    : null;
                return new DuplicateVideo(x.Row.Id, x.Row.Title, x.Row.Url, x.Row.Channel, x.Row.FilePath, x.Row.FileSizeBytes, exists, x.Row.IsMarked);
            }).ToList();
            groups.Add(new DuplicateGroup($"Same video ({group.Key})", videos));
        }

        if (compareFiles)
        {
            var hashes = rows.Where(r => !string.IsNullOrEmpty(r.FileHash)).ToDictionary(r => r.Id, r => r.FileHash!);
            var withFiles = new List<(int Id, string Title, string Url, string? Channel, string FilePath, long Size)>();
            var sizeCounts = new Dictionary<long, int>();

            foreach (var r in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(r.FilePath) || !File.Exists(r.FilePath))
                    continue;

                long len;
                try
                {
                    len = new FileInfo(r.FilePath).Length;
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                withFiles.Add((r.Id, r.Title, r.Url, r.Channel, r.FilePath, len));
                sizeCounts[len] = sizeCounts.TryGetValue(len, out var count) ? count + 1 : 1;
            }

            // O(N) lookup instead of O(N^2) nested scan
            var toHash = withFiles
                .Where(r => !hashes.ContainsKey(r.Id) && sizeCounts[r.Size] > 1)
                .ToList();

            var done = 0;
            progress?.Report((0, toHash.Count));
            foreach (var row in toHash)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var hash = await _hashService.CalculateSha256Async(row.FilePath, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(hash))
                {
                    hashes[row.Id] = hash;
                    await context.Videos.Where(v => v.Id == row.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(v => v.FileHash, hash), cancellationToken)
                        .ConfigureAwait(false);
                }

                progress?.Report((++done, toHash.Count));
            }

            var idGroups = groups.Select(g => g.Videos.Select(v => v.Id).ToHashSet()).ToList();
            foreach (var group in withFiles.Where(r => hashes.ContainsKey(r.Id)).GroupBy(r => hashes[r.Id]).Where(g => g.Count() > 1))
            {
                var ids = group.Select(r => r.Id).ToHashSet();
                if (idGroups.Any(set => set.SetEquals(ids)))
                    continue;
                groups.Add(new DuplicateGroup("Same file contents",
                    group.Select(r => new DuplicateVideo(r.Id, r.Title, r.Url, r.Channel, r.FilePath, r.Size, FileExistsOnDisk: true)).ToList()));
            }

            _logger.LogInformation("Hashed {Count} files to compare them", toHash.Count);
        }

        _logger.LogInformation("Duplicate videos found: {Groups} groups", groups.Count);
        return groups;
    }

    /// <summary>
    /// Removes a video from the library; with <paramref name="deleteFiles"/> also its file and its side files, to the
    /// Recycle Bin or Trash where the system allows. Duplicates can be two entries of the same file: a file another
    /// library video uses is kept (<see cref="LibraryVideoRemover"/>).
    /// </summary>
    public Task<VideoRemovalResult> RemoveAsync(int videoId, bool deleteFiles, CancellationToken cancellationToken = default) =>
        _remover.RemoveAsync([videoId], deleteFiles, cancellationToken: cancellationToken);

    /// <summary>
    /// Like Tartube's Tidy: removes copies that are not downloaded when another copy is, and deletes no file. Each pair is
    /// looked at again first: the copy must still have no file and no mark, and the kept one's file must be on the disk.
    /// The kept copy takes the removed one's places in playlists.
    /// </summary>
    /// <returns>The videos that were removed, and what went wrong.</returns>
    public Task<VideoRemovalResult> RemoveNotDownloadedAsync(IReadOnlyCollection<(int Copy, int Kept)> pairs, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var remove = new List<int>();
            await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                foreach (var some in pairs.Chunk(200))
                {
                    var ids = some.SelectMany(p => new[] { p.Copy, p.Kept }).Distinct().ToList();
                    var videos = await context.Videos.AsNoTracking().Where(v => ids.Contains(v.Id))
                        .Select(v => new { v.Id, v.FilePath, IsMarked = v.IsFavorite || v.IsBookmarked || v.IsWatchLater })
                        .ToDictionaryAsync(v => v.Id, cancellationToken).ConfigureAwait(false);
                    var going = some.Where(p => p.Copy != p.Kept &&
                        videos.TryGetValue(p.Copy, out var copy) && string.IsNullOrEmpty(copy.FilePath) && !copy.IsMarked &&
                        videos.TryGetValue(p.Kept, out var kept) && File.Exists(kept.FilePath)).ToDictionary(p => p.Copy, p => p.Kept);
                    var copies = going.Keys.ToList();
                    var keptIds = going.Values.Distinct().ToList();
                    var there = (await context.PlaylistVideos.AsNoTracking().Where(p => keptIds.Contains(p.VideoId))
                        .Select(p => new { p.PlaylistId, p.VideoId }).ToListAsync(cancellationToken).ConfigureAwait(false))
                        .Select(p => (p.PlaylistId, p.VideoId)).ToHashSet();
                    foreach (var place in await context.PlaylistVideos.AsNoTracking().Where(p => copies.Contains(p.VideoId))
                                 .ToListAsync(cancellationToken).ConfigureAwait(false))
                    {
                        if (there.Add((place.PlaylistId, going[place.VideoId])))
                            context.PlaylistVideos.Add(new Models.Data.PlaylistVideo
                            {
                                Playlist = null!,
                                Video = null!,
                                PlaylistId = place.PlaylistId,
                                VideoId = going[place.VideoId],
                                Position = place.Position,
                                AddedAt = place.AddedAt
                            });
                    }

                    await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    remove.AddRange(copies);
                }
            }

            _logger.LogInformation("Removing {Count} of {Asked} duplicates that are not downloaded", remove.Count, pairs.Count);
            return await _remover.RemoveAsync(remove, deleteFiles: false, cancellationToken: cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>What removing this video with its files would delete, and how many files another video keeps.</summary>
    public Task<VideoFilesPlan> PlanRemovalAsync(int videoId, CancellationToken cancellationToken = default) =>
        _remover.PlanAsync([videoId], cancellationToken);
}
