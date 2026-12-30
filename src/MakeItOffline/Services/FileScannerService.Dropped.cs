using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What happened to files the user chose: the videos added, those that got their file back, and the rest.</summary>
/// <param name="Added">The new videos.</param>
/// <param name="Linked">Videos the library had without a file, which have it now.</param>
/// <param name="There">Files the library has already, or another copy of a video that has its file.</param>
/// <param name="Failed">Files that are gone, unfinished or cannot be read.</param>
public sealed record ChosenFilesResult(IReadOnlyList<Video> Added, IReadOnlyList<Video> Linked, int There, int Failed);

/// <summary>Adding the very files the user chose, as Tartube does with files dropped on its window.</summary>
public partial class FileScannerService
{
    /// <summary>
    /// Adds these files as videos; they stay where they are. A file of a video that waits for it (the address in its
    /// .info.json or the ID in its name says so) is linked to that video. Titles are not compared: the user chose the
    /// file, so one of the same name as another video is still added.
    /// </summary>
    /// <param name="files">The files.</param>
    /// <param name="adding">The app's own folders.</param>
    /// <param name="folderId">The library folder new videos go in, or null.</param>
    /// <param name="favorite">Whether new videos are favourites, as in a favourite library folder.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public async Task<ChosenFilesResult> AddFilesAsync(
        IReadOnlyList<string> files, NewVideoFiles adding, int? folderId = null, bool favorite = false, CancellationToken cancellationToken = default)
    {
        using var turn = await LibraryFileMoves.ScanAsync(cancellationToken);
        var chosen = files.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var there = new FilesThere();
        var fullPath = StoredPaths(OwnFolders(adding), there);
        var rows = await _context.Videos.AsNoTracking()
            .Select(v => new { v.Id, v.Url, v.FilePath, v.UnlinkedFilePath, v.ArchivePath, v.Status, v.ClipOfVideoId })
            .ToListAsync(cancellationToken);
        var taken = rows.SelectMany(v => new[] { fullPath(v.FilePath), fullPath(v.ArchivePath) }).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unlinked = rows.Where(v => !string.IsNullOrEmpty(v.UnlinkedFilePath))
            .DistinctBy(v => fullPath(v.UnlinkedFilePath), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(v => fullPath(v.UnlinkedFilePath)!, v => v.Id, StringComparer.OrdinalIgnoreCase);
        // A clip has its video's address, but is not that video
        var byAddress = rows.Where(v => v.ClipOfVideoId == null && v.Url.Length > 0 && !v.Url.Contains("#clip=", StringComparison.Ordinal))
            .GroupBy(v => SubscriptionEntries.KeyOf(v.Url), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var owners = await FolderOwners.LoadAsync(_context, FileScanScope.All, adding, [], cancellationToken);

        var added = new List<(Video Video, Source? Owner)>();
        var linked = new List<Video>();
        int known = 0, failed = 0;
        foreach (var path in chosen)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(path) || !MediaFileTypes.IsMedia(path) || IsUnfinished(path))
                {
                    _logger?.LogWarning("Not added, the file is gone, unfinished or no video or audio file: {Path}", path);
                    failed++;
                    continue;
                }

                if (taken.Contains(path))
                {
                    known++;
                    continue;
                }

                var disk = CompanionsOf(path);
                var details = disk.InfoJsonFor(path) is { } info ? ReadDetails(info) : null;
                var (owner, _) = owners.Of(path);
                var video = NewVideo(disk.Videos[0], owner, details, disk);
                var key = video.Url.Length > 0 ? SubscriptionEntries.KeyOf(video.Url) : null;
                var same = key == null ? null : byAddress.GetValueOrDefault(key);
                if (unlinked.TryGetValue(path, out var id) || (same != null && (id = same.Id) > 0))
                {
                    var own = rows.First(v => v.Id == id);
                    var hasFile = fullPath(own.FilePath) is { } recorded && there.Has(recorded);
                    // A running download writes its own file
                    if (hasFile || own.Status == DownloadStatus.Downloading)
                    {
                        known++;
                        continue;
                    }

                    var waiting = await _context.Videos.FirstAsync(v => v.Id == id, cancellationToken);
                    Link(waiting, path, disk);
                    linked.Add(waiting);
                    taken.Add(path);
                    _logger?.LogInformation("Chosen file linked to its video | VideoId={VideoId} | Title=\"{Title}\" | FilePath=\"{Path}\"", waiting.Id, waiting.Title, path);
                    continue;
                }

                // Two copies of one video, chosen together
                if (key != null && added.Any(a => a.Video.Url.Length > 0 && SubscriptionEntries.KeyOf(a.Video.Url) == key))
                {
                    known++;
                    continue;
                }

                video.FolderId = folderId;
                if (favorite && !video.IsFavorite)
                    (video.IsFavorite, video.FavoriteChangedAt) = (true, DateTime.UtcNow);
                taken.Add(path);
                added.Add((video, owner));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger?.LogWarning("Not added: {Path}: {Error}", path, ex.Message);
                failed++;
            }
        }

        await ReadLengthsAsync(added.Select(a => a.Video).Concat(linked).ToList(), cancellationToken);
        await owners.MarkFavoritesAsync(_context, added, cancellationToken);
        if (linked.Count > 0)
            await _context.SaveChangesAsync(cancellationToken);
        await SaveNewAsync(added, cancellationToken);
        _logger?.LogInformation("Chosen files: Files={Files}, Added={Added}, Linked={Linked}, There={There}, Failed={Failed}, FolderId={FolderId}",
            chosen.Count, added.Count, linked.Count, known, failed, folderId);
        return new ChosenFilesResult(added.Select(a => a.Video).ToList(), linked, known, failed);
    }

    /// <summary>One file with the thumbnail and .info.json beside it or in their folders; the rest of its folder is not read.</summary>
    private DiskFiles CompanionsOf(string file)
    {
        var disk = new DiskFiles();
        var folder = Path.GetDirectoryName(file) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(file);
        var stem = Path.Combine(folder, name);
        string? Find(string subFolder, string ending) =>
            new[] { stem + ending, Path.Combine(folder, subFolder, name + ending) }.FirstOrDefault(File.Exists);

        if (Find(CompanionFilePlacer.DataFolder, ".info.json") is { } info)
            disk.InfoJsons[stem] = info;
        if (ThumbnailExtensions.Select(e => Find(CompanionFilePlacer.ThumbnailFolder, e)).FirstOrDefault(f => f != null) is { } thumbnail)
            disk.Thumbnails[stem] = thumbnail;
        var normalized = NormalizeForMatching(name);
        disk.Add(new DiskVideo(file, normalized, ChannelFileFolders.IdFromFileName(file), Words(normalized)));
        return disk;
    }

    private async Task ReadLengthsAsync(IReadOnlyList<Video> videos, CancellationToken cancellationToken)
    {
        if (_readLength == null)
            return;
        await Parallel.ForEachAsync(videos.Where(v => v.Duration is not { Ticks: > 0 }),
            new ParallelOptions { MaxDegreeOfParallelism = LengthsAtOnce, CancellationToken = cancellationToken },
            async (video, token) =>
            {
                try
                {
                    if (await _readLength(video.FilePath!, token) is { Ticks: > 0 } length)
                        video.Duration = length;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger?.LogWarning("Could not read the length of {Path}: {Error}", video.FilePath, ex.Message);
                }
            });
    }
}
