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
    public async Task<string?> RenameVideoFilesAsync(int videoId, string newStem, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var video = await context.Videos
                        .Include(v => v.SubtitleFiles)
                        .FirstOrDefaultAsync(v => v.Id == videoId, cancellationToken)
                    ?? throw new RenameRefusedException(Loc.T("Rename.VideoGone"));

        var moves = PlanFileRenames(video, newStem, await SeparateFiles.SharedAsync(context, video, cancellationToken));
        var done = await MoveAndSaveAsync(context, moves, videoId, newStem, cancellationToken);
        _logger.LogInformation("Renamed the files of VideoId={VideoId} to {Name}: FilesRenamed={Files}", videoId, newStem, done);
        return video.FilePath;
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
        var taken = new List<string>();
        var moves = PlanFileRenames(video, newStem, [oldFile, newFile, .. shared], taken);
        video.FilePath = newFile;

        var done = await MoveAndSaveAsync(context, moves, videoId, newStem, cancellationToken);
        _logger.LogInformation("Renamed the files that go with VideoId={VideoId} to {Name}: FilesRenamed={Files}, Taken={Taken}",
            videoId, newStem, done, taken.Count);
        return (video, taken);
    }

    /// <summary>Moves the files, records their new paths, and saves; on any failure puts every file back.</summary>
    private async Task<int> MoveAndSaveAsync(MakeItOfflineDbContext context, List<FileRename> moves, int videoId, string name,
        CancellationToken cancellationToken)
    {
        var done = new List<(string From, string To)>();
        try
        {
            foreach (var move in moves)
            {
                MoveFile(move.From, move.To);
                done.Add((move.From, move.To));
                move.Save(move.To);
                _logger.LogInformation("Renamed file {From} to {To}", move.From, move.To);
            }

            await context.SaveChangesAsync(cancellationToken);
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
    private static List<FileRename> PlanFileRenames(Video video, string title, IReadOnlyList<string> shared, List<string>? taken = null)
    {
        if (string.IsNullOrEmpty(video.FilePath) || !File.Exists(video.FilePath))
            throw new RenameRefusedException(Loc.T("Rename.NoFileToRename"));

        var newStem = title;
        if (FileNameProblem(newStem) is { } problem)
            throw new RenameRefusedException(problem);

        var oldStem = Path.GetFileNameWithoutExtension(video.FilePath);
        var moves = new List<FileRename>();
        if (string.Equals(oldStem, newStem, StringComparison.Ordinal))
            return moves;

        Add(video.FilePath, path => video.FilePath = path);
        Add(video.ThumbnailFilePath, path => video.ThumbnailFilePath = path);
        Add(video.InfoJsonPath, path => video.InfoJsonPath = path);
        Add(video.PartialFilePath, path => video.PartialFilePath = path);
        foreach (var subtitle in video.SubtitleFiles)
            Add(subtitle.FilePath, path => subtitle.FilePath = path);
        foreach (var companion in MisplacedVideoMover.CompanionFiles(video))
            Add(companion, path => SeparateFiles.Follow(video, [(companion, path)]));

        foreach (var move in moves.ToList())
        {
            if (Path.GetFileName(move.To).Length > 255)
                throw new RenameRefusedException(Loc.T("Rename.NewFileNameTooLong"));
            // A name that only differs in upper and lower case is the same file on Windows and macOS
            if (File.Exists(move.To) && !string.Equals(move.From, move.To, StringComparison.OrdinalIgnoreCase))
            {
                if (taken == null)
                    throw new RenameRefusedException(Loc.F("Rename.FileAlreadyThere", Path.GetFileName(move.To)));
                taken.Add(move.From);
                moves.Remove(move);
            }
        }

        return moves;

        void Add(string? path, Action<string> save)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return;
            var existing = moves.FirstOrDefault(m => string.Equals(m.From, path, StringComparison.OrdinalIgnoreCase));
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
            if (shared.Any(s => AppPaths.SameStoredPath(s, path)))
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
