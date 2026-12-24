using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>How a re-download was settled.</summary>
public enum RedownloadOutcome
{
    /// <summary>There was nothing to settle.</summary>
    None,

    /// <summary>The new file is in the library and the old copy is gone.</summary>
    Replaced,

    /// <summary>The old copy is back, and the library entry with it.</summary>
    PutBack,

    /// <summary>A file is in use or its drive is not connected: it is tried again until it works.</summary>
    Waiting
}

/// <summary>
/// Keeps a video's old copy while it is downloaded again (Tartube's <c>move_video_files_before_redownload</c> and
/// <c>recover_video_files_after_redownload</c>). Its files are renamed in their own folder when the transfer starts.
/// The old copy is deleted only once the library has the new file; otherwise it goes back, with the entry's path, size
/// and status. What is set aside is written to the database first, so an app that ended in between puts it back at the
/// next start. No file is ever overwritten.
/// </summary>
public sealed class RedownloadKeeper
{
    /// <summary>Added to the name of a file that is set aside, so that no scan takes it for a video.</summary>
    internal const string AsideSuffix = ".old";

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly IVideoRepository _videos;
    private readonly ILoggerService _logger;
    private readonly Func<string?> _downloadFolder;
    private readonly SemaphoreSlim _gate = new(1, 1);
    // The video of each running re-download, with its queue item
    private readonly ConcurrentDictionary<int, Guid> _running = new();
    // The files yt-dlp says it makes, of each running re-download
    private readonly ConcurrentDictionary<int, ConcurrentDictionary<string, byte>> _made = new();
    private int _tryingAgain;
    private int _tries;

    public RedownloadKeeper(IDbContextFactory<MakeItOfflineDbContext> contextFactory, IVideoRepository videos,
        ILoggerService logger, Func<string?>? downloadFolder = null)
    {
        _contextFactory = contextFactory;
        _videos = videos;
        _logger = logger;
        _downloadFolder = downloadFolder ?? (() => null);
    }

    /// <summary>How long a file that is in use, or a drive that is not connected, is left before the next try.</summary>
    internal TimeSpan RetryInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The wait between quick tries of one move: a virus scanner holds a file for a moment.</summary>
    internal TimeSpan MoveRetryDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Leaves yt-dlp's download archive out of one download: it lists the video, which would then be skipped. Also one
    /// named in the profile's extra arguments or a yt-dlp configuration file.
    /// </summary>
    internal static void LeaveOutArchive(OptionSet options)
    {
        options.DeleteCustomOption("--download-archive");
        options.AddCustomOption("--no-download-archive", true);
    }

    /// <summary>
    /// Remembers the library entry before the re-download changes it. Nothing is moved yet. A later attempt of the
    /// same download (<paramref name="owner"/>, its queue item) keeps what the first one remembered.
    /// </summary>
    public async Task BeginAsync(Video video, Guid owner, CancellationToken cancellationToken = default)
    {
        while (_running.TryGetValue(video.Id, out var other))
        {
            if (other == owner)
                return;
            // Cancelled and queued again at once: the first one still puts the old copy back
            await Task.Delay(100, cancellationToken);
        }

        await _gate.WaitAsync();
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            var unsaved = new List<string>();
            foreach (var left in await context.RedownloadCopies.Where(r => r.VideoId == video.Id).ToListAsync())
            {
                unsaved.AddRange(SeparateFiles.Read(left.UnsavedFiles));
                if (left.OnlyUnsaved)
                {
                    context.RedownloadCopies.Remove(left);
                    continue;
                }

                if (await SettleAsync(context, left) == RedownloadOutcome.Waiting && left.SetAside.Any(f => File.Exists(f.Aside)))
                    throw new IOException(Loc.Saved("Redownload.OldCopyWaiting", left.FilePath));
                // The entry was put back: the caller goes on with it
                if (await _videos.GetByIdForEditAsync(video.Id) is { } current)
                {
                    video.Status = current.Status;
                    video.FilePath = current.FilePath;
                    video.FileSizeBytes = current.FileSizeBytes;
                }

                // It was settled just now and kept its unsaved files: they go on in the new record
                if (left.OnlyUnsaved)
                    context.RedownloadCopies.Remove(left);
            }

            // A video that was never downloaded has nothing to keep: it downloads like any other
            if (video.Status != DownloadStatus.Complete && string.IsNullOrWhiteSpace(video.FilePath))
            {
                await context.SaveChangesAsync();
                return;
            }

            var copy = new RedownloadCopy
            {
                VideoId = video.Id,
                StartedUtc = DateTime.UtcNow,
                Status = video.Status,
                FilePath = video.FilePath,
                FileSizeBytes = video.FileSizeBytes,
                DownloadedAt = video.DownloadedAt,
                UnsavedFiles = SeparateFiles.Write(unsaved)
            };
            context.RedownloadCopies.Add(copy);
            await context.SaveChangesAsync();
            _made[video.Id] = new ConcurrentDictionary<string, byte>(unsaved.Select(f => KeyValuePair.Create(f, (byte)0)));
            _running[video.Id] = owner;
            _logger.LogInformation("Re-download: VideoId={VideoId}, Status={Status}, OldFile={OldFile}",
                video.Id, video.Status, video.FilePath ?? "(none)");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Renames the old video file, and the thumbnail, description, details and subtitles saved with it, out of the way
    /// of the new ones. Called when the transfer starts. Throws when a file is in use; what was renamed until then is
    /// put back by <see cref="FinishAsync"/>.
    /// </summary>
    public async Task SetAsideAsync(Video video)
    {
        if (!_running.ContainsKey(video.Id))
            return;

        await _gate.WaitAsync();
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            var copy = await CurrentAsync(context, video.Id);
            if (copy == null)
                return;

            // An earlier attempt of this download wrote them down already
            if (copy.Files == null)
            {
                var files = await FilesToSetAsideAsync(context, video);
                if (files.Count == 0)
                {
                    _logger.LogInformation("Re-download: no old file on disk to set aside: VideoId={VideoId}, FilePath={FilePath}",
                        video.Id, video.FilePath ?? "(none)");
                    return;
                }

                // Written down before anything is renamed
                copy.SetAside = files.Select(f => new SetAsideFile(f, AsideName(f))).ToList();
                await context.SaveChangesAsync();
            }

            foreach (var file in copy.SetAside.Where(f => !File.Exists(f.Aside) && File.Exists(f.From)))
            {
                try
                {
                    await MoveAsync(file.From, file.Aside);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning("Re-download: could not set {File} aside: {Error}", file.From, ex.Message);
                    throw new IOException(Loc.Saved("Redownload.OldFileInUse", file.From), ex);
                }

                _logger.LogInformation("Re-download: set {From} aside as {Aside}", file.From, file.Aside);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Checks what yt-dlp says it saved, before the library takes it: a file that is there, and one this download made.
    /// yt-dlp also reports success when a file with the name was there already, which can be another video's.
    /// </summary>
    /// <param name="videoId">The video.</param>
    /// <param name="path">The file yt-dlp reported.</param>
    /// <param name="reused">Whether yt-dlp said the finished file "has already been downloaded".</param>
    public async Task EnsureNewFileAsync(int videoId, string? path, bool reused)
    {
        var file = string.IsNullOrWhiteSpace(path) ? null : new FileInfo(path);
        if (file is not { Exists: true, Length: > 0 })
            throw new IOException(Loc.Saved("Redownload.NewFileNotFound", path));
        if (!reused || !_running.ContainsKey(videoId))
            return;

        await using var context = await _contextFactory.CreateDbContextAsync();
        var copy = await CurrentAsync(context, videoId);
        // Under the old file's own name only this download can have put one since, in an earlier attempt
        if (copy == null || copy.SetAside.Any(f => AppPaths.SamePath(f.From, path!)) || file.CreationTimeUtc >= copy.StartedUtc.AddSeconds(-2))
            return;
        // An earlier re-download of this video made it, and ended before the library had it
        if (SeparateFiles.Read(copy.UnsavedFiles).Any(f => AppPaths.SamePath(f, path!)) &&
            !(await LibraryVideoRemover.UsedElsewhereAsync(context, [videoId], _downloadFolder())).Contains(file.FullName))
            return;
        throw new IOException(Loc.Saved("Redownload.NameTaken", path));
    }

    /// <summary>
    /// yt-dlp says it makes this file for the running re-download. Written down at once: when the app is paused or ends
    /// before the library has the file, the next download of the video takes it.
    /// </summary>
    public void NoteMade(int videoId, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || CompanionFilePlacer.KindOf(path) != null ||
            !_made.TryGetValue(videoId, out var made) || !made.TryAdd(path, 0))
            return;
        _ = Task.Run(async () =>
        {
            await _gate.WaitAsync();
            try
            {
                await using var context = await _contextFactory.CreateDbContextAsync();
                if (await CurrentAsync(context, videoId) is { IsEntryBack: false } copy)
                {
                    var files = SeparateFiles.Write(made.Keys);
                    await context.RedownloadCopies.Where(r => r.Id == copy.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.UnsavedFiles, files));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Re-download: could not write down the new file {File}: {Error}", path, ex.Message);
            }
            finally
            {
                _gate.Release();
            }
        });
    }

    // An older record of the video can still wait for a drive that is not connected
    private static Task<RedownloadCopy?> CurrentAsync(MakeItOfflineDbContext context, int videoId) =>
        context.RedownloadCopies.Where(r => r.VideoId == videoId).OrderByDescending(r => r.Id).FirstOrDefaultAsync();

    /// <summary>
    /// The re-download ended, in whatever way: deletes the old copy when the library has the new file, else puts the
    /// old copy and the library entry back.
    /// </summary>
    public async Task<RedownloadOutcome> FinishAsync(int videoId, Guid owner)
    {
        if (!_running.TryGetValue(videoId, out var running) || running != owner)
            return RedownloadOutcome.None;

        using var activity = new LibraryActivity();
        await _gate.WaitAsync();
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            var copy = await CurrentAsync(context, videoId);
            if (copy != null && _made.TryGetValue(videoId, out var made))
                copy.UnsavedFiles = SeparateFiles.Write(made.Keys);
            var outcome = copy != null ? await SettleAsync(context, copy) : RedownloadOutcome.None;
            if (outcome == RedownloadOutcome.Waiting)
                TryAgainLater();
            return outcome;
        }
        finally
        {
            _running.TryRemove(videoId, out _);
            _made.TryRemove(videoId, out _);
            _gate.Release();
        }
    }

    /// <summary>
    /// Settles the re-downloads that no longer run: the app ended during them, or a file could not be put back.
    /// Returns how many still wait.
    /// </summary>
    public async Task<int> RecoverAsync()
    {
        using var activity = new LibraryActivity();
        var waiting = 0;
        await _gate.WaitAsync();
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            foreach (var copy in await context.RedownloadCopies.OrderBy(r => r.Id).ToListAsync())
            {
                if (_running.ContainsKey(copy.VideoId))
                    continue;
                if (copy.OnlyUnsaved)
                {
                    copy.UnsavedFiles = await StillUnsavedAsync(context, copy);
                    if (copy.UnsavedFiles == null)
                        context.RedownloadCopies.Remove(copy);
                    await context.SaveChangesAsync();
                    continue;
                }

                var outcome = await SettleAsync(context, copy);
                if (outcome == RedownloadOutcome.Waiting)
                    waiting++;
                _logger.LogInformation("Re-download that did not end: VideoId={VideoId}, Outcome={Outcome}", copy.VideoId, outcome);
            }
        }
        finally
        {
            _gate.Release();
        }

        if (waiting > 0)
            TryAgainLater();
        else
            _tries = 0;
        return waiting;
    }

    // Every minute at first, then less often, up to an hour
    private void TryAgainLater()
    {
        if (Interlocked.Exchange(ref _tryingAgain, 1) == 1)
            return;
        var delay = TimeSpan.FromTicks(Math.Min(RetryInterval.Ticks << Math.Min(_tries++, 6), TimeSpan.TicksPerHour));
        _ = Task.Run(async () =>
        {
            await Task.Delay(delay);
            Interlocked.Exchange(ref _tryingAgain, 0);
            try
            {
                await RecoverAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not look for re-downloads that did not end");
                TryAgainLater();
            }
        });
    }

    private async Task<RedownloadOutcome> SettleAsync(MakeItOfflineDbContext context, RedownloadCopy copy)
    {
        try
        {
            var video = await context.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == copy.VideoId);
            var newFile = video is { Status: DownloadStatus.Complete } && video.DownloadedAt != copy.DownloadedAt &&
                          !string.IsNullOrWhiteSpace(video.FilePath) ? new FileInfo(video.FilePath) : null;
            // On a drive that is not connected nothing can be said about a file
            if (newFile != null && DiskSpace.RootOf(newFile.FullName) is { } root && !Directory.Exists(root))
                return RedownloadOutcome.Waiting;

            var replaced = newFile is { Exists: true, Length: > 0 };
            if (replaced)
                await RemoveOldCopyAsync(context, copy, video!);
            else if (!await PutBackAsync(context, copy, video))
                return RedownloadOutcome.Waiting;

            var unsaved = replaced ? null : await StillUnsavedAsync(context, copy);
            if (unsaved == null)
                context.RedownloadCopies.Remove(copy);
            else
                (copy.IsEntryBack, copy.Files, copy.UnsavedFiles) = (true, null, unsaved);
            await context.SaveChangesAsync();
            return replaced ? RedownloadOutcome.Replaced : RedownloadOutcome.PutBack;
        }
        catch (Exception ex)
        {
            // The record stays, so this is tried again; an earlier part that worked is not done twice
            _logger.LogWarning("Re-download: the old copy of VideoId={VideoId} waits: {Error}", copy.VideoId, ex.Message);
            return RedownloadOutcome.Waiting;
        }
    }

    /// <summary>The files this re-download made that are there and that no video of the library has.</summary>
    private async Task<string?> StillUnsavedAsync(MakeItOfflineDbContext context, RedownloadCopy copy)
    {
        var files = SeparateFiles.Read(copy.UnsavedFiles).Where(f => new FileInfo(f) is { Exists: true, Length: > 0 }).ToList();
        if (files.Count == 0)
            return null;
        var used = await LibraryVideoRemover.UsedElsewhereAsync(context, [], _downloadFolder());
        return SeparateFiles.Write(files.Where(f => !used.Contains(Path.GetFullPath(f))));
    }

    /// <summary>Puts the files and the library entry back. False when a file was not found: it is looked for again.</summary>
    private async Task<bool> PutBackAsync(MakeItOfflineDbContext context, RedownloadCopy copy, Video? video)
    {
        var filePath = copy.FilePath;
        var allFound = true;
        foreach (var file in copy.SetAside)
        {
            var isVideo = IsVideoFile(copy, file);
            // The new download wrote this one too: the old one is only kept when it says something else
            if (!isVideo && File.Exists(file.Aside) && File.Exists(file.From) &&
                (CompanionFilePlacer.KindOf(file.From) == CompanionFilePlacer.Kind.InfoJson || SameContent(file.Aside, file.From)))
            {
                Delete(file.Aside);
                continue;
            }

            var backAt = await MoveBackAsync(context, copy, file);
            allFound &= File.Exists(backAt) || IsGone(backAt);
            if (isVideo && !AppPaths.SamePath(backAt, file.From))
                filePath = backAt;
        }

        if (!copy.IsEntryBack && video != null && await _videos.GetByIdForEditAsync(copy.VideoId) is { } entry)
        {
            entry.Status = copy.Status;
            entry.FilePath = filePath;
            entry.FileSizeBytes = copy.FileSizeBytes;
            entry.DownloadedAt = copy.DownloadedAt;
            await _videos.UpdateAsync(entry);
        }

        await PointToAsync(copy, filePath, includeOwn: copy.IsEntryBack);
        _logger.LogInformation("Re-download: the old copy of VideoId={VideoId} is back: File={File}, Status={Status}, InLibrary={InLibrary}, AllFound={AllFound}",
            copy.VideoId, filePath ?? "(none)", copy.Status, video != null, allFound);
        if (!allFound && !copy.IsEntryBack)
        {
            copy.IsEntryBack = true;
            await context.SaveChangesAsync();
        }

        return allFound;
    }

    // Somebody deleted it: its folder is there, with other files. A folder that is missing or empty can be a drive that
    // is not connected (an empty mount point)
    private static bool IsGone(string path) =>
        Path.GetDirectoryName(path) is { } folder && Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any();

    private async Task RemoveOldCopyAsync(MakeItOfflineDbContext context, RedownloadCopy copy, Video video)
    {
        var othersUseVideo = (await OthersWithFileAsync(context, copy)).Count > 0;
        var used = await LibraryVideoRemover.UsedElsewhereAsync(context, [copy.VideoId], _downloadFolder());
        var (oldVideo, newVideo) = (FullPath(copy.FilePath), FullPath(video.FilePath)!);
        var newFiles = MisplacedVideoMover.CompanionFiles(video);
        foreach (var file in copy.SetAside)
        {
            if (IsVideoFile(copy, file))
            {
                // Another library video has the same file: it keeps it
                if (othersUseVideo)
                    await PointToAsync(copy, await MoveBackAsync(context, copy, file), includeOwn: false);
                else
                    Delete(file.Aside);
                continue;
            }

            if (!File.Exists(file.Aside))
                continue;
            // A side file the site did not give this time, such as the user's own subtitles, goes with the new video
            var target = othersUseVideo || used.Contains(file.From) ? file.From : WithNewName(file.From, oldVideo, newVideo);
            if (WasSavedAgain(target) || HasSameContent(file, oldVideo, newFiles, newVideo))
                Delete(file.Aside);
            else
                await MoveBackAsync(context, copy, file, target);
        }

        await FollowSideFilesAsync(context, copy, video);
        _logger.LogInformation("Re-download: VideoId={VideoId} has its new file {File}; the old copy is gone (kept for another video: {Kept})",
            copy.VideoId, video.FilePath ?? string.Empty, othersUseVideo);
    }

    /// <summary>The library entry names its side files where they are now, and no longer those that went with the old copy.</summary>
    private async Task FollowSideFilesAsync(MakeItOfflineDbContext context, RedownloadCopy copy, Video video)
    {
        var sideFiles = copy.SetAside.Where(f => !IsVideoFile(copy, f)).ToList();
        var gone = sideFiles.Where(f => !File.Exists(f.From)).ToList();
        SetAsideFile? Gone(string? path) => path == null ? null : gone.FirstOrDefault(f => AppPaths.SamePath(f.From, FullPath(path)!));
        string? Now(string? path) => Gone(path) is { } file ? (File.Exists(file.BackAt) ? file.BackAt : null) : path;

        foreach (var subtitle in await context.SubtitleFiles.Where(s => s.VideoId == copy.VideoId).ToListAsync())
        {
            if (Now(subtitle.FilePath) is { } path)
                subtitle.FilePath = path;
            else
                context.SubtitleFiles.Remove(subtitle);
        }

        await context.SaveChangesAsync();

        // Those the name of the video does not lead to are recorded, as after a download
        var byName = MisplacedVideoMover.CompanionFiles(FullPath(video.FilePath)!).ToList();
        var separate = sideFiles.Select(f => f.BackAt ?? f.From).Where(File.Exists).Where(f => !byName.Any(n => AppPaths.SamePath(n, f))).ToList();
        if ((separate.Count == 0 && Gone(video.ThumbnailFilePath) == null && Gone(video.InfoJsonPath) == null) ||
            await _videos.GetByIdForEditAsync(copy.VideoId) is not { } entry)
            return;
        entry.ThumbnailFilePath = Now(entry.ThumbnailFilePath);
        entry.InfoJsonPath = Now(entry.InfoJsonPath);
        entry.SeparateFiles = SeparateFiles.Write(SeparateFiles.Read(entry.SeparateFiles).Select(Now).OfType<string>().Concat(separate));
        CompanionFiles.Record(entry, separate, replace: false);
        await _videos.UpdateAsync(entry);
    }

    /// <summary>
    /// Where a side file of the old video goes beside the new one: "Talk.ar.srt" becomes "New name.ar.srt". One with a
    /// name of its own keeps it.
    /// </summary>
    private static string WithNewName(string file, string? oldVideo, string newVideo)
    {
        var name = Path.GetFileName(file);
        if (oldVideo == null || !name.StartsWith(Path.GetFileNameWithoutExtension(oldVideo) + ".", StringComparison.OrdinalIgnoreCase))
            return file;
        var (oldFolder, newFolder) = (Path.GetDirectoryName(oldVideo)!, Path.GetDirectoryName(newVideo)!);
        var place = LibraryFolderRepair.IsInside(file, oldFolder) ? MisplacedVideoMover.Destination(file, oldFolder, newFolder) : file;
        return Path.Combine(Path.GetDirectoryName(place)!, Path.GetFileNameWithoutExtension(newVideo) + name[Path.GetFileNameWithoutExtension(oldVideo).Length..]);
    }

    /// <summary>Whether the new download has a side file of the same kind and language that says the same.</summary>
    private static bool HasSameContent(SetAsideFile file, string? oldVideo, IEnumerable<string> newFiles, string newVideo)
    {
        var kind = CompanionFilePlacer.KindOf(file.From);
        return newFiles.Any(f => CompanionFilePlacer.KindOf(f) == kind &&
            (kind != CompanionFilePlacer.Kind.Subtitles || Language(f, newVideo) == Language(file.From, oldVideo)) && SameContent(file.Aside, f));

        static string Language(string subtitles, string? videoFile) =>
            LanguageFiles.SubtitleLanguage(Path.GetFileNameWithoutExtension(videoFile), subtitles);
    }

    /// <summary>
    /// Renames a file back, under its old name (or <paramref name="to"/>) or, when that is taken, under a free one like it. Can be repeated: the
    /// free name is written down before the rename.
    /// </summary>
    private async Task<string> MoveBackAsync(MakeItOfflineDbContext context, RedownloadCopy copy, SetAsideFile file, string? to = null)
    {
        if (!File.Exists(file.Aside))
            return file.BackAt ?? file.From;

        var target = FreeName(to ?? file.From);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (target != file.From)
        {
            copy.SetAside = copy.SetAside.Select(f => f.Aside == file.Aside ? f with { BackAt = target } : f).ToList();
            await context.SaveChangesAsync();
            _logger.LogInformation("Re-download: {From} goes back as {Target}", file.From, target);
        }

        await MoveAsync(file.Aside, target);
        _logger.LogInformation("Re-download: put {Aside} back as {Target}", file.Aside, target);
        return target;
    }

    /// <summary>Library videos with the old file follow it when it went back under another name.</summary>
    private async Task PointToAsync(RedownloadCopy copy, string? path, bool includeOwn)
    {
        if (copy.FilePath == null || path == null || AppPaths.SameStoredPath(copy.FilePath, path))
            return;
        await using var context = await _contextFactory.CreateDbContextAsync();
        foreach (var id in await OthersWithFileAsync(context, copy, includeOwn))
        {
            if (await _videos.GetByIdForEditAsync(id) is not { } other)
                continue;
            other.FilePath = path;
            await _videos.UpdateAsync(other);
            _logger.LogInformation("Re-download: VideoId={VideoId} has the old file, now {File}", id, path);
        }
    }

    private async Task<List<int>> OthersWithFileAsync(MakeItOfflineDbContext context, RedownloadCopy copy, bool includeOwn = false)
    {
        if (string.IsNullOrWhiteSpace(copy.FilePath))
            return [];
        var pattern = AppPaths.FileNameLikePattern(AppPaths.FileNameOf(copy.FilePath, OperatingSystem.IsWindows()));
        var candidates = await context.Videos.AsNoTracking()
            .Where(v => (includeOwn || v.Id != copy.VideoId) && v.FilePath != null && EF.Functions.Like(v.FilePath, pattern, AppPaths.LikeEscape))
            .Select(v => new { v.Id, v.FilePath })
            .ToListAsync();
        // An entry can have it relative to the download folder
        return candidates.Where(v => AppPaths.SameStoredPath(FullPath(v.FilePath), FullPath(copy.FilePath))).Select(v => v.Id).ToList();
    }

    private string? FullPath(string? stored) => LibraryVideoRemover.FullPath(stored, _downloadFolder());

    /// <summary>The old video file and its side files, without side files another video of the library uses too.</summary>
    private async Task<List<string>> FilesToSetAsideAsync(MakeItOfflineDbContext context, Video video)
    {
        var (videoFile, files, _) = LibraryVideoRemover.FilesOf(video, _downloadFolder());
        var used = await LibraryVideoRemover.UsedElsewhereAsync(context, [video.Id], _downloadFolder());
        return files
            .Where(f => (videoFile != null && AppPaths.SamePath(f, videoFile)) || (CompanionFilePlacer.KindOf(f) != null && !used.Contains(f)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsVideoFile(RedownloadCopy copy, SetAsideFile file) =>
        copy.FilePath != null && (AppPaths.SamePath(file.From, copy.FilePath) || CompanionFilePlacer.KindOf(file.From) == null);

    /// <summary>Whether the new download has this side file, next to the video or in the folder Settings put it in.</summary>
    private static bool WasSavedAgain(string file)
    {
        var folder = Path.GetDirectoryName(file)!;
        if (CompanionFilePlacer.IsSubFolderName(Path.GetFileName(folder)))
            folder = Path.GetDirectoryName(folder)!;
        return CompanionFilePlacer.SubFolders.Select(sub => Path.Combine(folder, sub)).Append(folder)
            .Any(f => File.Exists(Path.Combine(f, Path.GetFileName(file))));
    }

    private static string AsideName(string file)
    {
        var aside = file + AsideSuffix;
        for (var n = 2; File.Exists(aside); n++)
            aside = $"{file}{AsideSuffix}{n}";
        return aside;
    }

    private static string FreeName(string file)
    {
        var (folder, name, extension) = (Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file), Path.GetExtension(file));
        var free = file;
        for (var n = 2; File.Exists(free); n++)
            free = Path.Combine(folder, $"{name} ({n}){extension}");
        return free;
    }

    private static bool SameContent(string first, string second)
    {
        if (new FileInfo(first).Length != new FileInfo(second).Length)
            return false;
        using var a = File.OpenRead(first);
        using var b = File.OpenRead(second);
        var (left, right) = (new byte[81920], new byte[81920]);
        while (true)
        {
            var read = a.ReadAtLeast(left, left.Length, throwOnEndOfStream: false);
            if (b.ReadAtLeast(right, right.Length, throwOnEndOfStream: false) != read || !left.AsSpan(0, read).SequenceEqual(right.AsSpan(0, read)))
                return false;
            if (read < left.Length)
                return true;
        }
    }

    /// <summary>Deletes a file, also a read-only one.</summary>
    private static void Delete(string file)
    {
        if (File.Exists(file) && File.GetAttributes(file) is var attributes && attributes.HasFlag(FileAttributes.ReadOnly))
            File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        File.Delete(file);
    }

    private async Task MoveAsync(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(from, to, overwrite: false);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5)
            {
                await Task.Delay(MoveRetryDelay);
            }
        }
    }
}
