using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data;

/// <summary>A rename that was not done, with a message to show as it is. Nothing was changed.</summary>
public sealed class RenameRefusedException(string message) : Exception(message);

/// <summary>What renaming a video did.</summary>
/// <param name="Title">The title it shows now.</param>
/// <param name="FilePath">Its media file now (unchanged when the file was not renamed).</param>
/// <param name="FilesRenamed">How many files on disk were renamed: the media file and the files that go with it.</param>
public sealed record VideoRenameResult(string Title, string? FilePath, int FilesRenamed);

/// <summary>What renaming the files of a video named after its ID did.</summary>
/// <param name="Renamed">Whether they have the new name now.</param>
/// <param name="OldName">The media file's name before.</param>
/// <param name="NewName">The name it has now, or would have got.</param>
/// <param name="Files">How many files were renamed.</param>
/// <param name="Kept">The files that kept their name, because another file already has the new one.</param>
/// <param name="Problem">Why nothing was renamed.</param>
public sealed record NamedAfterIdResult(bool Renamed, string OldName, string NewName, int Files = 0, IReadOnlyList<string>? Kept = null,
    string? Problem = null);

/// <summary>
/// The files in a folder and in its sub-folders, read once: a channel's folder can hold tens of thousands of files, which
/// takes seconds to list, and a check can rename hundreds of videos in it. Read again when something else, such as a
/// download, added or removed a file there.
/// </summary>
internal sealed class FolderListings
{
    private sealed record Listing(List<string> Files, List<(string Folder, DateTime Changed)> Read);

    private readonly Dictionary<string, Listing> _listings = new(StringComparer.Ordinal);

    public IReadOnlyList<string> Of(string folder)
    {
        if (IsCurrent(folder))
            return _listings[folder].Files;
        var read = new List<(string Folder, DateTime Changed)> { (folder, Directory.GetLastWriteTimeUtc(folder)) };
        var files = new List<string>();
        var folders = new List<DirectoryInfo>();
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Options(ignoreInaccessible: false)))
        {
            if (entry is DirectoryInfo sub)
                folders.Add(sub);
            else
                files.Add(entry.FullName);
        }

        // The folders for thumbnails and data can be hidden, and can be links to another drive. Any other folder that is
        // a link leads to files that are not of the videos here. When a folder of the videos' own files cannot be read
        // now, nothing is renamed: they would be left behind.
        foreach (var sub in folders)
        {
            var own = CompanionFilePlacer.IsSubFolderName(sub.Name);
            if (!own && sub.LinkTarget != null)
                continue;
            read.Add((sub.FullName, Directory.GetLastWriteTimeUtc(sub.FullName)));
            files.AddRange(Directory.EnumerateFiles(sub.FullName, "*", Options(ignoreInaccessible: !own)));
        }

        _listings[folder] = new Listing(files, read);
        return files;
    }

    /// <summary>Whether nothing was added, removed or renamed in the folder since it was read.</summary>
    public bool IsCurrent(string folder) =>
        _listings.TryGetValue(folder, out var known) && known.Read.All(place => Directory.GetLastWriteTimeUtc(place.Folder) == place.Changed);

    /// <summary>
    /// The files of one video there were just renamed, which the others do not need to know. <paramref name="wasCurrent"/>
    /// is what <see cref="IsCurrent"/> said right before.
    /// </summary>
    public void Renamed(string folder, bool wasCurrent)
    {
        if (!wasCurrent)
            _listings.Remove(folder);
        else if (_listings.TryGetValue(folder, out var known))
            _listings[folder] = known with { Read = known.Read.ConvertAll(place => (place.Folder, Directory.GetLastWriteTimeUtc(place.Folder))) };
    }

    private static EnumerationOptions Options(bool ignoreInaccessible) => new() { AttributesToSkip = 0, IgnoreInaccessible = ignoreInaccessible };
}

/// <summary>
/// Renames channels, playlists and videos in the library. A channel or playlist keeps the name the site reports in
/// <see cref="Channel.Name"/>, so checks and its download folder are not affected. A video's new title goes in
/// <see cref="Video.Title"/> (the search index follows it) and the site's title is kept in <see cref="Video.OriginalTitle"/>.
/// Optionally the video's file and the files that go with it are renamed too.
/// </summary>
public sealed partial class LibraryRename
{
    /// <summary>The longest name or title that can be given.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The longest file name, without the folder, that renaming makes.</summary>
    public const int MaxFileNameLength = 200;

    /// <summary>Characters no file name may have, on any system, so a library can move between systems.</summary>
    private static readonly char[] InvalidFileNameChars = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];

    private static readonly HashSet<string> ReservedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;

    public LibraryRename(IDbContextFactory<MakeItOfflineDbContext> contextFactory, ILoggerService logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    /// <summary>
    /// Gives the channel a name of its own. A blank name, or the name on the site, takes the rename away.
    /// Returns the name it shows now.
    /// </summary>
    public async Task<string> RenameChannelAsync(int channelId, string? newName, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var channel = await context.Channels.FirstOrDefaultAsync(c => c.Id == channelId, cancellationToken)
                      ?? throw new RenameRefusedException(Loc.T("Rename.ChannelGone"));

        var before = channel.DisplayName;
        channel.CustomName = CustomNameFor(newName, channel.Name);
        await context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Renamed channel: ChannelId={ChannelId}, From={From}, To={To}, NameOnSite={NameOnSite}",
            channelId, before, channel.DisplayName, channel.Name);
        return channel.DisplayName;
    }

    /// <summary>
    /// Gives the playlist a name of its own. A blank name, or the name on the site, takes the rename away.
    /// Returns the name it shows now.
    /// </summary>
    public async Task<string> RenamePlaylistAsync(int playlistId, string? newName, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var playlist = await context.Playlists.FirstOrDefaultAsync(p => p.Id == playlistId, cancellationToken)
                       ?? throw new RenameRefusedException(Loc.T("Rename.PlaylistGone"));

        var before = playlist.DisplayName;
        playlist.CustomName = CustomNameFor(newName, playlist.Name);
        await context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Renamed playlist: PlaylistId={PlaylistId}, From={From}, To={To}, NameOnSite={NameOnSite}",
            playlistId, before, playlist.DisplayName, playlist.Name);
        return playlist.DisplayName;
    }

    /// <summary>The custom name to store: null when blank or the same as the site's name.</summary>
    internal static string? CustomNameFor(string? newName, string nameOnSite)
    {
        var name = newName?.Trim() ?? string.Empty;
        if (name.Length > MaxNameLength)
            throw new RenameRefusedException(Loc.F("Rename.NameTooLong", MaxNameLength));
        return name.Length == 0 || string.Equals(name, nameOnSite, StringComparison.Ordinal) ? null : name;
    }

    /// <summary>
    /// Renames the video in the library, and with <paramref name="renameFile"/> also its file and the files that go
    /// with it (thumbnail, info file, subtitles), which get the new title as their name. A blank title gives back the
    /// site's title. Nothing is changed when a file cannot be renamed: files already renamed are put back.
    /// </summary>
    /// <exception cref="RenameRefusedException">The title or file name cannot be used, a file of that name is already
    /// there, or a file could not be renamed.</exception>
    public async Task<VideoRenameResult> RenameVideoAsync(int videoId, string? newTitle, bool renameFile,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var video = await context.Videos
                        .Include(v => v.SubtitleFiles)
                        .FirstOrDefaultAsync(v => v.Id == videoId, cancellationToken)
                    ?? throw new RenameRefusedException(Loc.T("Rename.VideoGone"));

        var title = newTitle?.Trim() ?? string.Empty;
        if (title.Length == 0)
            title = video.OriginalTitle ?? throw new RenameRefusedException(Loc.T("Rename.TypeATitle"));
        if (title.Length > MaxNameLength)
            throw new RenameRefusedException(Loc.F("Rename.TitleTooLong", MaxNameLength));

        var before = video.Title;
        if (!string.Equals(title, video.Title, StringComparison.Ordinal))
        {
            video.OriginalTitle ??= video.Title;
            video.Title = title;
            if (string.Equals(video.OriginalTitle, title, StringComparison.Ordinal))
                video.OriginalTitle = null;
        }

        var moves = renameFile ? PlanFileRenames(video, title, await SeparateFiles.SharedAsync(context, video, cancellationToken)) : [];
        var done = await MoveAndSaveAsync(context, moves, videoId, title, cancellationToken);

        _logger.LogInformation(
            "Renamed video: VideoId={VideoId}, From={From}, To={To}, TitleOnSite={TitleOnSite}, FilesRenamed={Files}",
            videoId, before, video.Title, video.OriginalTitle ?? video.Title, done);
        return new VideoRenameResult(video.Title, video.FilePath, done);
    }

    /// <summary>
    /// Gives the video's file the name <paramref name="newStem"/> (without its extension), and the files that go with
    /// it the same name, as <see cref="RenameVideoAsync"/> does; the title stays. Nothing is changed when a file cannot
    /// be renamed: files already renamed are put back. Returns the media file's path now.
    /// </summary>
    /// <exception cref="RenameRefusedException">The name cannot be used, a file of that name is already there, the
    /// video has no file, or a file could not be renamed.</exception>
    /// <param name="plannedPath">The file the name was made for: nothing is renamed when the video has another one now.</param>
    public async Task<string?> RenameVideoFilesAsync(int videoId, string newStem, CancellationToken cancellationToken = default,
        string? plannedPath = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var video = await context.Videos
                        .Include(v => v.SubtitleFiles)
                        .FirstOrDefaultAsync(v => v.Id == videoId, cancellationToken)
                    ?? throw new RenameRefusedException(Loc.T("Rename.VideoGone"));

        if (plannedPath != null && !AppPaths.SameStoredPath(video.FilePath, plannedPath))
            throw new RenameRefusedException(Loc.T("Rename.NoFileToRename"));

        var moves = PlanFileRenames(video, newStem, await SeparateFiles.SharedAsync(context, video, cancellationToken));
        var done = await MoveAndSaveAsync(context, moves, videoId, newStem, cancellationToken);
        _logger.LogInformation("Renamed the files of VideoId={VideoId} to {Name}: FilesRenamed={Files}", videoId, newStem, done);
        return video.FilePath;
    }

    /// <summary>
    /// Renames the files of a video that are named after its ID ("youtube video #abc.mp4"). No other video's file has
    /// that name, so every file named after it goes along, whatever its type and whichever sub-folder it is in. Other
    /// entries of the same video that have the same file follow it. A picture or other file that already has the new name
    /// stays and stops nothing: the one named after the ID keeps its name, or is deleted when both are the same.
    /// </summary>
    /// <param name="plannedPath">The file the name was made for: nothing is renamed when the video has another one now.</param>
    /// <param name="nameIsProof">Whether a video's file must keep the ID in its name
    /// (<see cref="SubscriptionFileCheck.NameIsProof"/>).</param>
    /// <param name="listings">The folders read so far in this run.</param>
    /// <exception cref="RenameRefusedException">As for <see cref="RenameVideoFilesAsync"/>, when the video itself cannot be
    /// renamed.</exception>
    internal async Task<NamedAfterIdResult?> RenameFilesNamedAfterIdAsync(int videoId, string plannedPath, string newStem,
        Func<Video, bool> nameIsProof, FolderListings listings, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var video = await context.Videos.Include(v => v.SubtitleFiles).FirstOrDefaultAsync(v => v.Id == videoId, cancellationToken);
        if (video is not { IsDownloaded: true } || !AppPaths.SameStoredPath(video.FilePath, plannedPath) || nameIsProof(video))
            return null;

        var id = DuplicateDetectionService.ExtractId(video.Url);
        var stem = Path.GetFileNameWithoutExtension(plannedPath);
        var newName = newStem + Path.GetExtension(plannedPath);
        NamedAfterIdResult Refused(string problem) => new(false, Path.GetFileName(plannedPath), newName, Problem: problem);
        // A video or audio file of that name, also of another type, has pictures and subtitles of its own under it
        if (SystemShell.MediaFileNamed(Path.Combine(Path.GetDirectoryName(plannedPath)!, newStem), except: plannedPath) != null)
            return Refused(Loc.T("FileNameRefresh.ProblemFileThere"));

        var others = await EntriesWithFilesNamedAsync(context, videoId, stem, cancellationToken);
        var places = new RealPlaces();
        var copyIds = others.Where(o => places.SameExactly(o.FilePath, plannedPath)).Select(o => o.Id).ToList();
        var copies = copyIds.Count == 0 ? [] : await context.Videos.Include(v => v.SubtitleFiles)
            .Where(v => copyIds.Contains(v.Id)).ToListAsync(cancellationToken);
        if (copies.Any(c => (c.Url != video.Url && (id == null || DuplicateDetectionService.ExtractId(c.Url) != id)) || nameIsProof(c)))
        {
            _logger.LogInformation("The files of VideoId={VideoId} keep their name: another video has the same file", videoId);
            return Refused(Loc.T("FileNameRefresh.ProblemOtherVideo"));
        }

        others.RemoveAll(o => copyIds.Contains(o.Id));
        var otherMedia = others.Select(o => o.FilePath).OfType<string>().Where(f => f.Length > 0).ToList();
        bool GoesWithAnother(string file) => otherMedia.Any(media => GoesWith(file, media, places));
        if (GoesWithAnother(plannedPath))
        {
            _logger.LogInformation("The files of VideoId={VideoId} keep their name: another entry has a file of the same name there", videoId);
            return Refused(Loc.T("FileNameRefresh.ProblemOtherVideo"));
        }

        // Also a file this entry has recorded stays when it is named after another video there: both find it as it is
        var recorded = others.SelectMany(RecordedFiles).ToList();
        var named = FilesNamedAfter(plannedPath, id, listings).Concat(copies.Prepend(video).SelectMany(RecordedFiles))
            .ToLookup(file => recorded.Any(other => places.Same(other, file)) || GoesWithAnother(file));
        var taken = new List<FileRename>();
        var moves = PlanFileRenames(video, newStem, named[true].ToList(), taken, named[false].ToList(), places);
        if (moves.All(move => !places.SameExactly(move.From, plannedPath)))
            return Refused(Loc.T("FileNameRefresh.ProblemFileThere"));
        foreach (var entry in copies.Prepend(video))
        {
            Func<FileRename, FileRename> follow = move => move with { Save = to => { move.Save(to); Follow(entry, move.From, to, places); } };
            moves = moves.ConvertAll(move => follow(move));
            taken = taken.ConvertAll(move => follow(move));
        }

        // The same file under both names: the entries take the one with the right name, unless it is another video's
        var doubles = new List<FileRename>();
        if (taken.Count > 0)
        {
            var owned = (await EntriesWithFilesNamedAsync(context, videoId, newStem, cancellationToken)).SelectMany(RecordedFiles).ToList();
            foreach (var file in taken)
            {
                if (!owned.Any(other => places.Same(other, file.To)) && SameContent(file.From, file.To))
                    doubles.Add(file);
            }
        }
        foreach (var copy in copies)
        {
            if (FileNameRefresh.IsTitleOfId(copy.OriginalTitle ?? copy.Title, id))
                copy.SetTitleFromSite(video.OriginalTitle ?? video.Title);
        }

        foreach (var file in doubles)
            file.Save(file.To);
        var folder = Path.GetDirectoryName(plannedPath)!;
        var current = listings.IsCurrent(folder);
        var done = await MoveAndSaveAsync(context, moves, videoId, newStem, cancellationToken);
        // Only now: the library no longer names them
        foreach (var file in doubles)
            DeleteDouble(file);
        listings.Renamed(folder, current);
        var kept = taken.Except(doubles).Select(file => Path.GetFileName(file.From)).ToList();
        _logger.LogInformation(
            "Renamed the files of VideoId={VideoId}, named after its ID, to {Name}: FilesRenamed={Files}, OtherEntries={Copies}, Kept={Kept}, Doubles={Doubles}",
            videoId, newStem, done, copies.Count, kept.Count, doubles.Count);
        return new NamedAfterIdResult(true, Path.GetFileName(plannedPath), newName, done, kept);
    }

    /// <summary>Every other entry with a file of such a name in any of its records.</summary>
    private static async Task<List<Video>> EntriesWithFilesNamedAsync(MakeItOfflineDbContext context, int videoId, string stem,
        CancellationToken cancellationToken)
    {
        var like = AppPaths.FileNameLikePattern(stem) + "%";
        var withSubtitle = await context.Set<SubtitleFile>().AsNoTracking()
            .Where(s => s.VideoId != videoId && EF.Functions.Like(s.FilePath, like, AppPaths.LikeEscape))
            .Select(s => s.VideoId).Distinct().ToListAsync(cancellationToken);
        return await context.Videos.AsNoTracking().Include(v => v.SubtitleFiles)
            .Where(v => v.Id != videoId && (withSubtitle.Contains(v.Id) ||
                EF.Functions.Like(v.FilePath!, like, AppPaths.LikeEscape) ||
                EF.Functions.Like(v.ThumbnailFilePath!, like, AppPaths.LikeEscape) ||
                EF.Functions.Like(v.ThumbnailUrl!, like, AppPaths.LikeEscape) ||
                EF.Functions.Like(v.InfoJsonPath!, like, AppPaths.LikeEscape) ||
                EF.Functions.Like(v.PartialFilePath!, like, AppPaths.LikeEscape) ||
                EF.Functions.Like(v.SeparateFiles!, like, AppPaths.LikeEscape)))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Whether two files hold the same. Not when one is a link, which may lead to the other, or cannot be read.
    /// </summary>
    private static bool SameContent(string first, string second)
    {
        try
        {
            if (new FileInfo(first).LinkTarget != null || new FileInfo(second).LinkTarget != null)
                return false;
            using var one = File.OpenRead(first);
            using var two = File.OpenRead(second);
            return SameContent(one, two);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool SameContent(FileStream one, FileStream two)
    {
        if (one.Length != two.Length)
            return false;
        byte[] left = new byte[81920], right = new byte[81920];
        while (true)
        {
            var read = one.ReadAtLeast(left, left.Length, throwOnEndOfStream: false);
            var same = two.ReadAtLeast(right, right.Length, throwOnEndOfStream: false);
            if (read != same || !left.AsSpan(0, read).SequenceEqual(right.AsSpan(0, same)))
                return false;
            if (read < left.Length)
                return true;
        }
    }

    private void DeleteDouble(FileRename file)
    {
        try
        {
            // Compared again with both held open: another program may have written one of them meanwhile. The one that
            // stays cannot be changed or deleted before the other is gone, nor that one be written.
            using var stays = new FileStream(file.To, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var goes = new FileStream(file.From, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (!SameContent(stays, goes))
            {
                _logger.LogInformation("The files of a video kept: {File} is no longer the same as {Same}", file.From, file.To);
                return;
            }

            File.Delete(file.From);
            _logger.LogInformation("Deleted {File}: {Same} is the same file", file.From, file.To);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not delete {File}, a copy of {Same}: {Error}", file.From, file.To, ex.Message);
        }
    }

    /// <summary>The files beside a video, and in the sub-folders there, whose name is the video's with something after it.</summary>
    private static List<string> FilesNamedAfter(string videoPath, string? id, FolderListings listings)
    {
        var stem = Path.GetFileNameWithoutExtension(videoPath);
        return listings.Of(Path.GetDirectoryName(videoPath)!).Where(file => IsNamedAfter(Path.GetFileName(file))).ToList();

        // An ID can go on with a letter, digit, "_" or "-"; YouTube's always have 11 characters
        bool IsNamedAfter(string name) =>
            name.Length > stem.Length && name.StartsWith(stem, StringComparison.OrdinalIgnoreCase) &&
            (name[stem.Length] is '.' or ' ' or '(' or '[' || (name[stem.Length] == '-' && id?.Length == 11));
    }

    /// <summary>
    /// Whether a file is named after another video ("#abc.Part2-poster.jpg" and "#abc.Part2.mp4") and is beside it or in
    /// a sub-folder there.
    /// </summary>
    private static bool GoesWith(string file, string media, RealPlaces places)
    {
        var name = Path.GetFileName(file);
        var stem = Path.GetFileNameWithoutExtension(media);
        if (!name.StartsWith(stem, StringComparison.OrdinalIgnoreCase) || (name.Length > stem.Length && char.IsLetterOrDigit(name[stem.Length])))
            return false;
        if (Path.GetDirectoryName(file) is not { Length: > 0 } folder || Path.GetDirectoryName(media) is not { Length: > 0 } mediaFolder)
            return false;
        // A sub-folder can be a link to another place: it is still a sub-folder where the link is
        var place = places.OfFolder(mediaFolder);
        var real = places.OfFolder(folder);
        return RealPlaces.SamePlace(real, place) || RealPlaces.SamePlace(Path.GetDirectoryName(real), place) ||
            (Path.GetDirectoryName(folder) is { Length: > 0 } parent && RealPlaces.SamePlace(places.OfFolder(parent), place));
    }

    /// <summary>Every file a library entry has recorded.</summary>
    private static IEnumerable<string> RecordedFiles(Video video) =>
        new[] { video.FilePath, video.ThumbnailFilePath, video.ThumbnailUrl, video.InfoJsonPath, video.PartialFilePath }
            .Concat(video.SubtitleFiles.Select(s => s.FilePath)).Concat(SeparateFiles.Read(video.SeparateFiles)).OfType<string>()
            .Where(Path.IsPathFullyQualified);

    /// <summary>
    /// Where files are once the links in their folders are followed, so that one file recorded by two paths is known as
    /// one. Each folder is looked up once.
    /// </summary>
    private sealed class RealPlaces
    {
        // More links than this in one path go round in a circle
        private const int MaxLinks = 40;
        private readonly Dictionary<string, string> _folders = new(StringComparer.Ordinal);

        public string Of(string file) =>
            Path.GetDirectoryName(file) is { Length: > 0 } folder ? Path.Combine(OfFolder(folder), Path.GetFileName(file)) : file;

        public string OfFolder(string folder) => Folder(folder, 0);

        /// <summary>
        /// Whether two paths can be one file. Other casing is another file on some disks and the same file on others, on
        /// every system: what can be another video's file is left alone.
        /// </summary>
        public bool Same(string? stored, string path) => Same(stored, path, SamePlace);

        /// <summary>Whether two paths are surely one file.</summary>
        public bool SameExactly(string? stored, string path) => Same(stored, path, AppPaths.SameStoredPath);

        /// <summary>Whether a record names the file that was just moved: one still there under other casing is another file.</summary>
        public bool Moved(string? stored, string from) => SameExactly(stored, from) || (Same(stored, from) && !File.Exists(stored));

        private bool Same(string? stored, string path, Func<string?, string?, bool> same) =>
            !string.IsNullOrEmpty(stored) && Path.IsPathFullyQualified(stored) && (same(stored, path) || same(Of(stored), Of(path)));

        public static bool SamePlace(string? a, string? b) =>
            AppPaths.SameStoredPath(a, b) || (!string.IsNullOrEmpty(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase));

        private string Folder(string folder, int links)
        {
            if (links > MaxLinks || Path.GetDirectoryName(folder) is not { Length: > 0 } parent)
                return folder;
            if (_folders.TryGetValue(folder, out var known))
                return known;
            // The parent first: a link such as "../archive" starts from where its folder really is
            var here = Path.Combine(Folder(parent, links), Path.GetFileName(folder));
            var info = new DirectoryInfo(here);
            return _folders[folder] = info.LinkTarget != null && info.ResolveLinkTarget(returnFinalTarget: false) is { } target
                ? Folder(Path.TrimEndingDirectorySeparator(target.FullName), links + 1)
                : here;
        }
    }

    /// <summary>Every record a library entry has of a file follows it.</summary>
    private static void Follow(Video video, string from, string to, RealPlaces places)
    {
        if (Moved(video.FilePath))
            video.FilePath = to;
        if (Moved(video.ThumbnailFilePath))
            video.ThumbnailFilePath = to;
        // A thumbnail found on disk can be recorded here
        if (Moved(video.ThumbnailUrl))
            video.ThumbnailUrl = to;
        if (Moved(video.InfoJsonPath))
            video.InfoJsonPath = to;
        if (Moved(video.PartialFilePath))
            video.PartialFilePath = to;
        foreach (var subtitle in video.SubtitleFiles.Where(s => Moved(s.FilePath)))
            subtitle.FilePath = to;
        video.SeparateFiles = SeparateFiles.Map(video.SeparateFiles, path => Moved(path) ? to : path);

        bool Moved(string? stored) => places.Moved(stored, from);
    }

    /// <summary>
    /// For a video whose file was replaced by another (it was converted): the files named after
    /// <paramref name="oldFile"/> get the name of the video's file now, so that they still belong to it. Files in
    /// <paramref name="shared"/>, and those whose new name is taken, stay as they are.
    /// </summary>
    /// <returns>The video as saved, and the files that stayed because their new name is taken.</returns>
    /// <exception cref="RenameRefusedException">The name cannot be used, or a file could not be renamed: files already
    /// renamed are put back.</exception>
    internal async Task<(Video Video, IReadOnlyList<string> Taken)> RenameCompanionsAsync(int videoId, string oldFile,
        IReadOnlyList<string> shared, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var video = await context.Videos
                        .Include(v => v.SubtitleFiles)
                        .FirstOrDefaultAsync(v => v.Id == videoId, cancellationToken)
                    ?? throw new RenameRefusedException(Loc.T("Rename.VideoGone"));

        // Planned as if the video still had its old file, which stays, as does the new one
        var newFile = video.FilePath!;
        var newStem = Path.GetFileNameWithoutExtension(newFile);
        video.FilePath = oldFile;
        var taken = new List<FileRename>();
        var moves = PlanFileRenames(video, newStem, [oldFile, newFile, .. shared], taken);
        video.FilePath = newFile;

        var done = await MoveAndSaveAsync(context, moves, videoId, newStem, cancellationToken);
        _logger.LogInformation("Renamed the files that go with VideoId={VideoId} to {Name}: FilesRenamed={Files}, Taken={Taken}",
            videoId, newStem, done, taken.Count);
        return (video, taken.ConvertAll(file => file.From));
    }

    /// <summary>Moves the files, records their new paths, and saves; on any failure puts every file back.</summary>
    private async Task<int> MoveAndSaveAsync(MakeItOfflineDbContext context, List<FileRename> moves, int videoId, string name,
        CancellationToken cancellationToken)
    {
        var done = new List<(string From, string To)>();
        using var turn = await LibraryFileMoves.EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var move in moves)
            {
                MoveFile(move.From, move.To);
                done.Add((move.From, move.To));
                move.Save(move.To);
                _logger.LogInformation("Renamed file {From} to {To}", move.From, move.To);
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PutBack(done);
            _logger.LogError(ex, "Could not rename video {VideoId} to {Name}; {Count} file(s) put back", videoId, name, done.Count);
            if (ex is IOException or UnauthorizedAccessException)
                throw new RenameRefusedException(Loc.F("Rename.FileCouldNotBeRenamed", ex.Message));
            throw;
        }

        return done.Count;
    }

    /// <summary>
    /// Why <paramref name="name"/> cannot be a file name, or null when it can. The same rules hold on every system.
    /// </summary>
    public static string? FileNameProblem(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Loc.T("Rename.TypeAFileName");
        if (name.IndexOfAny(InvalidFileNameChars) >= 0)
            return Loc.T("Rename.FileNameBadCharacters");
        if (name.Any(char.IsControl))
            return Loc.T("Rename.FileNameControlCharacters");
        if (name.EndsWith('.') || name.EndsWith(' ') || name.StartsWith(' '))
            return Loc.T("Rename.FileNameSpaceOrDot");
        if (name is "." or ".." || ReservedFileNames.Contains(name.Split('.')[0]))
            return Loc.F("Rename.FileNameReserved", name);
        if (name.Length > MaxFileNameLength)
            return Loc.F("Rename.FileNameTooLong", MaxFileNameLength);
        return null;
    }

    private sealed record FileRename(string From, string To, Action<string> Save);

    /// <summary>
    /// The files to rename: the media file, the recorded thumbnail, info file, unfinished download and subtitles, and
    /// the files beside it named after it. Each keeps what follows the old name ("Talk.en.vtt" → "New.en.vtt").
    /// Files not named after the video stay as they are, and so do those in <paramref name="shared"/>.
    /// </summary>
    /// <param name="taken">Gets the files whose new name is taken, which then stay; without it nothing is renamed at all.</param>
    /// <param name="named">The files named after this video, when the caller chose them; otherwise they are looked for.</param>
    private static List<FileRename> PlanFileRenames(Video video, string title, IReadOnlyList<string> shared, List<FileRename>? taken = null,
        IReadOnlyList<string>? named = null, RealPlaces? places = null)
    {
        if (string.IsNullOrEmpty(video.FilePath) || !File.Exists(video.FilePath))
            throw new RenameRefusedException(Loc.T("Rename.NoFileToRename"));

        var newStem = title;
        if (FileNameProblem(newStem) is { } problem)
            throw new RenameRefusedException(problem);

        var oldStem = Path.GetFileNameWithoutExtension(video.FilePath);
        var moves = new List<FileRename>();
        places ??= new RealPlaces();
        if (string.Equals(oldStem, newStem, StringComparison.Ordinal))
            return moves;

        Add(video.FilePath, path => video.FilePath = path);
        Add(video.ThumbnailFilePath, path => video.ThumbnailFilePath = path);
        Add(video.InfoJsonPath, path => video.InfoJsonPath = path);
        Add(video.PartialFilePath, path => video.PartialFilePath = path);
        foreach (var subtitle in video.SubtitleFiles)
            Add(subtitle.FilePath, path => subtitle.FilePath = path);
        foreach (var companion in named?.Concat(SeparateFiles.OnDisk(video)) ?? MisplacedVideoMover.CompanionFiles(video))
            Add(companion, path => SeparateFiles.Follow(video, [(companion, path)]));
        // A thumbnail found on disk can be recorded here too: the record follows the picture, but does not move it
        if (moves.FindIndex(m => places.Same(video.ThumbnailUrl, m.From)) is >= 0 and var picture)
        {
            var (from, _, save) = moves[picture];
            moves[picture] = moves[picture] with
            {
                Save = path =>
                {
                    save(path);
                    if (places.Moved(video.ThumbnailUrl, from))
                        video.ThumbnailUrl = path;
                }
            };
        }

        foreach (var move in moves.ToList())
        {
            if (Path.GetFileName(move.To).Length > 255)
                throw new RenameRefusedException(Loc.T("Rename.NewFileNameTooLong"));
            // A name that only differs in upper and lower case is the same file on Windows and macOS
            if (File.Exists(move.To) && !string.Equals(move.From, move.To, StringComparison.OrdinalIgnoreCase))
            {
                if (taken == null)
                    throw new RenameRefusedException(Loc.F("Rename.FileAlreadyThere", Path.GetFileName(move.To)));
                taken.Add(move);
                moves.Remove(move);
            }
        }

        return moves;

        void Add(string? path, Action<string> save)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return;
            // "Talk.en.srt" and "Talk.EN.srt" can be two files. When they are one after all, the second move of a rename by
            // ID fails and everything is put back; an ordinary rename takes them for one file on a Mac, as most disks there do.
            var existing = moves.FirstOrDefault(m => places.SameExactly(m.From, path) || (named == null && OperatingSystem.IsMacOS() && places.Same(m.From, path)));
            if (existing != null)
            {
                // The same file is recorded twice (e.g. a subtitle also found beside it): both records follow it
                var earlier = existing.Save;
                moves[moves.IndexOf(existing)] = existing with { Save = p => { earlier(p); save(p); } };
                return;
            }

            var name = Path.GetFileName(path);
            if (!name.StartsWith(oldStem, StringComparison.OrdinalIgnoreCase))
                return;
            if (shared.Any(s => named == null ? places.SameExactly(s, path) : places.Same(s, path)))
                return;
            // A file with a name of its own is named after the video only when the whole video name is in it
            if (SeparateFiles.Contains(video, path) && name.Length > oldStem.Length && char.IsLetterOrDigit(name[oldStem.Length]))
                return;
            var to = Path.Combine(Path.GetDirectoryName(path)!, newStem + name[oldStem.Length..]);
            moves.Add(new FileRename(path, to, save));
        }
    }

    /// <summary>Moves a file; a change of case only goes through a temporary name, which every system allows.</summary>
    private static void MoveFile(string from, string to)
    {
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            var temporary = Path.Combine(Path.GetDirectoryName(from)!, $".jo3ba-rename-{Guid.NewGuid():N}{Path.GetExtension(from)}");
            File.Move(from, temporary);
            try
            {
                File.Move(temporary, to);
            }
            catch
            {
                File.Move(temporary, from);
                throw;
            }

            return;
        }

        File.Move(from, to);
    }

    private void PutBack(List<(string From, string To)> done)
    {
        foreach (var (from, to) in Enumerable.Reverse(done))
        {
            try
            {
                MoveFile(to, from);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Could not put {To} back to {From}", to, from);
            }
        }
    }
}
