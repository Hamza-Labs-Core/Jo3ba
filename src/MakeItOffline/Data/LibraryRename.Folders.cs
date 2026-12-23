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

/// <summary>A download that runs or waits now, as the rename of a folder sees it.</summary>
/// <param name="Url">The address it downloads.</param>
/// <param name="FilePath">The file it writes, when known.</param>
/// <param name="SaveFolder">The folder it was told to save in, if any.</param>
public sealed record RunningDownload(string Url, string? FilePath, string? SaveFolder);

/// <summary>What runs now that could write in a channel's or playlist's folder while it is renamed.</summary>
/// <param name="CheckRunning">A check of subscriptions runs (it can add videos and thumbnails to the folder).</param>
/// <param name="Downloads">The downloads that run, wait or are paused.</param>
public sealed record RunningWork(bool CheckRunning, IReadOnlyList<RunningDownload> Downloads)
{
    public static RunningWork None { get; } = new(false, []);
}

/// <summary>Asks to rename the folder on disk too.</summary>
/// <param name="AppDownloadFolder">The app's download folder: a channel without a folder of its own uses a folder
/// named after it in here.</param>
/// <param name="Running">What runs now; the folder is not renamed while something could write in it.</param>
public sealed record FolderRenameRequest(string AppDownloadFolder, RunningWork Running);

/// <summary>What renaming a channel or playlist with its folder did.</summary>
/// <param name="Name">The name it shows now.</param>
/// <param name="Folder">Its folder on disk now.</param>
/// <param name="PathsUpdated">How many stored paths (files, thumbnails, subtitles, info files, folders) now name the new folder.</param>
public sealed record ContainerRenameResult(string Name, string Folder, int PathsUpdated);

/// <summary>
/// Renaming the folder on disk of a channel or playlist with its name, as Tartube does. The folder is renamed in one
/// step next to where it is (never copied), every path the library stores in it is changed to the new folder, and when
/// saving fails the folder gets its old name back. Nothing is renamed when a folder of the new name is there, or while
/// a check or a download of it could write in the folder.
/// </summary>
public sealed partial class LibraryRename
{
    /// <summary>
    /// Renames the channel (as <see cref="RenameChannelAsync(int, string?, CancellationToken)"/>) and its folder on
    /// disk to the name it shows. The channel then keeps the new folder as its download folder.
    /// </summary>
    /// <exception cref="RenameRefusedException">There is no folder, a folder of the new name is there, something runs
    /// in it, or it could not be renamed. Nothing was changed.</exception>
    public async Task<ContainerRenameResult> RenameChannelAsync(int channelId, string? newName, FolderRenameRequest folder,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var channel = await context.Channels.FirstOrDefaultAsync(c => c.Id == channelId, cancellationToken)
                      ?? throw new RenameRefusedException(Loc.T("Rename.ChannelGone"));

        var before = channel.DisplayName;
        channel.CustomName = CustomNameFor(newName, channel.Name);
        var from = ChannelFolderOnDisk(channel.DownloadFolder, channel.Name, folder.AppDownloadFolder)
                   ?? throw new RenameRefusedException(Loc.T("Rename.NoFolderToRename"));
        var urls = await context.Videos.AsNoTracking()
            .Where(v => v.ChannelId == channelId)
            .Select(v => v.Url)
            .ToListAsync(cancellationToken);

        var result = await RenameFolderAsync(context, from, channel.DisplayName, urls, folder,
            to => channel.DownloadFolder = to, cancellationToken);
        _logger.LogInformation(
            "Renamed channel with its folder: ChannelId={ChannelId}, From={From}, To={To}, Folder={OldFolder} -> {NewFolder}, PathsUpdated={Paths}",
            channelId, before, result.Name, from, result.Folder, result.PathsUpdated);
        return result;
    }

    /// <summary>
    /// Renames the playlist (as <see cref="RenamePlaylistAsync(int, string?, CancellationToken)"/>) and its own
    /// download folder to the name it shows. A playlist whose videos go in their channels' folders has none.
    /// </summary>
    /// <exception cref="RenameRefusedException">As for a channel.</exception>
    public async Task<ContainerRenameResult> RenamePlaylistAsync(int playlistId, string? newName, FolderRenameRequest folder,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var playlist = await context.Playlists.FirstOrDefaultAsync(p => p.Id == playlistId, cancellationToken)
                       ?? throw new RenameRefusedException(Loc.T("Rename.PlaylistGone"));

        var before = playlist.DisplayName;
        playlist.CustomName = CustomNameFor(newName, playlist.Name);
        var from = ExistingFolder(playlist.DownloadFolder)
                   ?? throw new RenameRefusedException(Loc.T("Rename.NoFolderToRename"));
        var urls = await context.PlaylistVideos.AsNoTracking()
            .Where(pv => pv.PlaylistId == playlistId)
            .Select(pv => pv.Video.Url)
            .ToListAsync(cancellationToken);

        var result = await RenameFolderAsync(context, from, playlist.DisplayName, urls, folder,
            to => playlist.DownloadFolder = to, cancellationToken);
        _logger.LogInformation(
            "Renamed playlist with its folder: PlaylistId={PlaylistId}, From={From}, To={To}, Folder={OldFolder} -> {NewFolder}, PathsUpdated={Paths}",
            playlistId, before, result.Name, from, result.Folder, result.PathsUpdated);
        return result;
    }

    /// <summary>
    /// The channel's folder on disk: its own download folder, else the folder named after it in the app's download
    /// folder (where its videos go by default). Null when neither is there.
    /// </summary>
    internal static string? ChannelFolderOnDisk(string? downloadFolder, string nameOnSite, string? appDownloadFolder)
    {
        if (!string.IsNullOrWhiteSpace(downloadFolder))
            return ExistingFolder(downloadFolder);
        if (string.IsNullOrWhiteSpace(appDownloadFolder))
            return null;
        return ExistingFolder(Path.Combine(appDownloadFolder, DownloadService.SanitizeFolderName(nameOnSite)));
    }

    private static string? ExistingFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return null;
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Trim()));
            return Directory.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>The folder next to <paramref name="from"/> that is named <paramref name="shownName"/>.</summary>
    internal static string TargetFolder(string from, string shownName)
    {
        var name = DownloadService.SanitizeFolderName(shownName).Trim().TrimEnd('.');
        if (FileNameProblem(name) is { } problem)
            throw new RenameRefusedException(problem);
        var parent = Path.GetDirectoryName(from);
        if (string.IsNullOrEmpty(parent))
            throw new RenameRefusedException(Loc.T("Rename.FolderIsADrive"));
        return Path.Combine(parent, name);
    }

    private async Task<ContainerRenameResult> RenameFolderAsync(MakeItOfflineDbContext context, string from, string shownName,
        IReadOnlyCollection<string> videoUrls, FolderRenameRequest request, Action<string> keepFolder,
        CancellationToken cancellationToken)
    {
        var to = TargetFolder(from, shownName);
        RefuseWhenItHoldsTheLibrary(from, request.AppDownloadFolder);
        RefuseWhenBusy(from, videoUrls, request.Running);

        if (string.Equals(from, to, StringComparison.Ordinal))
        {
            keepFolder(from);
            await context.SaveChangesAsync(cancellationToken);
            return new ContainerRenameResult(shownName, from, 0);
        }

        // A name that only differs in upper and lower case is the same folder on Windows and macOS
        var caseOnly = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (Directory.Exists(to) || File.Exists(to)))
            throw new RenameRefusedException(Loc.F("Rename.FolderAlreadyThere", Path.GetFileName(to)));

        var updated = await MovePathsAsync(context, from, to, cancellationToken);
        keepFolder(to);

        try
        {
            MoveFolder(from, to);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not rename folder {From} to {To}; nothing was changed", from, to);
            throw new RenameRefusedException(Loc.F("Rename.FolderCouldNotBeRenamed", ex.Message));
        }

        _logger.LogInformation("Renamed folder {From} to {To}", from, to);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the new folder {To}; putting {From} back", to, from);
            try
            {
                MoveFolder(to, from);
            }
            catch (Exception back) when (back is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(back, "Could not put folder {To} back to {From}", to, from);
            }

            throw;
        }

        return new ContainerRenameResult(shownName, to, updated);
    }

    /// <summary>Never a folder that holds the app's download folder (the whole library would move).</summary>
    private static void RefuseWhenItHoldsTheLibrary(string folder, string? appDownloadFolder)
    {
        if (string.IsNullOrWhiteSpace(appDownloadFolder))
            return;
        var library = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDownloadFolder));
        if (AppPaths.SameStoredPath(library, folder) || MovedPath(library, folder, folder) != null)
            throw new RenameRefusedException(Loc.T("Rename.FolderHoldsTheLibrary"));
    }

    /// <summary>
    /// Refuses while a check runs (it can add videos and thumbnails to the folder), or while a download of one of its
    /// videos, or into the folder, runs, waits or is paused (it would write in the old folder).
    /// </summary>
    internal static void RefuseWhenBusy(string folder, IReadOnlyCollection<string> videoUrls, RunningWork running)
    {
        if (running.CheckRunning)
            throw new RenameRefusedException(Loc.T("Rename.FolderBusyCheck"));
        var urls = new HashSet<string>(videoUrls, StringComparer.Ordinal);
        if (running.Downloads.Any(d => urls.Contains(d.Url)
                                       || MovedPath(d.FilePath, folder, folder) != null
                                       || MovedPath(d.SaveFolder, folder, folder) != null))
            throw new RenameRefusedException(Loc.T("Rename.FolderBusyDownload"));
    }

    /// <summary>
    /// Changes every stored path in <paramref name="from"/> to the same place in <paramref name="to"/>: the videos'
    /// files, thumbnails, info files, unfinished downloads and archive copies, subtitles, the download folders of
    /// channels and playlists, channel pictures, queued downloads, translations and old copies of re-downloads. Returns how many were changed.
    /// Nothing is saved here.
    /// </summary>
    private static async Task<int> MovePathsAsync(MakeItOfflineDbContext context, string from, string to,
        CancellationToken cancellationToken)
    {
        // SQL only narrows the rows to those naming the folder; the paths are compared in memory (AppPaths rules)
        var like = AppPaths.FileNameLikePattern(Path.GetFileName(from)) + "%";
        var esc = AppPaths.LikeEscape;
        var count = 0;

        var videos = await context.Videos
            .Where(v => EF.Functions.Like(v.FilePath!, like, esc) || EF.Functions.Like(v.PartialFilePath!, like, esc)
                        || EF.Functions.Like(v.UnlinkedFilePath!, like, esc)
                        || EF.Functions.Like(v.ThumbnailFilePath!, like, esc) || EF.Functions.Like(v.InfoJsonPath!, like, esc)
                        || EF.Functions.Like(v.ArchivePath!, like, esc) || EF.Functions.Like(v.SeparateFiles!, like, esc))
            .ToListAsync(cancellationToken);
        foreach (var video in videos)
        {
            video.FilePath = Move(video.FilePath);
            video.UnlinkedFilePath = Move(video.UnlinkedFilePath);
            video.PartialFilePath = Move(video.PartialFilePath);
            video.ThumbnailFilePath = Move(video.ThumbnailFilePath);
            video.InfoJsonPath = Move(video.InfoJsonPath);
            video.ArchivePath = Move(video.ArchivePath);
            if (video.SeparateFiles != null)
                video.SeparateFiles = SeparateFiles.Map(video.SeparateFiles, Move);
        }

        foreach (var subtitle in await context.SubtitleFiles
                     .Where(s => EF.Functions.Like(s.FilePath, like, esc)).ToListAsync(cancellationToken))
            subtitle.FilePath = Move(subtitle.FilePath)!;

        foreach (var channel in await context.Channels.ToListAsync(cancellationToken))
        {
            channel.DownloadFolder = Move(channel.DownloadFolder);
            channel.ThumbnailFilePath = Move(channel.ThumbnailFilePath);
            channel.BannerFilePath = Move(channel.BannerFilePath);
        }

        foreach (var playlist in await context.Playlists.ToListAsync(cancellationToken))
            playlist.DownloadFolder = Move(playlist.DownloadFolder);

        foreach (var item in await context.DownloadQueue
                     .Where(q => EF.Functions.Like(q.SaveFolder!, like, esc) || EF.Functions.Like(q.OutputFilePath!, like, esc))
                     .ToListAsync(cancellationToken))
        {
            item.SaveFolder = Move(item.SaveFolder);
            item.OutputFilePath = Move(item.OutputFilePath);
        }

        foreach (var translation in await context.TranslationHistories
                     .Where(t => EF.Functions.Like(t.ResultFilePath!, like, esc)).ToListAsync(cancellationToken))
            translation.ResultFilePath = Move(translation.ResultFilePath);

        // An old copy that waits to be put back or deleted
        foreach (var copy in await context.RedownloadCopies.ToListAsync(cancellationToken))
        {
            copy.FilePath = Move(copy.FilePath);
            copy.SetAside = copy.SetAside.Select(f => new SetAsideFile(Move(f.From)!, Move(f.Aside)!, Move(f.BackAt))).ToList();
            copy.UnsavedFiles = SeparateFiles.Map(copy.UnsavedFiles, Move);
        }

        return count;

        string? Move(string? stored)
        {
            if (MovedPath(stored, from, to) is not { } moved)
                return stored;
            count++;
            return moved;
        }
    }

    /// <summary>
    /// <paramref name="stored"/> moved from <paramref name="from"/> to <paramref name="to"/>, or null when it is not in
    /// that folder. On Windows the case and the kind of slash do not matter (as in <see cref="AppPaths.SameStoredPath(string?, string?)"/>);
    /// what follows the folder is kept as it was stored.
    /// </summary>
    internal static string? MovedPath(string? stored, string from, string to) =>
        MovedPath(stored, from, to, OperatingSystem.IsWindows());

    internal static string? MovedPath(string? stored, string from, string to, bool windows)
    {
        if (string.IsNullOrEmpty(stored) || string.IsNullOrEmpty(from))
            return null;
        var folder = windows ? from.Replace('/', '\\').TrimEnd('\\') : from.TrimEnd('/');
        var path = windows ? stored.Replace('/', '\\') : stored;
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var separator = windows ? '\\' : '/';
        if (folder.Length == 0 || !path.StartsWith(folder, comparison))
            return null;
        if (path.Length == folder.Length)
            return to;
        if (path[folder.Length] != separator)
            return null;
        var target = windows ? to.TrimEnd('\\', '/') : to.TrimEnd('/');
        return target + stored[folder.Length..];
    }

    /// <summary>Renames a folder in one step; a change of case only goes through a temporary name.</summary>
    private static void MoveFolder(string from, string to)
    {
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            var temporary = Path.Combine(Path.GetDirectoryName(from)!, $".jo3ba-rename-{Guid.NewGuid():N}");
            Directory.Move(from, temporary);
            try
            {
                Directory.Move(temporary, to);
            }
            catch
            {
                Directory.Move(temporary, from);
                throw;
            }

            return;
        }

        Directory.Move(from, to);
    }
}
