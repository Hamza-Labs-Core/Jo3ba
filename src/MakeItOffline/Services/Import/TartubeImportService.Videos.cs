using System;
using System.Collections.Generic;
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
/// they lack. A video is known by its address; one without an address (Tartube's Refresh adds those for files it finds)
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
        var entries = videos.Select(v => new TartubeVideoEntry(v.Video, v.Parent)).ToList();
        var finder = new TartubeFileFinder(options.TartubeDownloadsPath, folderTree);
        await Task.Run(() => finder.Reserve(entries));
        foreach (var row in await _dbContext.Videos.AsNoTracking()
                     .Where(v => v.FilePath != null || v.UnlinkedFilePath != null)
                     .Select(v => new { v.Id, v.FilePath, v.UnlinkedFilePath }).ToListAsync())
        {
            finder.AddLinked(string.IsNullOrEmpty(row.FilePath) ? row.UnlinkedFilePath : row.FilePath, row.Id);
        }

        // A video in both a channel and a playlist is in Tartube twice, and only one of them may have the file
        var copies = entries.Where(e => !string.IsNullOrWhiteSpace(e.Video.Source))
            .ToLookup(e => e.Video.Source!, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var withoutFile = 0;
        var current = 0;

        foreach (var batch in entries.Chunk(VideoBatchSize))
        {
            var urls = batch.Select(e => e.Video.Source).Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u!).Distinct().ToList();
            var rows = (await _dbContext.Videos.Where(v => urls.Contains(v.Url)).OrderBy(v => v.Id).ToListAsync())
                .GroupBy(v => v.Url, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.FirstOrDefault(v => !string.IsNullOrEmpty(v.FilePath)) ?? g.First(), StringComparer.Ordinal);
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
                        all = copies[source.Source].ToList();
                        if (!seen.Add(source.Source))
                        {
                            stats.SkippedVideos++;
                            continue;
                        }

                        existing = rows.GetValueOrDefault(source.Source);
                        file = existing == null || options.RescanFilePaths || LacksFile(existing) || HasFileOfAnother(finder, existing, all)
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
                            _mapper.ApplyFile(mapped, all, file, finder, entry.Parent);
                        if (file != null)
                            finder.Link(file, null);
                        if (options.ImportUserMarks)
                            stats.CountMarks(ApplyMarksOfCopies(mapped, all, importTime, includeNew: true));
                        // Library folders are given by address, so a video without one gets its folder here
                        if (mapped.Url.Length == 0 && options.ImportFolders && folderTree?.FolderOfVideo(source) is { } folder)
                            mapped.FolderId = idMapping.GetFolderId(folder);
                        added.Add((mapped, entry));
                        stats.ImportedVideos++;
                        CountFile(stats, all, file != null);
                        continue;
                    }

                    var filled = _mapper.FillGaps(existing, mapped);
                    if (options.RescanFilePaths && (file != null || source.DlFlag == true))
                    {
                        _mapper.ApplyFile(existing, all, file, finder, entry.Parent);
                        stats.FilesRescanned++;
                        filled = true;
                    }
                    else if (file != null && (LacksFile(existing) || HasFileOfAnother(finder, existing, all)))
                    {
                        _logger?.LogInformation("Found the file of video {VideoId} ({Title}) that is in the library: {Path} (was {Before})",
                            existing.Id, existing.Title, file.Path, existing.FilePath ?? "none");
                        existing.ThumbnailFilePath = null;
                        existing.InfoJsonPath = null;
                        _mapper.ApplyFile(existing, all, file, finder, entry.Parent);
                        filled = true;
                    }

                    if (file != null)
                        finder.Link(file, existing.Id);
                    if (!options.SkipDuplicates)
                    {
                        _mapper.Update(existing, mapped);
                        filled = true;
                    }

                    if (options.ImportUserMarks)
                        stats.CountMarks(ApplyMarksOfCopies(existing, all, importTime, includeNew: false));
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
                MapVideoIds(video.Url.Length == 0 ? [entry] : copies[video.Url], video.Id, idMapping);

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
    /// Whether the video has no file and nobody took it away on purpose: not a video marked as not downloaded, nor one
    /// whose file auto-delete removed, nor one being downloaded now.
    /// </summary>
    private static bool LacksFile(Video video) =>
        string.IsNullOrEmpty(video.FilePath) && string.IsNullOrEmpty(video.UnlinkedFilePath) &&
        video.FileRemovedAt == null && video.Status != DownloadStatus.Downloading;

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
