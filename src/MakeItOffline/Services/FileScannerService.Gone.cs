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

/// <summary>
/// Videos whose file is gone: like Tartube's "Refresh database", a scan marks them as not downloaded when it could read
/// the folder and the file is not in it. A folder that cannot be read says nothing about its files.
/// </summary>
public partial class FileScannerService
{
    private const int MarkBatchSize = 500;

    /// <summary>What a folder holds; <see cref="Names"/> is null when it is not there or cannot be read.</summary>
    internal sealed record FolderNames(bool IsThere, IReadOnlySet<string>? Names);

    /// <summary>Marks the videos that still have no file and whose folder shows that it is gone.</summary>
    private async Task MarkGoneAsync(
        IReadOnlyCollection<int> videoIds, FileScanScope scope, NewVideoFiles? adding, IReadOnlyList<string> roots,
        Func<string?, string?> fullPath, FileScanResult result, CancellationToken cancellationToken)
    {
        if (videoIds.Count == 0)
            return;

        var owners = await FolderOwners.LoadAsync(_context, scope, adding ?? new NewVideoFiles([]), roots, cancellationToken);
        // The old file of a video that is downloaded again now, or was when the app ended, waits elsewhere
        var setAside = (await _context.RedownloadCopies.AsNoTracking().Where(c => c.Files != null).Select(c => c.VideoId)
            .ToListAsync(cancellationToken)).ToHashSet();
        var folders = new Dictionary<string, FolderNames>(StringComparer.OrdinalIgnoreCase);
        FolderNames Read(string folder) => folders.TryGetValue(folder, out var known) ? known : folders[folder] = ReadNames(folder);
        var unreached = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var batch in videoIds.Except(setAside).Chunk(MarkBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Read again: the scan may have found the file meanwhile, or a download brought another
            var rows = await _context.Videos.AsNoTracking()
                .Where(v => batch.Contains(v.Id) && v.Status == DownloadStatus.Complete && v.FileRemovedAt == null && !v.IsTemporary)
                .Select(v => new { v.Id, v.FilePath }).ToListAsync(cancellationToken);
            var gone = new List<int>();
            foreach (var row in rows)
            {
                if (fullPath(row.FilePath) is not { } file || File.Exists(file))
                    continue;
                if (roots.FirstOrDefault(r => LibraryFolderRepair.IsInside(file, r)) is not { } root)
                {
                    // In no folder that was scanned; one that is not there was meant to be
                    if (result.MissingFolders.FirstOrDefault(r => LibraryFolderRepair.IsInside(file, r)) is { } missing)
                        unreached[missing] = unreached.GetValueOrDefault(missing) + 1;
                    continue;
                }

                var source = owners.SourceFolderOf(file, root);
                if (IsGone(file, source, Read, DiskSpace.IsInMountFolder))
                    gone.Add(row.Id);
                else
                    unreached[source] = unreached.GetValueOrDefault(source) + 1;
            }

            if (gone.Count == 0)
                continue;
            var videos = await _context.Videos.Where(v => gone.Contains(v.Id)).ToListAsync(cancellationToken);
            foreach (var video in videos)
            {
                _logger?.LogInformation("File gone, marked as not downloaded | VideoId={VideoId} | Title=\"{Title}\" | FilePath=\"{Path}\"",
                    video.Id, video.Title, video.FilePath);
                VideoMarks.SetNotDownloaded(video, DateTime.UtcNow);
            }

            await _context.SaveChangesAsync(cancellationToken);
            result.MarkedNotDownloaded += videos.Count;
            if (adding != null)
                _context.ChangeTracker.Clear();
        }

        result.UnreachedFolders = unreached.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList();
        result.VideosUnreached = unreached.Values.Sum();
        foreach (var (folder, count) in unreached)
            _logger?.LogWarning("File scan: folder not reachable, its {Count} videos stay as they are: {Folder}", count, folder);
    }

    /// <summary>
    /// Whether the file was deleted: the closest folder around it that is there can be read and does not list it, and that
    /// folder is <paramref name="source"/> or inside it.
    /// </summary>
    /// <param name="file">A file that cannot be opened.</param>
    /// <param name="source">The folder of its channel, playlist or library.</param>
    /// <param name="read">What a folder holds.</param>
    /// <param name="mayBeUnplugged">Whether the folder, when it is empty, can be where a drive was.</param>
    internal static bool IsGone(string file, string source, Func<string, FolderNames> read, Func<string, bool> mayBeUnplugged)
    {
        var missing = file;
        while (Path.GetDirectoryName(missing) is { Length: > 0 } folder)
        {
            var isSource = folder.Equals(source, StringComparison.OrdinalIgnoreCase);
            var content = read(folder);
            if (content.Names is { } names)
                // A name that is listed but cannot be opened leads to another drive
                return !names.Contains(Path.GetFileName(missing)) && !(isSource && names.Count == 0 && mayBeUnplugged(folder));
            if (content.IsThere || isSource)
                return false;
            missing = folder;
        }

        return false;
    }

    internal static FolderNames ReadNames(string folder)
    {
        try
        {
            return new FolderNames(true, Directory.EnumerateFileSystemEntries(folder).Select(e => Path.GetFileName(e)!)
                .ToHashSet(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase));
        }
        catch (DirectoryNotFoundException)
        {
            return new FolderNames(false, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FolderNames(true, null);
        }
    }
}
