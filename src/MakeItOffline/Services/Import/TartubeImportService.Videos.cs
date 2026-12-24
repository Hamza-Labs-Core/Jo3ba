using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>
/// Importing Tartube's videos: new ones are added with their file, and ones that are in the library already get what
/// they lack. A video is known by its address, in any form the site has for it; one without an address (Tartube's Refresh adds those for files it finds)
/// by its file.
/// </summary>
public partial class TartubeImportService
{
    private const int VideoBatchSize = 500;

    private async Task ImportVideosAsync(
        List<(TartubeMediaObject Video, TartubeMediaObject? Parent)> videos,
        ImportOptions options,
        ImportStatistics stats,
        TartubeIdMapping idMapping,
        IProgress<ImportProgress>? progress,
        TartubeFolderTree? folderTree = null)
    {
        // The same import time for the marks of every video
        var importTime = DateTime.UtcNow;
        // Those with an address first, so that a copy of one without an address does not come before it
        var entries = videos.Select(v => new TartubeVideoEntry(v.Video, v.Parent)).OrderBy(e => string.IsNullOrWhiteSpace(e.Video.Source)).ToList();
        // A video in both a channel and a playlist is in Tartube twice, and only one of them may have the file
        var copies = entries.Where(e => !string.IsNullOrWhiteSpace(e.Video.Source))
            .ToLookup(e => SubscriptionEntries.KeyOf(e.Video.Source!), StringComparer.Ordinal);
        var finder = new TartubeFileFinder(options.TartubeDownloadsPath, folderTree);
        await Task.Run(() => finder.Reserve(entries));
        var known = new Dictionary<string, (int Id, bool HasFile)>(StringComparer.Ordinal);
        foreach (var row in await _dbContext.Videos.AsNoTracking().OrderBy(v => v.Id)
                     .Select(v => new { v.Id, v.Url, v.FilePath, v.UnlinkedFilePath }).ToListAsync())
        {
            var key = row.Url.Length > 0 ? SubscriptionEntries.KeyOf(row.Url) : null;
            var hasFile = !string.IsNullOrEmpty(row.FilePath);
            if (key != null && (!known.TryGetValue(key, out var other) || (hasFile && !other.HasFile)))
                known[key] = (row.Id, hasFile);
            // A file that Tartube says is another's is free for that one: this video loses it below
            if (!hasFile || key == null || !copies.Contains(key) || !finder.BelongsToAnother(row.FilePath!, [.. copies[key]]))
                finder.AddLinked(hasFile ? row.FilePath : row.UnlinkedFilePath, row.Id);
        }

        var disk = new StoredFiles(options.TartubeDownloadsPath);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var withoutFile = 0;
        var current = 0;

        foreach (var batch in entries.Chunk(VideoBatchSize))
        {
            var ids = batch.Where(e => !string.IsNullOrWhiteSpace(e.Video.Source))
                .Select(e => known.GetValueOrDefault(SubscriptionEntries.KeyOf(e.Video.Source!)).Id).Distinct().ToList();
            var rows = await _dbContext.Videos.Where(v => ids.Contains(v.Id)).ToDictionaryAsync(v => v.Id);
            var added = new List<(Video Video, TartubeVideoEntry Entry)>();
            var comments = new List<(int VideoId, IReadOnlyList<VideoComment> Comments)>();

            foreach (var entry in batch)
            {
                current++;
                var source = entry.Video;
                try
                {
                    Video? existing;
                    TartubeFoundFile? file;
                    IReadOnlyList<TartubeVideoEntry> all;
                    if (string.IsNullOrWhiteSpace(source.Source))
                    {
                        all = [entry];
                        if (finder.IsCopyWithoutAddress(entry))
                        {
                            stats.SkippedVideos++;
                            continue;
                        }

                        file = finder.Find(all, includeLinked: true);
                        if (file == null || finder.IsTakenNow(file.Path))
                        {
                            // Without an address and without a file there is nothing to keep
                            withoutFile += file == null ? 1 : 0;
                            stats.SkippedVideos++;
                            continue;
                        }

                        existing = finder.LinkedVideo(file.Path) is { } id ? await _dbContext.Videos.FindAsync(id) : null;
                    }
                    else
                    {
                        var key = SubscriptionEntries.KeyOf(source.Source);
                        all = copies[key].ToList();
                        if (!seen.Add(key))
                        {
                            stats.SkippedVideos++;
                            continue;
                        }

                        existing = rows.GetValueOrDefault(known.GetValueOrDefault(key).Id);
                        file = existing == null || options.RescanFilePaths || LacksFile(existing, disk) || HasFileOfAnother(finder, existing, all)
                            ? finder.Find(all, existing?.Id)
                            : null;
                    }

                    // The channel of whichever copy is in one: a playlist's copy may come first
                    var channel = all.Select(c => c.Parent).FirstOrDefault(p => p != null && idMapping.GetChannelId(p.DbId) != null);
                    var mapped = _mapper.MapDetails(source, channel ?? entry.Parent, idMapping);
                    if (existing != null)
                        MapVideoIds(all, existing.Id, idMapping);
                    if (existing == null)
                    {
                        if (source.DlFlag == true || file != null)
                            _mapper.ApplyFile(mapped, all, file, finder, entry.Parent, importTime);
                        if (file != null)
                            finder.Link(file, null);
                        if (options.ImportUserMarks)
                        {
                            stats.CountMarks(ApplyMarksOfCopies(mapped, all, importTime, includeNew: true));
                            mapped.TartubeMarksAt = importTime;
                        }

                        // Library folders are given by address, so a video without one gets its folder here
                        if (mapped.Url.Length == 0 && options.ImportFolders && folderTree?.FolderOfVideo(source) is { } folder)
                            mapped.FolderId = idMapping.GetFolderId(folder);
                        added.Add((mapped, entry));
                        stats.ImportedVideos++;
                        CountFile(stats, all, file != null);
                        continue;
                    }

                    var filled = _mapper.FillGaps(existing, mapped);
                    var hasFileOfAnother = HasFileOfAnother(finder, existing, all);
                    if (TartubeDataMapper.HasOldDate(existing, all))
                    {
                        // Auto-delete counts from now at the earliest, not from Tartube's date
                        existing.FileAddedAt = importTime;
                        filled = true;
                    }

                    if (options.RescanFilePaths && (file != null || source.DlFlag == true))
                    {
                        // A file elsewhere, on a drive that may be away, is not lost because Tartube's folder does not have it
                        if (file != null || hasFileOfAnother || (existing.FileRemovedAt == null && (string.IsNullOrEmpty(existing.FilePath) || disk.IsGone(existing.FilePath))))
                            _mapper.ApplyFile(existing, all, file, finder, entry.Parent, importTime);
                        stats.FilesRescanned++;
                        filled = true;
                    }
                    else if (file == null && hasFileOfAnother)
                    {
                        _logger?.LogInformation("Video {VideoId} ({Title}) had the file of another Tartube video, and loses it: {Path}",
                            existing.Id, existing.Title, existing.FilePath);
                        TartubeDataMapper.TakeFileAway(existing);
                        filled = true;
                    }
                    else if (file != null && (hasFileOfAnother || LacksFile(existing, disk)))
                    {
                        _logger?.LogInformation("Found the file of video {VideoId} ({Title}) that is in the library: {Path} (was {Before})",
                            existing.Id, existing.Title, file.Path, existing.FilePath ?? "none");
                        existing.ThumbnailFilePath = null;
                        existing.InfoJsonPath = null;
                        _mapper.ApplyFile(existing, all, file, finder, entry.Parent, importTime);
                        filled = true;
                    }

                    if (file != null)
                        finder.Link(file, existing.Id);
                    if (!options.SkipDuplicates)
                    {
                        _mapper.Update(existing, mapped);
                        filled = true;
                    }

                    // Once: a mark that was taken off in Jo3ba since does not come back
                    if (options.ImportUserMarks && existing.TartubeMarksAt == null)
                    {
                        if (!TartubeDataMapper.WasImported(existing, all))
                            stats.CountMarks(ApplyMarksOfCopies(existing, all, importTime, includeNew: false));
                        existing.TartubeMarksAt = importTime;
                    }

                    if (TartubeDataMapper.CommentsOf(source) is { Count: > 0 } thread)
                        comments.Add((existing.Id, thread));
                    if (filled)
                    {
                        stats.UpdatedVideos++;
                        CountFile(stats, all, !string.IsNullOrEmpty(existing.FilePath));
                    }
                    else
                    {
                        stats.SkippedVideos++;
                    }
                }
                catch (Exception ex)
                {
                    stats.FailedVideos++;
                    stats.Errors.Add($"Failed to import video {source.DbId}: {ex.Message}");
                    _logger?.LogError(ex, "Failed to import video {Name}", source.Name);
                }
            }

            await _videoRepository.AddBatchAsync(added.Select(a => a.Video));
            await _dbContext.SaveChangesAsync();
            _dbContext.ChangeTracker.Clear();
            foreach (var (video, entry) in added)
                MapVideoIds(video.Url.Length == 0 ? [entry] : copies[SubscriptionEntries.KeyOf(video.Url)], video.Id, idMapping);

            comments.AddRange(added.Select(a => (a.Video.Id, TartubeDataMapper.CommentsOf(a.Entry.Video))).Where(c => c.Item2.Count > 0));
            await KeepCommentsAsync(comments, stats);

            progress?.Report(new ImportProgress
            {
                Phase = ImportPhase.ImportingVideos,
                Current = current,
                Total = stats.TotalVideos,
                Message = $"Importing videos... ({current}/{stats.TotalVideos})"
            });
        }

        if (withoutFile > 0)
        {
            stats.Warnings.Add($"{withoutFile} videos have no address and no file on disk, and were not imported");
            _logger?.LogWarning("{Count} Tartube videos have no address and no file on disk; not imported", withoutFile);
        }

        _logger?.LogInformation("Imported {Imported} videos, updated {Updated}, skipped {Skipped}, failed {Failed}",
            stats.ImportedVideos, stats.UpdatedVideos, stats.SkippedVideos, stats.FailedVideos);
        _logger?.LogInformation("Tartube marks kept: {Marks}; new in Tartube: {NewInTartube} (only newly imported videos become new)",
            stats.MarkedVideosSummary, videos.Count(v => v.Video.NewFlag == true));
        _logger?.LogInformation("Files found: {Found}, missing: {Missing}, looked up again: {Rescanned}",
            stats.FilesFound, stats.FilesMissing, stats.FilesRescanned);
    }

    private static void MapVideoIds(IEnumerable<TartubeVideoEntry> copies, int videoId, TartubeIdMapping idMapping)
    {
        foreach (var copy in copies)
            idMapping.AddVideoMapping(copy.Video.DbId, videoId);
    }

    /// <summary>
    /// Puts the videos in the playlists that hold them in Tartube, in its order: by the index of the site, and those
    /// without one after them as Tartube lists them. A video that is in the playlist already stays where it is, and
    /// missing ones come after those. Nothing in Jo3ba takes a single video out of a playlist, so a missing one was
    /// never there (earlier versions made no links) or its video was removed from the library and is imported again.
    /// </summary>
    private async Task LinkPlaylistVideosAsync(
        List<TartubeMediaObject> playlists,
        List<(TartubeMediaObject Video, TartubeMediaObject? Parent)> videos,
        ImportStatistics stats,
        TartubeIdMapping idMapping)
    {
        // By address: Tartube may have a playlist twice, which is one here
        var members = videos.Where(v => v.Parent is { IsPlaylist: true } && !string.IsNullOrWhiteSpace(v.Parent.Source))
            .ToLookup(v => v.Parent!.Source!, v => v.Video, StringComparer.Ordinal);
        foreach (var playlist in playlists)
        {
            if (idMapping.GetPlaylistId(playlist.DbId) is not { } playlistId)
                continue;
            var ids = members[playlist.Source!]
                .OrderBy(v => v.Index ?? int.MaxValue).ThenBy(v => v.ChildPosition ?? int.MaxValue)
                .Select(v => idMapping.GetVideoId(v.DbId)).OfType<int>().ToList();
            if (ids.Count == 0)
                continue;

            try
            {
                var added = await _playlistRepository.AddVideosAsync(playlistId, ids);
                stats.RelationshipsCreated += added;
                _logger?.LogDebug("Tartube playlist {Name}: {Added} of {Count} videos added to playlist {PlaylistId}",
                    playlist.Name, added, ids.Count, playlistId);
            }
            catch (Exception ex)
            {
                stats.Errors.Add($"Failed to add the videos of playlist {playlist.Name}: {ex.Message}");
                _logger?.LogError(ex, "Failed to add the videos of Tartube playlist {Name}", playlist.Name);
            }
        }

        _logger?.LogInformation("Added {Count} videos to {Playlists} playlists", stats.RelationshipsCreated, playlists.Count);
    }

    /// <summary>
    /// Whether the video has no file, or one that is gone, and nobody took it away on purpose: not a video marked as not
    /// downloaded, nor one whose file auto-delete removed, nor one being downloaded now.
    /// </summary>
    private static bool LacksFile(Video video, StoredFiles disk) =>
        string.IsNullOrEmpty(video.UnlinkedFilePath) && video.MarkedNotDownloadedAt == null && video.FileRemovedAt == null &&
        video.Status != DownloadStatus.Downloading && (string.IsNullOrEmpty(video.FilePath) || disk.IsGone(video.FilePath));

    /// <summary>Whether the files the library knows are there; each drive is asked for once.</summary>
    private sealed class StoredFiles(string? downloadsPath)
    {
        private readonly Dictionary<string, bool> _drives = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The file is not there, and its drive is: one that is not connected says nothing about it.</summary>
        public bool IsGone(string path)
        {
            if (LibraryVideoRemover.FullPath(path, downloadsPath) is not { } full || DiskSpace.RootOf(full) is not { } root)
                return false;
            if (!_drives.TryGetValue(root, out var there))
                _drives[root] = there = Directory.Exists(root);
            if (!there || File.Exists(full))
                return false;
            // Elsewhere than on Windows a drive is a folder, which stays or goes when it is taken off
            return OperatingSystem.IsWindows() || !MountFolders.Any(f => full.StartsWith(f, StringComparison.Ordinal)) || Directory.Exists(Path.GetDirectoryName(full));
        }

        private static readonly string[] MountFolders = ["/media/", "/mnt/", "/run/media/", "/Volumes/"];
    }

    private const int PathBatchSize = 500;

    /// <summary>
    /// Earlier versions stored paths inside Tartube's folder without that folder, which made it the app's download folder
    /// at the end. An import of another library changes that folder, so every path becomes a full one first.
    /// </summary>
    private async Task StoreFullPathsAsync(ImportOptions options)
    {
        string? Full(string? stored)
        {
            if (string.IsNullOrEmpty(stored) || Path.IsPathRooted(stored))
                return stored;
            // An import that was stopped left paths in Tartube's folder, which was not the download folder yet
            var folders = new[] { options.DownloadFolder, options.TartubeDownloadsPath }.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
            var paths = folders.Select(f => LibraryVideoRemover.FullPath(stored, f)).OfType<string>().ToList();
            return paths.FirstOrDefault(File.Exists) ?? paths.FirstOrDefault() ?? stored;
        }

        var relative = (await _dbContext.Videos.AsNoTracking().Where(v => v.FilePath != null || v.UnlinkedFilePath != null)
                .Select(v => new { v.Id, v.FilePath, v.UnlinkedFilePath }).ToListAsync())
            .Where(v => Full(v.FilePath) != v.FilePath || Full(v.UnlinkedFilePath) != v.UnlinkedFilePath).Select(v => v.Id).ToList();
        foreach (var ids in relative.Chunk(PathBatchSize))
        {
            foreach (var video in await _dbContext.Videos.Where(v => ids.Contains(v.Id)).ToListAsync())
            {
                var unlinked = Full(video.UnlinkedFilePath);
                video.FilePath = Full(video.FilePath);
                video.UnlinkedFilePath = unlinked;
            }

            await _dbContext.SaveChangesAsync();
            _dbContext.ChangeTracker.Clear();
        }

        if (relative.Count > 0)
            _logger?.LogInformation("Stored the full path of {Count} videos before the import", relative.Count);
    }

    /// <summary>Counts and names what could not be read, in the result.</summary>
    private static void NoteUnreadable(TartubeExport export, ImportStatistics stats)
    {
        if (export.SkippedItems is not { Count: > 0 } skipped)
            return;
        const int named = 20;
        stats.UnreadableItems.AddRange(skipped);
        stats.Warnings.Add((skipped.Count == 1
                               ? "1 item of the Tartube database could not be read and was skipped: "
                               : $"{skipped.Count} items of the Tartube database could not be read and were skipped: ") +
                           string.Join(", ", skipped.Take(named)) + (skipped.Count > named ? ", …" : ""));
    }

    /// <summary>Earlier versions matched files by title, and gave "Part 2" the file of "Part 1".</summary>
    private static bool HasFileOfAnother(TartubeFileFinder finder, Video video, IReadOnlyList<TartubeVideoEntry> copies) =>
        !string.IsNullOrEmpty(video.FilePath) && finder.BelongsToAnother(video.FilePath, copies);

    private static void CountFile(ImportStatistics stats, IReadOnlyList<TartubeVideoEntry> copies, bool found)
    {
        if (found)
            stats.FilesFound++;
        else if (copies.Any(c => c.Video.DlFlag == true))
            stats.FilesMissing++;
    }

    private static ImportedMarks ApplyMarksOfCopies(Video target, IReadOnlyList<TartubeVideoEntry> copies, DateTime now, bool includeNew) =>
        copies.Aggregate(ImportedMarks.None, (marks, copy) => marks | TartubeDataMapper.ApplyUserMarks(target, copy.Video, now, includeNew));

    /// <summary>Keeps Tartube's saved comments for videos that have none in the library yet.</summary>
    private async Task KeepCommentsAsync(List<(int VideoId, IReadOnlyList<VideoComment> Comments)> comments, ImportStatistics stats)
    {
        if (comments.Count == 0)
            return;

        try
        {
            var ids = comments.Select(c => c.VideoId).ToList();
            var kept = (await _dbContext.VideoCommentThreads.Where(t => ids.Contains(t.VideoId)).Select(t => t.VideoId).ToListAsync()).ToHashSet();
            var indexed = (await _dbContext.VideoCommentTexts.Where(t => ids.Contains(t.VideoId) && t.CommentCount > 0).Select(t => t.VideoId).ToListAsync()).ToHashSet();
            foreach (var (videoId, thread) in comments.Where(c => !kept.Contains(c.VideoId)))
            {
                await CommentThreads.StoreAsync(_dbContext, videoId, thread, CancellationToken.None);
                if (!indexed.Contains(videoId))
                    await CommentSearchIndex.SaveAsync(_dbContext, videoId, thread, null, CancellationToken.None);
            }

            _logger?.LogInformation("Kept Tartube's comments of {Count} videos", comments.Count - kept.Count);
        }
        catch (Exception ex)
        {
            stats.Errors.Add($"Could not keep the comments of {comments.Count} videos: {ex.Message}");
            _logger?.LogError(ex, "Failed to keep Tartube comments of {Count} videos", comments.Count);
        }
    }
}
