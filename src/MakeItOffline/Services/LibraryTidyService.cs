using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What Tidy files does with one kind of file saved with the videos.</summary>
public enum TidyFileAction
{
    /// <summary>Leave it where it is.</summary>
    Keep,

    /// <summary>Move it to the Recycle Bin or Trash.</summary>
    Delete,

    /// <summary>Move it into the sub-folder next to the video (<c>.thumbs</c> or <c>.data</c>).</summary>
    MoveToSubFolder,

    /// <summary>Move it out of the sub-folder, next to the video.</summary>
    MoveNextToVideo
}

/// <summary>What Tidy files looks for and what it plans to change.</summary>
public sealed record TidyOptions
{
    /// <summary>Ask ffprobe whether each video file can be read and has a picture or sound (slow).</summary>
    public bool CheckPlayable { get; init; }

    /// <summary>With <see cref="CheckPlayable"/>: delete the video files that cannot be played; the videos stay, not downloaded.</summary>
    public bool DeleteUnplayable { get; init; }

    /// <summary>List the downloaded videos whose file is gone.</summary>
    public bool CheckMissingFiles { get; init; } = true;

    /// <summary>List the downloaded videos without a thumbnail on disk.</summary>
    public bool CheckThumbnails { get; init; } = true;

    /// <summary>List the downloaded videos without a .info.json.</summary>
    public bool CheckMetadata { get; init; } = true;

    public TidyFileAction Thumbnails { get; init; } = TidyFileAction.Keep;
    public TidyFileAction Descriptions { get; init; } = TidyFileAction.Keep;
    public TidyFileAction InfoFiles { get; init; } = TidyFileAction.Keep;

    /// <summary>Delete the .annotations.xml files old yt-dlp versions wrote.</summary>
    public bool DeleteAnnotations { get; init; }

    /// <summary>Save WebP thumbnails as JPG, which every program can show.</summary>
    public bool ConvertWebp { get; init; }

    /// <summary>
    /// Delete the list of downloaded video IDs yt-dlp keeps (its download archive), so it no longer skips them.
    /// </summary>
    public bool DeleteDownloadArchive { get; init; }

    /// <summary>Take the videos without a web address out of the library; their files stay.</summary>
    public bool RemoveWithoutAddress { get; init; }

    public bool ChangesFiles => Thumbnails != TidyFileAction.Keep || Descriptions != TidyFileAction.Keep ||
                                InfoFiles != TidyFileAction.Keep || DeleteAnnotations || ConvertWebp || DeleteDownloadArchive;
}

/// <summary>What one line of the Tidy files preview is.</summary>
public enum TidyItemKind
{
    /// <summary>ffprobe could not read the file, or it has neither picture nor sound.</summary>
    Unplayable,

    /// <summary>The video is downloaded, but its file is not on disk.</summary>
    FileMissing,

    /// <summary>No thumbnail on disk.</summary>
    NoThumbnail,

    /// <summary>No .info.json on disk.</summary>
    NoMetadata,

    /// <summary>A file to move to the Recycle Bin or Trash.</summary>
    DeleteFile,

    /// <summary>A file to move to <see cref="TidyItem.Destination"/>.</summary>
    MoveFile,

    /// <summary>A WebP thumbnail to save as the JPG <see cref="TidyItem.Destination"/>.</summary>
    ConvertFile,

    /// <summary>yt-dlp's download archive, to move to the Recycle Bin or Trash. It belongs to no video.</summary>
    DeleteArchive,

    /// <summary>A video without a web address, to take out of the library. No file is touched.</summary>
    RemoveVideo,

    /// <summary>A video file that cannot be played, to move to the Recycle Bin or Trash. The video stays, not downloaded.</summary>
    DeleteUnplayable
}

/// <summary>A line of the preview: something found, or a change to make when applied.</summary>
public sealed record TidyItem(TidyItemKind Kind, int VideoId, string Title, string Path, string? Destination = null)
{
    /// <summary>A change to a file or the library; the other kinds are only found.</summary>
    public bool IsChange => Kind is TidyItemKind.DeleteFile or TidyItemKind.MoveFile or TidyItemKind.ConvertFile or TidyItemKind.DeleteArchive
        or TidyItemKind.RemoveVideo or TidyItemKind.DeleteUnplayable;
}

/// <summary>What a scan found.</summary>
/// <param name="Items">The preview, in the order of the videos.</param>
/// <param name="Videos">The downloaded videos checked.</param>
/// <param name="Outside">Downloaded videos left alone because their file is outside the library's folders.</param>
/// <param name="Folders">The library's folders.</param>
/// <param name="PlayableSkipped">
/// The playable check was asked for but not made, because ffprobe (FFmpeg) was not found: the window says so.
/// </param>
public sealed record TidyPlan(IReadOnlyList<TidyItem> Items, int Videos, int Outside, IReadOnlyList<string> Folders,
    bool PlayableSkipped = false);

/// <summary>What applying the changes did.</summary>
public sealed record TidyResult(int Deleted, int Moved, IReadOnlyList<string> Problems, int Converted = 0, int Removed = 0);

/// <summary>How far a scan is.</summary>
public readonly record struct TidyProgress(int Checked, int Total);

/// <summary>
/// Tidy files (LI24, Tartube's "Tidy up files"): checks the downloaded videos for unplayable files, files that are gone,
/// and missing thumbnails or .info.json files, and deletes or moves the thumbnails, descriptions, info files and
/// annotations saved with them. It can also save WebP thumbnails as JPG and delete yt-dlp's download archive. A scan only lists what it found and what it would change; nothing changes until the
/// chosen changes are applied. Only files inside the library's folders (the download folder and the folders of the
/// channels and playlists) are ever touched: a video whose file is elsewhere is not looked at, and every change is
/// checked again against the folders when it is applied. Deleted files go to the Recycle Bin or Trash where the system
/// has one. The records of moved or deleted thumbnails and info files follow them. With a <see cref="TidyScope"/> only the
/// videos of one channel, playlist or library folder are looked at, and files of other videos are left alone.
/// </summary>
public sealed partial class LibraryTidyService
{
    internal static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".mkv", ".mov", ".avi", ".flv", ".m4v", ".m4a", ".mp3", ".opus", ".ogg", ".wav", ".aac", ".flac", ".3gp"
    };

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly Func<string?> _downloadFolder;
    private readonly IMediaDetailProbe? _probe;
    private readonly Func<bool> _probeAvailable;
    private readonly IFileTrash _trash;
    private readonly Func<string?> _archive;
    private readonly Func<bool> _archivesBesideVideos;
    private readonly ILoggerService _logger;

    public LibraryTidyService(IDbContextFactory<MakeItOfflineDbContext> contextFactory, AppSettings settings)
        : this(contextFactory, () => settings.DownloadFolder, ProbeFor(settings, out var available), available, null, null,
            () => settings.Download?.DownloadArchiveLocation())
    {
        _archivesBesideVideos = () => settings.Download?.ArchivePlace == ArchivePlace.BesideVideos;
    }

    internal LibraryTidyService(IDbContextFactory<MakeItOfflineDbContext> contextFactory, Func<string?> downloadFolder,
        IMediaDetailProbe? probe, Func<bool>? probeAvailable, IFileTrash? trash, ILoggerService? logger, Func<string?>? archive = null, Func<bool>? archivesBesideVideos = null)
    {
        _contextFactory = contextFactory;
        _downloadFolder = downloadFolder;
        _probe = probe;
        _probeAvailable = probeAvailable ?? (() => probe != null);
        _logger = logger ?? LoggerService.ForContext<LibraryTidyService>();
        _trash = trash ?? new FileTrash(_logger);
        _archive = archive ?? (() => null);
        _archivesBesideVideos = archivesBesideVideos ?? (() => false);
    }

    private static IMediaDetailProbe ProbeFor(AppSettings settings, out Func<bool> available)
    {
        var tool = new FfmpegSplitMediaTool();
        available = () => tool.ResolveFFprobeExecutable(settings.FFmpegPath) != null;
        return FfprobeMediaDetailProbe.ForSettings(() => settings.FFmpegPath);
    }

    /// <summary>Whether ffprobe is there for <see cref="TidyOptions.CheckPlayable"/>.</summary>
    public bool CanCheckPlayable => _probe != null && _probeAvailable();

    /// <summary>The library's folders that are on disk now: the download folder and the channels' and playlists' folders.</summary>
    public async Task<IReadOnlyList<string>> GetFoldersAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var channelFolders = await context.Channels.AsNoTracking()
            .Where(c => c.DownloadFolder != null && c.DownloadFolder != "")
            .Select(c => c.DownloadFolder!)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var playlistFolders = await context.Playlists.AsNoTracking()
            .Where(p => p.DownloadFolder != null && p.DownloadFolder != "")
            .Select(p => p.DownloadFolder!)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return Folders(new[] { _downloadFolder() }.Concat(channelFolders).Concat(playlistFolders));
    }

    /// <summary>The folders that exist, each once, a folder inside another one left out.</summary>
    internal static IReadOnlyList<string> Folders(IEnumerable<string?> folders)
    {
        var existing = new List<string>();
        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder))
                continue;
            try
            {
                var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                if (Directory.Exists(full) && !existing.Any(f => AppPaths.SamePath(f, full)))
                    existing.Add(full);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        return existing.Where(f => !existing.Any(other => !ReferenceEquals(other, f) && TemporaryVideos.IsInside(f, other))).ToList();
    }

    /// <summary>Whether a file is inside one of <paramref name="folders"/>.</summary>
    internal static bool IsInLibrary(string? path, IReadOnlyList<string> folders) =>
        folders.Any(folder => TemporaryVideos.IsInside(path, folder));

    /// <summary>
    /// Looks at every downloaded video in the library's folders, or only at those of <paramref name="scope"/>, and lists
    /// what it found and would change.
    /// </summary>
    public async Task<TidyPlan> ScanAsync(TidyOptions options, IProgress<TidyProgress>? progress = null,
        CancellationToken cancellationToken = default, TidyScope? scope = null)
    {
        var watch = Stopwatch.StartNew();
        var folders = await GetFoldersAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Tidy files: scan of {Scope} started in {Count} folders ({Folders}); options {@Options}",
            scope?.ToString() ?? "the whole library", folders.Count, string.Join("; ", folders), options);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var chosen = await VideosOfAsync(context, scope, cancellationToken).ConfigureAwait(false);
        var others = await LoadOthersAsync(context, scope, cancellationToken).ConfigureAwait(false);
        var videos = await chosen
            .Where(v => v.FilePath != null && v.FilePath != "")
            .OrderBy(v => v.Id)
            .Select(v => new TidyVideo(v.Id, v.Title, v.FilePath!, v.ThumbnailFilePath, v.InfoJsonPath, v.DurationSeconds, v.SeparateFiles))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        videos = videos.Select(v => v with
        {
            FilePath = FullPath(v.FilePath) ?? v.FilePath,
            ThumbnailFilePath = FullPath(v.ThumbnailFilePath),
            InfoJsonPath = FullPath(v.InfoJsonPath),
            SeparateFiles = SeparateFiles.Map(v.SeparateFiles, FullPath)
        }).ToList();
        var separate = await SeparateFilesOfOneVideoAsync(context, videos, cancellationToken).ConfigureAwait(false);

        // Paths are compared here, in memory, never in SQL (stored paths can differ in casing and slashes)
        var inside = videos.Where(v => IsInLibrary(v.FilePath, folders)).ToList();
        var outside = videos.Count - inside.Count;
        var probe = options.CheckPlayable && CanCheckPlayable ? _probe : null;
        var playableSkipped = options.CheckPlayable && probe == null;
        if (playableSkipped)
        {
            _logger.LogWarning(
                "Tidy files: ffprobe (FFmpeg) was not found, so the playable check of {Videos} videos is skipped; the window tells the user to install or locate FFmpeg in Settings",
                inside.Count);
        }

        var plan = await Task.Run(() => ScanVideosAsync(inside, others, separate, folders, options, probe, progress, cancellationToken), cancellationToken)
            .ConfigureAwait(false);

        if (options.RemoveWithoutAddress)
            plan.AddRange(await WithoutAddressAsync(chosen, cancellationToken).ConfigureAwait(false));
        // The archives are the whole library's
        if (options.DeleteDownloadArchive && scope == null)
        {
            var archives = await Task.Run(() => FindArchives(folders), cancellationToken).ConfigureAwait(false);
            plan.InsertRange(0, archives.Select(archive => new TidyItem(TidyItemKind.DeleteArchive, 0, Loc.T("Tidy.ArchiveTitle"), archive)));
        }

        _logger.LogInformation(
            "Tidy files: scanned {Videos} videos ({Outside} outside the library's folders) in {Elapsed} ms: {Found} found, {Changes} changes",
            inside.Count, outside, watch.ElapsedMilliseconds, plan.Count(i => !i.IsChange), plan.Count(i => i.IsChange));
        return new TidyPlan(plan, inside.Count, outside, folders, playableSkipped);
    }

    /// <summary>The one download archive, or those beside the videos in <paramref name="folders"/>, as Settings keep it.</summary>
    private List<string> FindArchives(IReadOnlyList<string> folders)
    {
        if (!_archivesBesideVideos())
            return CheckedArchive(_archive()) is { } one ? [one] : [];
        return DownloadArchive.FindBesideVideos(folders).Select(CheckedArchive).OfType<string>().ToList();
    }

    /// <summary>
    /// The download archive, when it is there and holds what yt-dlp writes in one ("youtube dQw4w9WgXcQ"): its path can
    /// be typed in Settings, and another file of the user's is never deleted for it.
    /// </summary>
    private string? CheckedArchive(string? path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return null;
            var full = Path.GetFullPath(path);
            var lines = File.ReadLines(full).Where(l => !string.IsNullOrWhiteSpace(l)).Take(20).ToList();
            if (lines.All(l => l.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Length == 2))
                return full;
            _logger.LogWarning("Tidy files: {File} is set as the download archive but does not look like one; it is left alone", full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _logger.LogWarning("Tidy files: the download archive could not be read: {Error}", ex.Message);
        }

        return null;
    }

    private sealed record TidyVideo(int Id, string Title, string FilePath, string? ThumbnailFilePath, string? InfoJsonPath, int? DurationSeconds, string? SeparateFiles);

    private async Task<List<TidyItem>> ScanVideosAsync(IReadOnlyList<TidyVideo> videos, OtherVideos? others, HashSet<string> separate,
        IReadOnlyList<string> folders, TidyOptions options, IMediaDetailProbe? probe, IProgress<TidyProgress>? progress, CancellationToken cancellationToken)
    {
        var items = new List<TidyItem>();
        var done = 0;
        // Each folder is listed once, whatever the number of videos in it
        foreach (var group in videos.GroupBy(v => Path.GetDirectoryName(Path.GetFullPath(v.FilePath)) ?? string.Empty,
                     OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var listing = ListFolder(group.Key);
            if (others != null)
                listing.VideoNames.UnionWith(others.NamesIn(group.Key));
            foreach (var video in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ScanVideoAsync(video, others, group.Key, listing, separate, folders, options, probe, items, cancellationToken).ConfigureAwait(false);
                progress?.Report(new TidyProgress(++done, videos.Count));
            }
        }

        return items;
    }

    private sealed record FolderListing(bool Exists, HashSet<string> Files, HashSet<string> VideoNames);

    private FolderListing ListFolder(string folder)
    {
        var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var files = new HashSet<string>(comparer);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(folder))
            return new FolderListing(false, files, names);
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder))
                files.Add(file);
            // A dubbed audio track ("Talk.es.m4a") is part of its video, not a video of its own
            names.UnionWith(LanguageFiles.VideoNames(files.Where(f => VideoExtensions.Contains(Path.GetExtension(f)))));

            foreach (var sub in CompanionFilePlacer.SubFolders.Select(s => Path.Combine(folder, s)).Where(Directory.Exists))
                files.UnionWith(Directory.EnumerateFiles(sub));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Tidy files: could not list {Folder}: {Error}", folder, ex.Message);
        }

        return new FolderListing(true, files, names);
    }

    private async Task ScanVideoAsync(TidyVideo video, OtherVideos? others, string folder, FolderListing listing, HashSet<string> separate,
        IReadOnlyList<string> folders, TidyOptions options, IMediaDetailProbe? probe, List<TidyItem> items, CancellationToken cancellationToken)
    {
        var path = Path.GetFullPath(video.FilePath);
        if (!listing.Files.Contains(path))
        {
            // A folder whose drive is not connected says nothing about the file
            var driveThere = listing.Exists || (DiskSpace.RootOf(folder) is { } root && Directory.Exists(root));
            if (options.CheckMissingFiles && driveThere)
                items.Add(new TidyItem(TidyItemKind.FileMissing, video.Id, video.Title, path));
            return;
        }

        var name = Path.GetFileNameWithoutExtension(path);
        var companions = listing.Files
            .Where(f => !string.Equals(f, path, StringComparison.OrdinalIgnoreCase) && MisplacedVideoMover.IsCompanionExtension(f))
            .Where(f => string.Equals(MisplacedVideoMover.OwnerName(Path.GetFileName(f), n => listing.VideoNames.Contains(n) || n == name), name,
                StringComparison.OrdinalIgnoreCase))
            // and those with a name or folder of their own, which the library recorded
            .Union(SeparateFiles.Read(video.SeparateFiles).Where(f => separate.Contains(f) && MisplacedVideoMover.IsCompanionExtension(f) && File.Exists(f)),
                StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (probe != null && !await IsPlayableAsync(probe, path, video.DurationSeconds, cancellationToken).ConfigureAwait(false))
        {
            var delete = options.DeleteUnplayable && others?.Use(path) != true;
            items.Add(new TidyItem(delete ? TidyItemKind.DeleteUnplayable : TidyItemKind.Unplayable, video.Id, video.Title, path));
        }

        var thumbnails = companions.Where(f => CompanionFilePlacer.KindOf(f) == CompanionFilePlacer.Kind.Thumbnail).ToList();
        var infoFiles = companions.Where(f => CompanionFilePlacer.KindOf(f) == CompanionFilePlacer.Kind.InfoJson).ToList();
        if (options.CheckThumbnails && thumbnails.Count == 0 && !FileExists(video.ThumbnailFilePath))
            items.Add(new TidyItem(TidyItemKind.NoThumbnail, video.Id, video.Title, path));
        if (options.CheckMetadata && infoFiles.Count == 0 && !FileExists(video.InfoJsonPath))
            items.Add(new TidyItem(TidyItemKind.NoMetadata, video.Id, video.Title, path));

        // A file with this name can be a video's of another source that uses the same folder
        if (others?.ShareNameWith(path) == true)
            return;

        foreach (var file in companions)
        {
            if (others?.Use(file) == true)
                continue;
            var change = PlanFor(file, folder, options);
            if (change == null)
                continue;
            // Never a file, or a place, outside the library's folders
            if (!IsInLibrary(file, folders) || (change.Value.Destination is { } to && (!IsInLibrary(to, folders) || File.Exists(to))))
                continue;
            items.Add(new TidyItem(change.Value.Kind, video.Id, video.Title, file, change.Value.Destination));
        }
    }

    /// <summary>What <paramref name="options"/> say to do with one file saved with a video in <paramref name="videoFolder"/>.</summary>
    internal static (TidyItemKind Kind, string? Destination)? PlanFor(string file, string videoFolder, TidyOptions options)
    {
        var fileName = Path.GetFileName(file);
        if (fileName.EndsWith(".annotations.xml", StringComparison.OrdinalIgnoreCase))
            return options.DeleteAnnotations ? (TidyItemKind.DeleteFile, null) : null;

        var kind = CompanionFilePlacer.KindOf(file);
        var action = kind switch
        {
            CompanionFilePlacer.Kind.Thumbnail => options.Thumbnails,
            CompanionFilePlacer.Kind.Description => options.Descriptions,
            CompanionFilePlacer.Kind.InfoJson => options.InfoFiles,
            _ => TidyFileAction.Keep
        };
        if (kind == null)
            return null;
        if (action == TidyFileAction.Delete)
            return (TidyItemKind.DeleteFile, null);

        // A thumbnail that is converted and moved goes to its new place in one change
        if (options.ConvertWebp && kind == CompanionFilePlacer.Kind.Thumbnail && ThumbnailConverter.IsWebp(file))
        {
            var place = MoveFor(file, videoFolder, kind.Value, action)?.Destination ?? file;
            return (TidyItemKind.ConvertFile, Path.ChangeExtension(place, ".jpg"));
        }

        return MoveFor(file, videoFolder, kind.Value, action);
    }

    private static (TidyItemKind Kind, string? Destination)? MoveFor(
        string file, string videoFolder, CompanionFilePlacer.Kind kind, TidyFileAction action)
    {
        if (action == TidyFileAction.Keep)
            return null;
        var fileName = Path.GetFileName(file);
        var parent = Path.GetDirectoryName(file) ?? string.Empty;
        var inSubFolder = !AppPaths.SamePath(parent, videoFolder);
        if (action == TidyFileAction.MoveToSubFolder)
        {
            return inSubFolder
                ? null
                : (TidyItemKind.MoveFile, Path.Combine(videoFolder, CompanionFilePlacer.SubFolderFor(kind), fileName));
        }

        return inSubFolder ? (TidyItemKind.MoveFile, Path.Combine(videoFolder, fileName)) : null;
    }

    private static bool FileExists(string? path)
    {
        try
        {
            return !string.IsNullOrEmpty(path) && File.Exists(path);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether ffprobe reads the file and finds a picture or sound in it. Only the header is read: the packet read
    /// starts past the end.
    /// </summary>
    private async Task<bool> IsPlayableAsync(IMediaDetailProbe probe, string path, int? durationSeconds, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            var detail = await probe.ProbeAsync(path, (durationSeconds ?? 0) + 3600, limit.Token).ConfigureAwait(false);
            var playable = IsPlayable(detail);
            if (!playable)
                _logger.LogInformation("Tidy files: {File} cannot be played (ffprobe read {Streams} streams)", path, detail?.Streams.Count ?? 0);
            return playable;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // A probe that does not answer says nothing about the file
            _logger.LogWarning("Tidy files: ffprobe did not answer in time for {File}", path);
            return true;
        }
    }

    /// <summary>A file ffprobe read, with a picture (not cover art) or sound.</summary>
    internal static bool IsPlayable(MediaProbeDetail? detail) =>
        detail != null && detail.Streams.Any(s => (s.Kind == "video" && !s.IsCoverArt) || s.Kind == "audio");

    /// <summary>
    /// Makes the chosen changes: deletes or moves each file, once more checking that it, and where it goes, are inside
    /// the library's folders. A video's recorded thumbnail or info file follows the file. Never throws for one file:
    /// its problem is listed.
    /// </summary>
    public async Task<TidyResult> ApplyAsync(IEnumerable<TidyItem> items, CancellationToken cancellationToken = default, TidyScope? scope = null)
    {
        var changes = items.Where(i => i.IsChange).ToList();
        var folders = await GetFoldersAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Tidy files: applying {Count} changes", changes.Count);
        var deleted = 0;
        var moved = 0;
        var converted = 0;
        var archives = changes.Any(i => i.Kind == TidyItemKind.DeleteArchive) ? FindArchives(folders) : [];
        var problems = new List<string>();
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var others = await LoadOthersAsync(context, scope, cancellationToken).ConfigureAwait(false);
        var own = scope == null
            ? null
            : (await (await VideosOfAsync(context, scope, cancellationToken).ConfigureAwait(false))
                .Select(v => new { v.Id, v.FilePath }).ToListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(v => v.Id, v => FullPath(v.FilePath));
        foreach (var item in changes.Where(i => i.Kind is not (TidyItemKind.RemoveVideo or TidyItemKind.DeleteUnplayable)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (item.Kind == TidyItemKind.DeleteArchive)
                {
                    // Can be outside the library's folders: only an archive the settings use now may go
                    if (archives.Find(a => AppPaths.SamePath(a, item.Path)) is not { } archive)
                    {
                        problems.Add(Loc.F("Tidy.ProblemGone", item.Path));
                        continue;
                    }

                    _logger.LogInformation("Tidy files: {Outcome} the download archive {File}", _trash.Delete(archive), archive);
                    deleted++;
                    continue;
                }

                if (!IsInLibrary(item.Path, folders) || (item.Destination != null && !IsInLibrary(item.Destination, folders)))
                {
                    problems.Add(Loc.F("Tidy.ProblemOutside", item.Path));
                    _logger.LogWarning("Tidy files: left {File} alone, it is outside the library's folders", item.Path);
                    continue;
                }

                // The library may have changed since the scan
                if (own != null && (!own.TryGetValue(item.VideoId, out var videoFile) || string.IsNullOrEmpty(videoFile) ||
                                    others!.ShareNameWith(videoFile) || others.Use(item.Path)))
                {
                    problems.Add(Loc.F("Tidy.ProblemOther", item.Path));
                    _logger.LogWarning("Tidy files: left {File} alone, it is not (only) of {Scope}", item.Path, scope!);
                    continue;
                }

                if (!File.Exists(item.Path))
                {
                    problems.Add(Loc.F("Tidy.ProblemGone", item.Path));
                    continue;
                }

                string? newPath;
                if (item.Kind == TidyItemKind.DeleteFile)
                {
                    var outcome = _trash.Delete(item.Path);
                    _logger.LogInformation("Tidy files: {Outcome} {File}", outcome, item.Path);
                    deleted++;
                    newPath = null;
                }
                else
                {
                    var destination = item.Destination!;
                    if (File.Exists(destination))
                    {
                        problems.Add(Loc.F("Tidy.ProblemExists", destination));
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    if (item.Kind == TidyItemKind.ConvertFile)
                    {
                        if (!await Task.Run(() => ThumbnailConverter.ToJpeg(item.Path, destination), cancellationToken).ConfigureAwait(false))
                        {
                            problems.Add(Loc.F("Tidy.ProblemConvert", item.Path));
                            _logger.LogWarning("Tidy files: {File} could not be read as a picture; it is left as it is", item.Path);
                            continue;
                        }

                        converted++;
                        // The JPG is there: the record follows it, whatever happens to the WebP file
                        await FollowAsync(context, item, destination, cancellationToken).ConfigureAwait(false);
                        _logger.LogInformation("Tidy files: saved {File} as {Destination}; {Outcome} the WebP file",
                            item.Path, destination, _trash.Delete(item.Path));
                        continue;
                    }

                    File.Move(item.Path, destination);
                    _logger.LogInformation("Tidy files: moved {File} to {Destination}", item.Path, destination);
                    moved++;
                    newPath = destination;
                }

                await FollowAsync(context, item, newPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                problems.Add(Loc.F("Tidy.ProblemFile", item.Path, ex.Message));
                _logger.LogWarning("Tidy files: could not change {File}: {Error}", item.Path, ex.Message);
            }
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        // After the files saved with them: those are only touched while the video still has its file
        deleted += await DeleteUnplayableAsync(changes.Where(i => i.Kind == TidyItemKind.DeleteUnplayable).ToList(), scope, folders, problems, cancellationToken)
            .ConfigureAwait(false);
        var removed = await RemoveWithoutAddressAsync(changes.Where(i => i.Kind == TidyItemKind.RemoveVideo).ToList(), scope, problems, cancellationToken)
            .ConfigureAwait(false);
        _logger.LogInformation("Tidy files: {Deleted} deleted, {Moved} moved, {Converted} converted, {Removed} taken out of the library, {Problems} problems",
            deleted, moved, converted, removed, problems.Count);
        return new TidyResult(deleted, moved, problems, converted, removed);
    }

    /// <summary>The video's record of the file now names where it went, or nothing when it was deleted.</summary>
    private async Task FollowAsync(MakeItOfflineDbContext context, TidyItem item, string? newPath, CancellationToken cancellationToken)
    {
        var video = await context.Videos.FindAsync([item.VideoId], cancellationToken).ConfigureAwait(false);
        if (video == null)
            return;
        bool IsIt(string? stored) => AppPaths.SameStoredPath(FullPath(stored), item.Path);
        if (IsIt(video.ThumbnailFilePath))
            video.ThumbnailFilePath = newPath;
        if (IsIt(video.InfoJsonPath))
            video.InfoJsonPath = newPath;
        video.SeparateFiles = SeparateFiles.Map(video.SeparateFiles, path => IsIt(path) ? newPath : path);
    }
}
