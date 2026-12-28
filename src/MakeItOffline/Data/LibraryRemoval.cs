using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data;

/// <summary>The source, videos and files covered by a single confirmation.</summary>
internal sealed record SourceRemovalPlan(bool IsChannel, int Id, string? Folder, List<int> VideoIds,
    VideoFilesPlan Summary, Dictionary<string, long> Paths);

/// <summary>What removing a channel or playlist together with its files did.</summary>
/// <param name="Removed">
/// Whether the channel or playlist left the library. It stays, with the videos whose files could not be deleted,
/// when a file could not be deleted, so removing it again later can finish the job.
/// </param>
/// <param name="Files">What happened to its videos and their files.</param>
/// <param name="FolderDeleted">Whether its download folder was deleted because nothing was left in it.</param>
public sealed record ContainerRemovalResult(bool Removed, VideoRemovalResult Files, bool FolderDeleted)
{
    public static readonly ContainerRemovalResult NotFound =
        new(false, new VideoRemovalResult(Array.Empty<int>(), 0, 0, 0, Array.Empty<string>()), false);
}

/// <summary>
/// Removes a channel or playlist from the library: its entry and its video entries. Files on disk stay, unless
/// asked to delete them too (Tartube's "delete the files" choice): then the files of every video that leaves the
/// library go to the Recycle Bin or Trash (<see cref="LibraryVideoRemover"/>), and its download folder is deleted
/// once nothing is left in it. Files that are not the files of its videos are never deleted.
/// </summary>
public sealed class LibraryRemoval
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;
    private readonly Func<IReadOnlyCollection<string>, Task>? _leaveQueue;

    /// <param name="leaveQueue">Takes the videos' downloads off the queue before the videos are removed.</param>
    public LibraryRemoval(IDbContextFactory<MakeItOfflineDbContext> contextFactory, ILoggerService logger,
        Func<IReadOnlyCollection<string>, Task>? leaveQueue = null)
    {
        _leaveQueue = leaveQueue;
        _contextFactory = contextFactory;
        _logger = logger;
    }

    /// <summary>
    /// Removes the channel and its video entries. Videos that are in a playlist too stay with it, without the channel.
    /// Returns how many video entries went.
    /// </summary>
    public async Task<int> RemoveChannelAsync(int channelId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        await RemovedVideoDownloads.LeaveQueueAsync(_contextFactory,
            await ExclusiveVideos(context, isChannel: true, channelId).ToListAsync(cancellationToken),
            _leaveQueue, cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var name = await context.Channels.Where(c => c.Id == channelId).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken);
        if (name == null)
            return 0;

        var onlyHere = ExclusiveVideos(context, isChannel: true, channelId);
        var videos = await context.Videos.Where(v => onlyHere.Contains(v.Id)).ExecuteDeleteAsync(cancellationToken);
        var kept = await context.Videos.Where(v => v.ChannelId == channelId).ExecuteUpdateAsync(
            setters => setters.SetProperty(v => v.ChannelId, (int?)null), cancellationToken);
        await context.ChannelPlaylists.Where(cp => cp.ChannelId == channelId).ExecuteDeleteAsync(cancellationToken);
        await context.Playlists.Where(p => p.ChannelId == channelId).ExecuteUpdateAsync(
            setters => setters.SetProperty(p => p.ChannelId, (int?)null), cancellationToken);
        await context.Channels.Where(c => c.Id == channelId).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _logger.LogInformation("Removed channel from library: ChannelId={ChannelId}, Name={Name}, VideoEntries={Videos} (files kept), KeptInPlaylists={Kept}",
            channelId, name, videos, kept);
        return videos;
    }

    /// <summary>
    /// Removes the playlist and the video entries that belonged only to it; videos of a channel stay with
    /// their channel. Returns how many video entries went.
    /// </summary>
    public async Task<int> RemovePlaylistAsync(int playlistId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        await RemovedVideoDownloads.LeaveQueueAsync(_contextFactory,
            await OnlyInPlaylist(context, playlistId).ToListAsync(cancellationToken), _leaveQueue, cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var name = await context.Playlists.Where(p => p.Id == playlistId).Select(p => p.Name).FirstOrDefaultAsync(cancellationToken);
        if (name == null)
            return 0;

        var onlyHere = await OnlyInPlaylist(context, playlistId).ToListAsync(cancellationToken);
        await context.PlaylistVideos.Where(pv => pv.PlaylistId == playlistId).ExecuteDeleteAsync(cancellationToken);
        await context.ChannelPlaylists.Where(cp => cp.PlaylistId == playlistId).ExecuteDeleteAsync(cancellationToken);
        var videos = await context.Videos.Where(v => onlyHere.Contains(v.Id)).ExecuteDeleteAsync(cancellationToken);
        await context.Playlists.Where(p => p.Id == playlistId).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _logger.LogInformation("Removed playlist from library: PlaylistId={PlaylistId}, Name={Name}, VideoEntries={Videos} (files kept)",
            playlistId, name, videos);
        return videos;
    }

    // Both the preview and the final check use the same ownership rules.
    private static IQueryable<int> ExclusiveVideos(MakeItOfflineDbContext context, bool isChannel, int id) =>
        isChannel
            ? context.Videos.Where(v => v.ChannelId == id && !context.PlaylistVideos.Any(pv => pv.VideoId == v.Id))
                .Select(v => v.Id)
            : OnlyInPlaylist(context, id);

    internal async Task<SourceRemovalPlan?> PlanSourceAsync(bool isChannel, int id, LibraryVideoRemover remover,
        CancellationToken cancellationToken = default, string? downloadFolder = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var source = isChannel
            ? await context.Channels.Where(c => c.Id == id).Select(c => new { c.Name, c.DownloadFolder }).SingleOrDefaultAsync(cancellationToken)
            : await context.Playlists.Where(p => p.Id == id).Select(p => new { p.Name, p.DownloadFolder }).SingleOrDefaultAsync(cancellationToken);
        if (source == null)
            return null;

        var ids = await ExclusiveVideos(context, isChannel, id).ToListAsync(cancellationToken);
        var (summary, paths) = await remover.PreviewAsync(ids, cancellationToken);
        var folder = isChannel && string.IsNullOrWhiteSpace(source.DownloadFolder)
            ? LibraryRename.ChannelFolderOnDisk(null, source.Name, downloadFolder)
            : source.DownloadFolder;
        return new SourceRemovalPlan(isChannel, id, folder, ids, summary, paths);
    }

    internal async Task<ContainerRemovalResult> RemoveSourceAsync(SourceRemovalPlan plan, LibraryVideoRemover remover,
        string? downloadFolder, IProgress<BatchOperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var id = plan.Id;
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var exclusive = ExclusiveVideos(context, plan.IsChannel, id);
        var ids = await exclusive.ToListAsync(cancellationToken);
        if (!plan.VideoIds.ToHashSet().SetEquals(ids))
            return ContainerRemovalResult.NotFound;

        _logger.LogInformation("Removing source with files: IsChannel={IsChannel}, Id={Id}, Videos={Count}", plan.IsChannel, id, ids.Count);
        var files = await remover.RemoveAsync(ids, true, progress, cancellationToken, plan.Paths);
        if (files.Problems.Count != 0)
            return new ContainerRemovalResult(false, files, false);

        // New downloads can arrive during a long removal. Never cascade-delete an unconfirmed row.
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (await exclusive.AnyAsync(cancellationToken))
            return new ContainerRemovalResult(false, files, false);

        int removed;
        if (plan.IsChannel)
        {
            await context.Videos.Where(v => v.ChannelId == id).ExecuteUpdateAsync(
                setters => setters.SetProperty(v => v.ChannelId, (int?)null), cancellationToken);
            await context.ChannelPlaylists.Where(cp => cp.ChannelId == id).ExecuteDeleteAsync(cancellationToken);
            await context.Playlists.Where(p => p.ChannelId == id).ExecuteUpdateAsync(
                setters => setters.SetProperty(p => p.ChannelId, (int?)null), cancellationToken);
            removed = await context.Channels.Where(c => c.Id == id).ExecuteDeleteAsync(cancellationToken);
        }
        else
        {
            await context.PlaylistVideos.Where(pv => pv.PlaylistId == id).ExecuteDeleteAsync(cancellationToken);
            await context.ChannelPlaylists.Where(cp => cp.PlaylistId == id).ExecuteDeleteAsync(cancellationToken);
            removed = await context.Playlists.Where(p => p.Id == id).ExecuteDeleteAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        if (removed == 0 || string.IsNullOrWhiteSpace(plan.Folder) || string.IsNullOrWhiteSpace(downloadFolder))
            return new ContainerRemovalResult(removed != 0, files, false);

        // Several subscriptions can intentionally use the same download directory.
        var channels = await context.Channels.Select(c => new { c.Name, c.DownloadFolder }).ToListAsync(cancellationToken);
        var playlists = await context.Playlists.Select(p => p.DownloadFolder).ToListAsync(cancellationToken);
        var otherFolders = channels.Select(c => string.IsNullOrWhiteSpace(c.DownloadFolder)
            ? Path.Combine(downloadFolder, DownloadService.SanitizeFolderName(c.Name)) : c.DownloadFolder).Concat(playlists);
        return new ContainerRemovalResult(true, files, DeleteFolderIfEmpty(plan.Folder, downloadFolder, otherFolders));
    }

    /// <summary>The videos that leave the library with the playlist: not of a channel and in no other playlist.</summary>
    private static IQueryable<int> OnlyInPlaylist(MakeItOfflineDbContext context, int playlistId) =>
        context.PlaylistVideos
            .Where(pv => pv.PlaylistId == playlistId && pv.Video.ChannelId == null &&
                         !context.PlaylistVideos.Any(other => other.VideoId == pv.VideoId && other.PlaylistId != playlistId))
            .Select(pv => pv.VideoId);

    /// <summary>
    /// Deletes the folder when no file is left in it or below it. Never the download folder, a folder that holds
    /// it, or the root of a drive.
    /// </summary>
    private bool DeleteFolderIfEmpty(string folder, string downloadFolder, IEnumerable<string?> otherFolders)
    {
        if (!Path.IsPathFullyQualified(folder))
            return false;
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (!Directory.Exists(full) || Path.GetPathRoot(full) is { } root &&
                string.Equals(Path.TrimEndingDirectorySeparator(root), full, StringComparison.OrdinalIgnoreCase))
                return false;
            var download = Path.TrimEndingDirectorySeparator(Path.GetFullPath(downloadFolder));
            var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (otherFolders.Any(path => !string.IsNullOrWhiteSpace(path) &&
                string.Equals(full, Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), comparison)))
                return false;
            if (string.Equals(full, download, comparison) || download.StartsWith(full + Path.DirectorySeparatorChar, comparison) ||
                File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint) || Directory.EnumerateFileSystemEntries(full).Any())
                return false;

            Directory.Delete(full, recursive: false);
            _logger.LogInformation("Deleted the empty folder {Folder}", full);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _logger.LogWarning("Could not delete the folder {Folder}: {Message}", folder, ex.Message);
            return false;
        }
    }
}
