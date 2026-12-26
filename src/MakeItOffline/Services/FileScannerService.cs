using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using FileMatchMethod = MakeItOffline.Avalonia.Models.FileMatchMethod;
using FileMatchRule = MakeItOffline.Avalonia.Models.FileMatchRule;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Which videos a scan looks for: one channel's, one playlist's, or (both null) every video in the library.</summary>
public sealed record FileScanScope(int? ChannelId = null, int? PlaylistId = null)
{
    public static FileScanScope All { get; } = new();
}

/// <summary>
/// Finds videos of the library that are already on disk: it looks through folders for finished video and audio files and links
/// each to its video, by the video's ID first (from the .info.json yt-dlp writes next to it, or "[ID]" in the file
/// name) and by its title otherwise. Unfinished downloads (.part files and the separate video and audio pieces yt-dlp
/// joins at the end) are never taken for a finished video.
/// </summary>
public partial class FileScannerService
{
    private static readonly string[] ThumbnailExtensions = [".jpg", ".jpeg", ".webp", ".png"];

    /// <summary>A piece yt-dlp downloads before joining video and audio: "title.f313.webm", "title.f137-1.mp4".</summary>
    private static readonly Regex FormatPiece = new(@"\.f\d+(-\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The first "id" of an .info.json, which is the video's own (yt-dlp writes it first).</summary>
    private static readonly Regex IdInInfoJson = new("\"id\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.Compiled);

    /// <summary>A title shorter than this (after cleaning) is only matched to a file of exactly that name.</summary>
    private const int ShortestTitleInsideName = 8;

    /// <summary>A file name this short is never taken as part of a longer title: "1", "Intro" or "Part 2" fit too many.</summary>
    private const int ShortestNameInsideTitle = 20;

    private readonly MakeItOfflineDbContext _context;
    private readonly ILogger<FileScannerService>? _logger;
    private readonly FileMatchRule _rule;
    private readonly Func<string, CancellationToken, Task<TimeSpan?>>? _readLength;

    /// <param name="context">The library.</param>
    /// <param name="logger">The log.</param>
    /// <param name="rule">How names are compared (Settings → Library &amp; storage); automatic when null.</param>
    /// <param name="readLength">Reads how long a file is (<see cref="LengthReader"/>); null reads no lengths.</param>
    public FileScannerService(MakeItOfflineDbContext context, ILogger<FileScannerService>? logger = null, FileMatchRule? rule = null,
        Func<string, CancellationToken, Task<TimeSpan?>>? readLength = null)
    {
        _readLength = readLength;
        _context = context;
        _logger = logger;
        _rule = rule ?? new FileMatchRule();
    }

    /// <summary>
    /// Scans one folder (and its subfolders) for every video in the library. With <paramref name="adding"/>, the files
    /// that match none are added as new videos.
    /// </summary>
    public Task<FileScanResult> ScanAndMatchFilesAsync(
        string downloadsPath,
        IProgress<FileScanProgress>? progress = null,
        CancellationToken cancellationToken = default,
        NewVideoFiles? adding = null) =>
        ScanAndMatchFilesAsync([downloadsPath], FileScanScope.All, progress, cancellationToken, adding);

    /// <summary>
    /// Scans folders (and their subfolders) for the videos in <paramref name="scope"/> whose file is missing, and
    /// links each one found; also finds thumbnails for videos that have a file but no thumbnail. Folders that are not
    /// there are listed in the result and skipped; the scan fails only when none of them is there. With
    /// <paramref name="adding"/>, a file that matches no video is added as a new one: in the scan of a channel or playlist the files in its own folder, else every file, each for the channel or playlist
    /// whose folder holds it. A video whose file is gone is marked as not downloaded, unless its folder cannot be reached;
    /// a file whose length or upload date is unknown gets them from its .info.json or from the file itself.
    /// </summary>
    public async Task<FileScanResult> ScanAndMatchFilesAsync(
        IReadOnlyList<string> folders,
        FileScanScope scope,
        IProgress<FileScanProgress>? progress = null,
        CancellationToken cancellationToken = default,
        NewVideoFiles? adding = null)
    {
        var result = new FileScanResult { StartTime = DateTime.UtcNow };

        try
        {
            using var turn = await LibraryFileMoves.ScanAsync(cancellationToken);
            var roots = OutermostFolders(folders);
            result.MissingFolders = roots.Where(f => !Directory.Exists(f)).ToList();
            roots = roots.Where(Directory.Exists).ToList();
            result.FoldersScanned = roots;
            _logger?.LogInformation("File scan started: Folders={Folders}, Missing={Missing}, ChannelId={ChannelId}, PlaylistId={PlaylistId}",
                roots.Count, result.MissingFolders.Count, scope.ChannelId, scope.PlaylistId);

            if (roots.Count == 0)
            {
                var missing = result.MissingFolders.Count > 0 ? string.Join(", ", result.MissingFolders) : "(no folder)";
                result.ErrorMessage = $"Directory not found: {missing}";
                _logger?.LogWarning("File scan stopped: no folder is there. Folders={Folders}", missing);
                return Finish(result, false);
            }

            progress?.Report(new FileScanProgress
            {
                Stage = ScanStage.LoadingDatabase,
                Message = "Loading videos from the library...",
                ProgressPercent = 0
            });

            var videos = await LoadVideosAsync(scope, cancellationToken);
            var channelFolders = await ChannelFileFolders.LoadAsync(_context, cancellationToken);
            var there = new FilesThere();
            // A path from the download folder on can be from any of them
            var bases = OwnFolders(adding).Concat(roots).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var fullPath = StoredPaths(bases, there);
            var maxParallel = Math.Clamp(Environment.ProcessorCount, 2, 8);
            var hasExisting = new bool[videos.Count];

            // Single-pass parallel File.Exists check avoids checking every video twice sequentially.
            Parallel.For(
                0,
                videos.Count,
                new ParallelOptions { MaxDegreeOfParallelism = maxParallel, CancellationToken = cancellationToken },
                i =>
                {
                    var video = videos[i];
                    if (string.IsNullOrWhiteSpace(video.FilePath))
                        return;
                    // Reconsider older title matches when a scan can find a better copy.
                    if (video.ChannelId is int channelId && string.IsNullOrEmpty(video.InfoJsonPath) &&
                        channelFolders.HasConflictingLink(video.FilePath, channelId, video.Url))
                        return;
                    hasExisting[i] = there.Has(fullPath(video.FilePath) ?? video.FilePath);
                });

            var needingFiles = new List<Video>();
            var needingThumbnails = new List<Video>();
            var withoutTheirFile = new Dictionary<int, string>();
            var elsewhere = new Dictionary<int, string>();
            for (var i = 0; i < videos.Count; i++)
            {
                if (hasExisting[i] && FoundElsewhere(videos[i], bases, fullPath) is { } moved && roots.Any(r => LibraryFolderRepair.IsInside(moved, r)) &&
                    (videos[i].ChannelId is not int owner || !channelFolders.BelongsToAnotherChannel(moved, owner)))
                {
                    needingFiles.Add(videos[i]);
                    elsewhere[videos[i].Id] = moved;
                }
                else if (!hasExisting[i])
                {
                    needingFiles.Add(videos[i]);
                    if (fullPath(videos[i].FilePath) is { } recorded && !there.Has(recorded))
                        withoutTheirFile[videos[i].Id] = recorded;
                }
                else if (string.IsNullOrEmpty(videos[i].ThumbnailFilePath))
                    needingThumbnails.Add(videos[i]);
            }
            result.TotalVideosWithoutPaths = needingFiles.Count;
            result.VideosWithMissingThumbnails = needingThumbnails.Count;
            _logger?.LogInformation("File scan: {FileCount} videos without a file, {ThumbCount} with a file but no thumbnail",
                needingFiles.Count, needingThumbnails.Count);

            if (cancellationToken.IsCancellationRequested)
                return Cancelled(result);

            progress?.Report(new FileScanProgress
            {
                Stage = ScanStage.ScanningDirectory,
                Message = "Looking through the folders...",
                ProgressPercent = 5
            });

            var disk = ReadFolders(roots, progress, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
                return Cancelled(result);

            result.TotalFilesFound = disk.Videos.Count;
            result.TotalThumbnailsFound = disk.ThumbnailFiles;
            result.UnfinishedFilesSkipped = disk.Unfinished;
            _logger?.LogInformation("File scan read the folders: Videos={Videos}, Thumbnails={Thumbnails}, Unfinished={Unfinished}, WithId={WithId}",
                disk.Videos.Count, disk.Thumbnails.Count, disk.Unfinished, disk.ById.Count);

            // A file another video is already linked to is never given to a second one
            var linked = await _context.Videos.AsNoTracking()
                .Where(v => v.FilePath != null && v.FilePath != "")
                .Select(v => v.FilePath!)
                .ToListAsync(cancellationToken);
            var linkedPaths = linked.Select(p => fullPath(p) ?? p).ToList();
            var claimed = new HashSet<string>(linkedPaths, StringComparer.OrdinalIgnoreCase);
            // Nor is a file saved with a video under a name of its own
            var separate = await _context.Videos.AsNoTracking().Where(v => v.SeparateFiles != null)
                .Select(v => v.SeparateFiles).ToListAsync(cancellationToken);
            claimed.UnionWith(separate.SelectMany(SeparateFiles.Read).Select(p => fullPath(p) ?? p));
            // The file of a video marked as not downloaded is kept for that video
            var markedFiles = new Dictionary<int, string>();
            foreach (var marked in await _context.Videos.AsNoTracking().Where(v => v.UnlinkedFilePath != null && v.UnlinkedFilePath != "")
                         .Select(v => new { v.Id, v.UnlinkedFilePath }).ToListAsync(cancellationToken))
            {
                var kept = fullPath(marked.UnlinkedFilePath!) ?? marked.UnlinkedFilePath!;
                if (claimed.Add(kept))
                    markedFiles[marked.Id] = kept;
            }

            // One found in another folder than the app looks in is linked with its whole path, unless two videos have it
            if (elsewhere.Count > 0)
            {
                var users = linkedPaths.CountBy(p => p, StringComparer.OrdinalIgnoreCase).ToDictionary(StringComparer.OrdinalIgnoreCase);
                foreach (var (id, file) in elsewhere.Where(e => users.GetValueOrDefault(e.Value) == 1))
                    markedFiles[id] = file;
            }

            var names = PartialNames.Create(_rule, disk, videos);
            var total = needingFiles.Count + needingThumbnails.Count;
            var processed = 0;
            progress?.Report(new FileScanProgress
            {
                Stage = ScanStage.MatchingFiles,
                Message = $"Matching files to {needingFiles.Count} videos...",
                ProgressPercent = 15,
                TotalItems = total
            });

            var waiting = new List<Video>();
            foreach (var video in needingFiles)
            {
                if (cancellationToken.IsCancellationRequested)
                    return Cancelled(result);

                processed++;
                string matchLog;
                try
                {
                    var own = markedFiles.GetValueOrDefault(video.Id);
                    if (own != null)
                        claimed.Remove(own);
                    var (file, how) = FindFile(video, own ?? withoutTheirFile.GetValueOrDefault(video.Id), disk, claimed, channelFolders, _rule, names);
                    if (own != null)
                        claimed.Add(own);
                    if (file == null)
                    {
                        matchLog = $"✗ NOT FOUND: \"{Shorten(video.Title, 50)}\"";
                        if (video.Status != DownloadStatus.Downloading)
                            waiting.Add(video);
                    }
                    else
                    {
                        if (video.ChannelId is int channelId && !string.IsNullOrEmpty(video.FilePath) &&
                            channelFolders.HasConflictingLink(video.FilePath, channelId, video.Url))
                            video.ThumbnailFilePath = null;
                        Link(video, file, disk);
                        claimed.Add(file);
                        result.MatchedVideos++;
                        if (how == MatchKind.Id)
                            result.MatchedById++;
                        else
                            result.MatchedByTitle++;
                        if (video.ThumbnailFilePath != null && disk.ThumbnailFor(file) == video.ThumbnailFilePath)
                            result.ThumbnailsMatched++;

                        var thumb = video.ThumbnailFilePath != null ? " 🖼️" : "";
                        matchLog = $"✓ MATCHED{thumb}: \"{Shorten(video.Title, 40)}\" → {Path.GetFileName(file)}";
                        _logger?.LogInformation("File matched by {How} | VideoId={VideoId} | Title=\"{Title}\" | FilePath=\"{Path}\" | Thumbnail=\"{Thumb}\"",
                            how, video.Id, video.Title, file, video.ThumbnailFilePath ?? "(none)");
                    }
                }
                catch (Exception ex)
                {
                    matchLog = $"⚠ ERROR: Video {video.Id} - {ex.Message}";
                    _logger?.LogError(ex, "Error matching a file to video {VideoId}", video.Id);
                }

                if (processed % 5 == 0 || matchLog.StartsWith('✓'))
                    ReportMatching(progress, result, processed, total, matchLog);
            }

            foreach (var video in needingThumbnails)
            {
                if (cancellationToken.IsCancellationRequested)
                    return Cancelled(result);

                processed++;
                string? matchLog = null;
                try
                {
                    var resolved = fullPath(video.FilePath) ?? video.FilePath!;
                    if (disk.ThumbnailFor(resolved) is { } thumbnail)
                    {
                        video.ThumbnailFilePath = thumbnail;
                        result.ThumbnailsMatched++;
                        matchLog = $"🖼️ THUMBNAIL: \"{Shorten(video.Title, 40)}\" → {Path.GetFileName(thumbnail)}";
                        _logger?.LogInformation("Thumbnail matched | VideoId={VideoId} | Thumbnail=\"{Path}\"", video.Id, thumbnail);
                    }
                }
                catch (Exception ex)
                {
                    matchLog = $"⚠ ERROR: Video {video.Id} - {ex.Message}";
                    _logger?.LogError(ex, "Error finding a thumbnail for video {VideoId}", video.Id);
                }

                if (processed % 10 == 0 || matchLog != null)
                    ReportMatching(progress, result, processed, total, matchLog);
            }

            if (cancellationToken.IsCancellationRequested)
                return Cancelled(result);

            progress?.Report(new FileScanProgress
            {
                Stage = ScanStage.SavingChanges,
                Message = $"Saving {result.MatchedVideos} files and {result.ThumbnailsMatched} thumbnails...",
                ProgressPercent = 92
            });

            var formats = adding == null ? null : await NameFormats.LoadAsync(_context, adding.FileNames, cancellationToken);
            var leaveOut = formats == null ? null : await LeftOutFolders.LoadAsync(_context, adding!, formats, disk, cancellationToken);
            IReadOnlyList<(Video Entry, Video Video)> takenOver = [];
            if (formats != null && leaveOut != null)
            {
                LinkByFormat(disk, waiting, formats, leaveOut, claimed, channelFolders, result);
                takenOver = await EntriesToTakeOverAsync(disk, videos, waiting, formats, channelFolders, fullPath, cancellationToken);
            }

            if (takenOver.Count > 0)
            {
                // A video that already had the entry's file did not wait for one
                var found = takenOver.Count(p => waiting.Remove(p.Video));
                await SaveTakenOverAsync(takenOver, disk, cancellationToken);
                result.MatchedVideos += found;
                result.MatchedByTitle += found;
                result.EntriesTakenOver = takenOver.Count;
            }
            else if (result.MatchedVideos > 0 || result.ThumbnailsMatched > 0)
            {
                await _context.SaveChangesAsync(cancellationToken);
            }

            if (formats != null && leaveOut != null)
                await AddNewVideosAsync(disk, scope, adding!, roots, claimed, waiting, formats, leaveOut, fullPath, channelFolders, result, progress, cancellationToken);

            await MarkGoneAsync(withoutTheirFile.Keys, scope, adding, roots, bases, there, fullPath, result, cancellationToken);
            await UnmarkFoundClipsAsync(scope, there, fullPath, result, cancellationToken);
            await FillDetailsAsync(disk, scope, fullPath, result, progress, cancellationToken);

            _logger?.LogInformation(
                "File scan finished: Matched={Matched} (ById={ById}, ByTitle={ByTitle}) of {Needing}, Added={Added}, TakenOver={TakenOver}, Uncertain={Uncertain}, NotDownloaded={Gone}, Unreached={Unreached}, Details={Details}, Thumbnails={Thumbs}, Unfinished={Unfinished}",
                result.MatchedVideos, result.MatchedById, result.MatchedByTitle, result.TotalVideosWithoutPaths, result.AddedVideos,
                result.EntriesTakenOver, result.UncertainFiles.Count, result.MarkedNotDownloaded, result.VideosUnreached, result.DetailsFilled, result.ThumbnailsMatched, result.UnfinishedFilesSkipped);

            progress?.Report(new FileScanProgress
            {
                Stage = ScanStage.Complete,
                Message = $"Scan complete! Matched {result.MatchedVideos} files and {result.ThumbnailsMatched} thumbnails.",
                ProgressPercent = 100,
                MatchedCount = result.MatchedVideos,
                ThumbnailsFound = result.ThumbnailsMatched
            });

            return Finish(result, true);
        }
        catch (OperationCanceledException)
        {
            return Cancelled(result);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error during file scan");
            result.ErrorMessage = ex.Message;
            return Finish(result, false);
        }
    }

    /// <summary>
    /// The full path of a stored one, written the way the scan reads folders. A path from the download folder on is
    /// looked up there first, then in every other folder.
    /// </summary>
    private static Func<string?, string?> StoredPaths(IReadOnlyList<string> bases, FilesThere there) => path =>
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        var full = LibraryVideoRemover.FullPath(path, bases[0]);
        return Path.IsPathRooted(path) || (full != null && there.Has(full))
            ? full
            : bases.Skip(1).Select(b => LibraryVideoRemover.FullPath(path, b)).FirstOrDefault(f => f != null && there.Has(f)) ?? full;
    };

    /// <summary>The whole path of a file whose stored path leads elsewhere from the download folder on; null for others.</summary>
    private static string? FoundElsewhere(Video video, IReadOnlyList<string> bases, Func<string?, string?> fullPath) =>
        string.IsNullOrWhiteSpace(video.FilePath) || Path.IsPathRooted(video.FilePath) || fullPath(video.FilePath) is not { } full ||
        full.Equals(LibraryVideoRemover.FullPath(video.FilePath, bases[0]), StringComparison.OrdinalIgnoreCase)
            ? null
            : full;

    /// <summary>The app's own folders, the download folder first.</summary>
    private static List<string> OwnFolders(NewVideoFiles? adding) =>
        (adding?.LibraryFolders ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f.Trim()))).ToList();

    /// <summary>
    /// Whether files are there. Each drive and folder is asked once, and its files only when it is there: every question
    /// to a network share that is down can take seconds.
    /// </summary>
    internal sealed class FilesThere(Func<string, bool>? folderExists = null, Func<string, bool>? fileExists = null)
    {
        private readonly ConcurrentDictionary<string, Lazy<bool>> _folders = new(StringComparer.OrdinalIgnoreCase);

        public bool Has(string file) =>
            (Path.GetPathRoot(file) is not { Length: > 0 } drive || Folder(drive)) &&
            (Path.GetDirectoryName(file) is not { Length: > 0 } folder || Folder(folder)) &&
            (fileExists ?? File.Exists)(file);

        private bool Folder(string folder) => _folders.GetOrAdd(folder, f => new Lazy<bool>(() => (folderExists ?? Directory.Exists)(f))).Value;
    }

    private Task<List<Video>> LoadVideosAsync(FileScanScope scope, CancellationToken cancellationToken) =>
        VideosOf(scope).ToListAsync(cancellationToken);

    private IQueryable<Video> VideosOf(FileScanScope scope)
    {
        IQueryable<Video> query = _context.Videos;
        if (scope.ChannelId is int channelId)
            query = query.Where(v => v.ChannelId == channelId);
        if (scope.PlaylistId is int playlistId)
            query = query.Where(v => v.PlaylistVideos.Any(p => p.PlaylistId == playlistId));
        return query;
    }

    private static void ReportMatching(IProgress<FileScanProgress>? progress, FileScanResult result, int processed, int total, string? log) =>
        progress?.Report(new FileScanProgress
        {
            Stage = ScanStage.MatchingFiles,
            Message = $"Matching... {processed}/{total} ({result.MatchedVideos} files, {result.ThumbnailsMatched} thumbnails)",
            ProgressPercent = 15 + (int)(processed / (double)Math.Max(total, 1) * 75),
            ProcessedItems = processed,
            TotalItems = total,
            MatchedCount = result.MatchedVideos,
            ThumbnailsFound = result.ThumbnailsMatched,
            LastMatchLog = log
        });

    private FileScanResult Cancelled(FileScanResult result)
    {
        _logger?.LogInformation("File scan cancelled");
        result.ErrorMessage = "Cancelled by user";
        return Finish(result, false);
    }

    private static FileScanResult Finish(FileScanResult result, bool success)
    {
        result.Success = success;
        result.EndTime = DateTime.UtcNow;
        return result;
    }

    /// <summary>
    /// The stem of the video a companion file belongs to: a file in a sub-folder (.thumbs, .data, .subs; see
    /// <see cref="CompanionFilePlacer"/>) belongs to the video next to that folder.
    /// </summary>
    internal static string CompanionStem(string stem)
    {
        var folder = Path.GetDirectoryName(stem);
        return folder != null && CompanionFilePlacer.IsSubFolderName(Path.GetFileName(folder)) && Path.GetDirectoryName(folder) is { } videoFolder
            ? Path.Combine(videoFolder, Path.GetFileName(stem))
            : stem;
    }

    private static void Link(Video video, string file, DiskFiles disk)
    {
        var info = new FileInfo(file);
        // Auto-delete counts from here, so never the file's own date, which can be years ago (Tartube: receive_time)
        if (video.DownloadedAt == null || video.FileRemovedAt != null || video.Status != DownloadStatus.Complete)
            video.DownloadedAt = DateTime.UtcNow;
        video.FilePath = file;
        video.Status = DownloadStatus.Complete;
        video.FileSizeBytes = info.Length;
        video.FileRemovedAt = null;
        if (disk.InfoJsonFor(file) is { } infoJson)
            video.InfoJsonPath = infoJson;
        if (disk.ThumbnailFor(file) is { } thumbnail)
            video.ThumbnailFilePath = thumbnail;
    }

    private enum MatchKind { Id, Title }

    /// <summary>
    /// The finished file of the video: the one it had when it was marked as not downloaded, then by its ID, then the file it
    /// had in another format, then by its title; never one already linked.
    /// </summary>
    /// <param name="video">The video.</param>
    /// <param name="before">The file it had, when it is not linked or not there.</param>
    /// <param name="disk">What is in the folders.</param>
    /// <param name="claimed">The files of other videos.</param>
    /// <param name="channelFolders">Whose folder is whose.</param>
    /// <param name="rule">How names are compared.</param>
    /// <param name="names">The parts of names that are compared.</param>
    private (string? File, MatchKind How) FindFile(
        Video video, string? before, DiskFiles disk, HashSet<string> claimed, ChannelFileFolders channelFolders, FileMatchRule rule, PartialNames? names)
    {
        var id = DuplicateDetectionService.ExtractId(video.Url);
        var sameName = before == null ? [] : disk.WithStemOf(before)
            .Where(f => !claimed.Contains(f.Path) && (f.Id == null || id == null || f.Id == id) && !IsOfAnotherSite(f.Path, video.Url, disk)).ToList();
        if (sameName.FirstOrDefault(f => f.Path.Equals(before, StringComparison.OrdinalIgnoreCase)) is { } back)
            return (back.Path, MatchKind.Title);
        foreach (var index in id != null && disk.ById.TryGetValue(id, out var byId) ? byId : [])
        {
            var file = disk.Videos[index].Path;
            if (!claimed.Contains(file) && !IsOfAnotherSite(file, video.Url, disk))
                return (file, MatchKind.Id);
        }

        if (sameName.Count > 0)
            return (sameName[0].Path, MatchKind.Title);

        return (FindByTitle(video, id, disk, claimed, channelFolders, rule, names), MatchKind.Title);
    }

    /// <summary>
    /// Whether the file's .info.json says that it is from another site than the video: two sites can give the same
    /// number. YouTube's IDs are like no other's.
    /// </summary>
    private bool IsOfAnotherSite(string file, string url, DiskFiles disk) =>
        !DownloadService.IsYouTube(url) && disk.InfoJsonFor(file) is { } info && ReadDetails(info) is { Url: { } address } &&
        SubscriptionEntries.KeyOf(address) != SubscriptionEntries.KeyOf(url);

    /// <summary>
    /// The file whose name is the title, or holds the whole title, or (when long enough to be specific) is held by
    /// the title. A file known to be another video (its ID says so) is never taken.
    /// </summary>
    private static string? FindByTitle(
        Video video, string? videoId, DiskFiles disk, HashSet<string> claimed, ChannelFileFolders channelFolders,
        FileMatchRule rule, PartialNames? names)
    {
        var wanted = NormalizeForMatching(video.Title);
        if (wanted.Length == 0)
            return null;

        bool Free(DiskVideo file) =>
            !claimed.Contains(file.Path) &&
            (file.Id == null || videoId == null || string.Equals(file.Id, videoId, StringComparison.Ordinal)) &&
            (video.ChannelId == null || !channelFolders.BelongsToAnotherChannel(file.Path, video.ChannelId.Value));

        if (disk.ByName.TryGetValue(wanted, out var sameName))
        {
            foreach (var index in sameName)
            {
                if (Free(disk.Videos[index]))
                    return disk.Videos[index].Path;
            }
        }

        if (names != null)
            return names.OnlyFileFor(wanted) is { } index && Free(disk.Videos[index]) ? disk.Videos[index].Path : null;
        if (rule.Method != FileMatchMethod.Automatic)
            return null;

        // A numbered episode can contain the entire title of a different episode. Channel scans
        // require an exact normalized title or an ID, even inside the right folder.
        if (video.ChannelId != null)
            return null;

        // Only files that have every word of the title can hold the title, and only files whose every word is in the
        // title can be held by it: the word index finds those without reading every file name for every video.
        var words = Words(wanted);
        if (words.Count == 0)
            return null;

        if (wanted.Length >= ShortestTitleInsideName)
        {
            foreach (var index in disk.WithAllWords(words))
            {
                var file = disk.Videos[index];
                if (Free(file) && file.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                    return file.Path;
            }
        }

        foreach (var index in disk.WithOnlyWordsOf(words))
        {
            var file = disk.Videos[index];
            if (Free(file) && file.Name.Length >= ShortestNameInsideTitle && file.Name.Length * 2 >= wanted.Length &&
                wanted.Contains(file.Name, StringComparison.OrdinalIgnoreCase))
                return file.Path;
        }

        return null;
    }

    private static readonly Regex WordSeparator = new(@"[^\p{L}\p{N}]+", RegexOptions.Compiled);

    /// <summary>The distinct words of a cleaned name, in lower case.</summary>
    internal static IReadOnlyList<string> Words(string text) =>
        WordSeparator.Split(text.ToLowerInvariant()).Where(w => w.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The folders without those inside another one of them, so no file is read twice.</summary>
    internal static List<string> OutermostFolders(IEnumerable<string> folders)
    {
        var cleaned = folders
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f.Trim())))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f.Length)
            .ToList();
        var kept = new List<string>();
        foreach (var folder in cleaned)
        {
            if (!kept.Any(k => LibraryFolderRepair.IsInside(folder, k)))
                kept.Add(folder);
        }

        return kept;
    }

    /// <summary>
    /// A file yt-dlp has not finished: still downloading (.part, .ytdl, .temp), or a video or audio piece it joins
    /// into the finished file at the end ("title.f313.webm").
    /// </summary>
    internal static bool IsUnfinished(string path)
    {
        var name = Path.GetFileName(path);
        if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase) ||
            name.Contains(".part-Frag", StringComparison.OrdinalIgnoreCase) ||
            name.Contains(".temp.", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".temp", StringComparison.OrdinalIgnoreCase))
            return true;
        return FormatPiece.IsMatch(Path.GetFileNameWithoutExtension(name));
    }

    private sealed record DiskVideo(string Path, string Name, string? Id, IReadOnlyList<string> Words);

    /// <summary>
    /// The files and titles by the part of their names that has to be the same (<see cref="FileMatchRule.KeyOf"/>). A
    /// part that more than one file or more than one video has ("Episode 1" of "Episode 10") matches nothing: it would
    /// be a guess.
    /// </summary>
    private sealed class PartialNames
    {
        private readonly FileMatchRule _rule;
        private readonly Dictionary<string, int> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _shared = new(StringComparer.OrdinalIgnoreCase);

        private PartialNames(FileMatchRule rule) => _rule = rule;

        /// <summary>Null when names are compared whole.</summary>
        public static PartialNames? Create(FileMatchRule rule, DiskFiles disk, IReadOnlyList<Video> videos)
        {
            if (!rule.IsPartial)
                return null;
            var names = new PartialNames(rule);
            for (var i = 0; i < disk.Videos.Count; i++)
            {
                if (rule.KeyOf(disk.Videos[i].Name) is { } key && !names._files.TryAdd(key, i))
                    names._shared.Add(key);
            }

            var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var video in videos)
            {
                if (rule.KeyOf(NormalizeForMatching(video.Title)) is { } key && !titles.Add(key))
                    names._shared.Add(key);
            }

            return names;
        }

        /// <summary>The one file for a cleaned title, by its place in the list of files.</summary>
        public int? OnlyFileFor(string title) =>
            _rule.KeyOf(title) is { } key && !_shared.Contains(key) && _files.TryGetValue(key, out var index) ? index : null;
    }

    /// <summary>What the folders hold: finished videos, their thumbnails and .info.json files, and the IDs found.</summary>
    private sealed class DiskFiles
    {
        public List<DiskVideo> Videos { get; } = [];
        public Dictionary<string, string> Thumbnails { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> InfoJsons { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<int>> ById { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<int>> ByName { get; } = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<int>> _byStem = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<int>> ByWord { get; } = new(StringComparer.Ordinal);
        public int Unfinished { get; set; }

        /// <summary>The names, with folder, of the videos that have an unfinished file.</summary>
        public HashSet<string> UnfinishedStems { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Add(DiskVideo video)
        {
            var index = Videos.Count;
            Videos.Add(video);
            Listed(ByName, video.Name).Add(index);
            Listed(_byStem, Stem(video.Path)).Add(index);
            if (video.Id != null)
                Listed(ById, video.Id).Add(index);
            foreach (var word in video.Words)
                Listed(ByWord, word).Add(index);
        }

        private static List<int> Listed(Dictionary<string, List<int>> lists, string key)
        {
            if (!lists.TryGetValue(key, out var list))
                lists[key] = list = [];
            return list;
        }

        /// <summary>The files whose names have all these words, in the order they were found.</summary>
        public IEnumerable<int> WithAllWords(IReadOnlyList<string> words)
        {
            var lists = new List<List<int>>();
            foreach (var word in words)
            {
                if (!ByWord.TryGetValue(word, out var list))
                    return [];
                lists.Add(list);
            }

            lists.Sort((a, b) => a.Count.CompareTo(b.Count));
            var others = lists.Skip(1).Select(l => l.ToHashSet()).ToList();
            return lists[0].Where(index => others.All(set => set.Contains(index)));
        }

        /// <summary>Each file under the word of its name that the fewest files have, so lookups stay short.</summary>
        private Dictionary<string, List<int>>? _byRarestWord;

        /// <summary>The files whose names have no word that is not one of these, in the order they were found.</summary>
        public IEnumerable<int> WithOnlyWordsOf(IReadOnlyList<string> words)
        {
            if (_byRarestWord == null)
            {
                _byRarestWord = new Dictionary<string, List<int>>(StringComparer.Ordinal);
                for (var index = 0; index < Videos.Count; index++)
                {
                    if (Videos[index].Words.Count > 0)
                        Listed(_byRarestWord, Videos[index].Words.MinBy(w => ByWord[w].Count)!).Add(index);
                }
            }

            var set = words.ToHashSet(StringComparer.Ordinal);
            return words
                .SelectMany(word => _byRarestWord.GetValueOrDefault(word) ?? [])
                .Where(index => Videos[index].Words.All(set.Contains))
                .Distinct()
                .Order();
        }
        public int ThumbnailFiles { get; set; }

        private static string Stem(string path) =>
            Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path));

        /// <summary>The files in the same folder with the same name, whatever their format.</summary>
        public IEnumerable<DiskVideo> WithStemOf(string file) => (_byStem.GetValueOrDefault(Stem(file)) ?? []).Select(index => Videos[index]);

        public string? ThumbnailFor(string videoFile) => Thumbnails.GetValueOrDefault(Stem(videoFile));

        public string? InfoJsonFor(string videoFile) => InfoJsons.GetValueOrDefault(Stem(videoFile));
    }

    private sealed class FolderScanBucket
    {
        public List<string> VideoFiles { get; } = [];
        public List<string> AudioFiles { get; } = [];
        public List<string> UnfinishedStems { get; } = [];
        public List<(string Stem, string Path)> InfoJsons { get; } = [];
        public List<(string Stem, string Path, int Priority)> Thumbnails { get; } = [];
        public int Unfinished { get; set; }
        public int ThumbnailFiles { get; set; }
    }

    internal static string LookingText(int files) => FormattableString.Invariant($"Looking through the folders... {files:N0} files");

    private DiskFiles ReadFolders(IReadOnlyList<string> roots, IProgress<FileScanProgress>? progress, CancellationToken cancellationToken)
    {
        var disk = new DiskFiles();
        var topOnlyOptions = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System
        };
        var recursiveOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System
        };

        // Split roots into parallel scan units: top-level files of each root + each immediate subdirectory
        // (so even a single outer library root scans channel subfolders concurrently).
        var workUnits = new List<(string Path, bool Recursive)>();
        foreach (var root in roots)
        {
            if (cancellationToken.IsCancellationRequested)
                return disk;

            workUnits.Add((root, false));
            try
            {
                foreach (var subDir in Directory.EnumerateDirectories(root, "*", topOnlyOptions))
                    workUnits.Add((subDir, true));
            }
            catch (Exception ex)
            {
                _logger?.LogDebug("Could not enumerate subdirectories of {Root}: {Error}", root, ex.Message);
            }
        }

        var maxParallel = Math.Clamp(Environment.ProcessorCount, 2, 8);
        var buckets = new ConcurrentBag<FolderScanBucket>();
        var seen = 0;

        Parallel.ForEach(
            workUnits,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallel, CancellationToken = cancellationToken },
            () => new FolderScanBucket(),
            (unit, state, bucket) =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    state.Stop();
                    return bucket;
                }

                var enumOpts = unit.Recursive ? recursiveOptions : topOnlyOptions;
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(unit.Path, "*", enumOpts);
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug("Could not enumerate files in {Folder}: {Error}", unit.Path, ex.Message);
                    return bucket;
                }

                foreach (var file in files)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        state.Stop();
                        return bucket;
                    }

                    var currentSeen = Interlocked.Increment(ref seen);
                    if (currentSeen == 1 || currentSeen % 250 == 0)
                    {
                        progress?.Report(new FileScanProgress
                        {
                            Stage = ScanStage.ScanningDirectory,
                            Message = LookingText(currentSeen),
                            ProgressPercent = 10,
                            FilesScanned = currentSeen,
                            CurrentDirectory = Path.GetDirectoryName(file)
                        });
                    }

                    if (file.EndsWith(".info.json", StringComparison.OrdinalIgnoreCase))
                    {
                        bucket.InfoJsons.Add((CompanionStem(file[..^".info.json".Length]), file));
                        continue;
                    }

                    var extension = Path.GetExtension(file);
                    if (IsUnfinished(file))
                    {
                        if (MediaFileTypes.Video.Contains(extension) || extension.Equals(".part", StringComparison.OrdinalIgnoreCase) ||
                            extension.Equals(".m4a", StringComparison.OrdinalIgnoreCase))
                            bucket.Unfinished++;
                        bucket.UnfinishedStems.Add(UnfinishedStem(file));
                        continue;
                    }

                    if (MediaFileTypes.Video.Contains(extension))
                    {
                        bucket.VideoFiles.Add(file);
                    }
                    else if (MediaFileTypes.Audio.Contains(extension))
                    {
                        bucket.AudioFiles.Add(file);
                    }
                    else
                    {
                        var priority = Array.IndexOf(ThumbnailExtensions, extension.ToLowerInvariant());
                        if (priority >= 0)
                        {
                            bucket.ThumbnailFiles++;
                            var folder = Path.GetDirectoryName(file) ?? string.Empty;
                            var stem = CompanionStem(Path.Combine(folder, Path.GetFileNameWithoutExtension(file)));
                            bucket.Thumbnails.Add((stem, file, priority));
                        }
                    }
                }

                return bucket;
            },
            bucket => buckets.Add(bucket));

        if (cancellationToken.IsCancellationRequested)
            return disk;

        var videoFiles = new List<string>();
        var audioFiles = new List<string>();
        foreach (var bucket in buckets)
        {
            audioFiles.AddRange(bucket.AudioFiles);
            disk.UnfinishedStems.UnionWith(bucket.UnfinishedStems);
            disk.Unfinished += bucket.Unfinished;
            disk.ThumbnailFiles += bucket.ThumbnailFiles;
            videoFiles.AddRange(bucket.VideoFiles);

            foreach (var (stem, path) in bucket.InfoJsons)
                disk.InfoJsons[stem] = path;

            foreach (var (stem, path, priority) in bucket.Thumbnails)
            {
                if (!disk.Thumbnails.TryGetValue(stem, out var existing) ||
                    Array.IndexOf(ThumbnailExtensions, Path.GetExtension(existing).ToLowerInvariant()) > priority)
                    disk.Thumbnails[stem] = path;
            }
        }

        // The audio beside a video of the same name is the same video in another format
        if (audioFiles.Count > 0)
        {
            var stems = videoFiles.Select(f => Path.ChangeExtension(f, null)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            videoFiles.AddRange(audioFiles.Where(f => !stems.Contains(Path.ChangeExtension(f, null)!)));
        }

        // A dubbed audio track ("Talk.es.m4a" beside "Talk.mp4") is part of its video, never a video of its own
        videoFiles = Data.LanguageFiles.WithoutDubs(videoFiles);
        videoFiles.Sort(StringComparer.OrdinalIgnoreCase);

        // Extract IDs from .info.json files and normalize stems in parallel, then merge in deterministic order.
        var parsedVideos = new DiskVideo[videoFiles.Count];
        Parallel.For(
            0,
            videoFiles.Count,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallel, CancellationToken = cancellationToken },
            i =>
            {
                var file = videoFiles[i];
                var stemName = Path.GetFileNameWithoutExtension(file);
                var id = disk.InfoJsonFor(file) is { } infoJson ? ReadInfoJsonId(infoJson) : null;
                id ??= ChannelFileFolders.IdFromFileName(file);
                var name = NormalizeForMatching(stemName);
                parsedVideos[i] = new DiskVideo(file, name, id, Words(name));
            });

        foreach (var parsed in parsedVideos)
            disk.Add(parsed);

        return disk;
    }

    /// <summary>The video's ID from the start of its .info.json; only the first few kilobytes are read.</summary>
    private string? ReadInfoJsonId(string infoJsonPath)
    {
        try
        {
            using var stream = File.OpenRead(infoJsonPath);
            var buffer = new byte[4096];
            var read = stream.Read(buffer, 0, buffer.Length);
            var match = IdInInfoJson.Match(Encoding.UTF8.GetString(buffer, 0, read));
            return match.Success ? match.Groups[1].Value : null;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug("Could not read the ID from {Path}: {Error}", infoJsonPath, ex.Message);
            return null;
        }
    }

    private static string Shorten(string? text, int length) =>
        string.IsNullOrEmpty(text) ? "Untitled" : text.Length > length ? text[..length] + "..." : text;

    /// <summary>
    /// The text without the characters that differ between a title and its file name (removed, or not allowed in
    /// file names), with dashes made plain and runs of spaces made one.
    /// </summary>
    internal static string NormalizeForMatching(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var normalized = input
            .Replace(":", "")
            .Replace("?", "")
            .Replace("!", "")
            .Replace("/", "")
            .Replace("\\", "")
            .Replace("|", "")
            .Replace("*", "")
            .Replace("\"", "")
            .Replace("<", "")
            .Replace(">", "")
            .Replace("'", "")
            .Replace("’", "")
            .Replace("“", "")
            .Replace("”", "")
            .Replace("：", "")  // Full-width colon, which yt-dlp puts in place of ":"
            .Replace("？", "")  // Full-width question mark
            .Replace("｜", "")  // Full-width vertical bar
            .Replace("⧸", "")  // Big solidus, which yt-dlp puts in place of "/"
            .Replace("⧹", "")  // Big reverse solidus
            .Replace("＂", "")  // The other full-width forms
            .Replace("＊", "")
            .Replace("＜", "")
            .Replace("＞", "")
            .Replace("／", "")
            .Replace("＼", "")
            .Replace("–", "-")
            .Replace("—", "-")
            .Trim();

        return Regex.Replace(normalized, @"\s{2,}", " ");
    }
}

/// <summary>
/// Progress information for file scanning operation
/// </summary>
public class FileScanProgress
{
    public ScanStage Stage { get; set; }
    public string Message { get; set; } = string.Empty;
    public int ProgressPercent { get; set; }
    public int ProcessedItems { get; set; }
    public int TotalItems { get; set; }
    public int MatchedCount { get; set; }
    public string? LastMatchLog { get; set; }
    public string? CurrentDirectory { get; set; }
    public int FilesScanned { get; set; }
    public int ThumbnailsFound { get; set; }
}

/// <summary>
/// Stages of the file scanning process
/// </summary>
public enum ScanStage
{
    LoadingDatabase,
    ScanningDirectory,
    MatchingFiles,
    SavingChanges,
    ReadingDetails,
    Complete
}

/// <summary>
/// Result of a file scanning operation
/// </summary>
public class FileScanResult
{
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public int TotalVideosWithoutPaths { get; set; }
    public int TotalFilesFound { get; set; }
    public int MatchedVideos { get; set; }
    public int MatchedById { get; set; }
    public int MatchedByTitle { get; set; }

    /// <summary>Files that matched no video and were added to the library.</summary>
    public int AddedVideos { get; set; }

    /// <summary>Files not added because each may be a video that waits for its file, but not certainly: by their full paths.</summary>
    public IReadOnlyList<string> UncertainFiles { get; set; } = [];

    /// <summary>Entries without an address that became part of the video they turned out to be.</summary>
    public int EntriesTakenOver { get; set; }

    /// <summary>Videos marked as not downloaded because their file is gone.</summary>
    public int MarkedNotDownloaded { get; set; }

    /// <summary>Clips marked as missing because their file is gone: a clip cannot be downloaded again.</summary>
    public int ClipsMarkedMissing { get; set; }

    /// <summary>Clips that were marked as missing and whose file is back.</summary>
    public int ClipsFound { get; set; }

    /// <summary>
    /// Folders that could not be read (an unplugged drive, a network share that is down, a folder that is not there): the
    /// videos in them stay as they are.
    /// </summary>
    public IReadOnlyList<string> UnreachedFolders { get; set; } = [];

    /// <summary>The videos whose file is in one of <see cref="UnreachedFolders"/>.</summary>
    public int VideosUnreached { get; set; }

    /// <summary>Videos that got a length or an upload date from their file.</summary>
    public int DetailsFilled { get; set; }

    /// <summary>Whether the library is another one than before the scan.</summary>
    public bool HasChanges => MatchedVideos > 0 || AddedVideos > 0 || EntriesTakenOver > 0 || ThumbnailsMatched > 0 || MarkedNotDownloaded > 0 ||
        ClipsMarkedMissing > 0 || ClipsFound > 0 || DetailsFilled > 0;

    public int UnfinishedFilesSkipped { get; set; }
    public IReadOnlyList<string> FoldersScanned { get; set; } = [];
    public IReadOnlyList<string> MissingFolders { get; set; } = [];
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }

    // Thumbnail scan results
    public int TotalThumbnailsFound { get; set; }
    public int ThumbnailsMatched { get; set; }
    public int VideosWithMissingThumbnails { get; set; }

    public TimeSpan Duration => EndTime - StartTime;

    /// <summary>The videos the scan looked for and did not find.</summary>
    public int NotFound => Math.Max(0, TotalVideosWithoutPaths - MatchedVideos);
}
