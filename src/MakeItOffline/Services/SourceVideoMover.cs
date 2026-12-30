using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What moving videos into a channel or playlist did.</summary>
/// <param name="Moved">Videos that are in it now and were not before.</param>
/// <param name="There">Videos that were in it already.</param>
/// <param name="Problems">One line for each video that stayed as it was, and why.</param>
public sealed record SourceMoveResult(int Moved, int There, IReadOnlyList<string> Problems);

/// <summary>
/// Moves videos into a channel or playlist by hand (Tartube: drag a video onto it). A video is in one channel at most:
/// it leaves the one it was in, and its files go to the new channel's folder. A playlist gets the video as well; its
/// files go to the playlist's folder only when the video is in no channel, which is where a download would put them.
/// A video whose files cannot move stays as it was. Checks do not take such a video for one that left the site's list.
/// </summary>
public sealed class SourceVideoMover
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly Func<string> _downloadFolder;
    private readonly Func<string?> _fallbackLibraryFolder;
    private readonly ILoggerService _logger;
    private readonly VideoFileMover _mover;

    /// <param name="contextFactory">The library.</param>
    /// <param name="downloadFolder">The app's download folder.</param>
    /// <param name="logger">The log.</param>
    /// <param name="fallbackLibraryFolder">Where a channel without a folder gets one when no other channel has any (Tartube's data folder).</param>
    public SourceVideoMover(IDbContextFactory<MakeItOfflineDbContext> contextFactory, Func<string> downloadFolder, ILoggerService logger,
        Func<string?>? fallbackLibraryFolder = null)
    {
        _contextFactory = contextFactory;
        _downloadFolder = downloadFolder;
        _logger = logger;
        _fallbackLibraryFolder = fallbackLibraryFolder ?? (() => null);
        _mover = new VideoFileMover(logger);
    }

    public async Task<SourceMoveResult> MoveToChannelAsync(IReadOnlyCollection<int> videoIds, int channelId, CancellationToken cancellationToken = default)
    {
        var appFolder = _downloadFolder();
        var saved = await new VideoRepository(_contextFactory).GetChannelFolderAsync(channelId, appFolder, _fallbackLibraryFolder()).ConfigureAwait(false);
        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var name = await context.Channels.Where(c => c.Id == channelId).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false)
                       ?? throw new InvalidOperationException(Loc.T("Library.SourceChanged"));
            saved ??= Path.Combine(appFolder, DownloadService.SanitizeFolderName(name));
        }

        return await MoveAsync(videoIds, $"channel {channelId}", (_, video) =>
        {
            if (video.ChannelId == channelId)
                return Task.FromResult<(bool, string?)>((false, null));
            video.ChannelId = channelId;
            // Its place in the old channel's list; a check compares only videos that have one with its list
            video.ListRank = null;
            if (video.IsMissing && video.MissingReason == MissingVideoDetector.RemovedFromListReason)
                (video.IsMissing, video.MissingReason, video.MissingDetectedAt) = (false, null, null);
            return Task.FromResult<(bool, string?)>((true, saved));
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SourceMoveResult> AddToPlaylistAsync(IReadOnlyCollection<int> videoIds, int playlistId, CancellationToken cancellationToken = default)
    {
        string? folder;
        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var playlist = await context.Playlists.AsNoTracking().FirstOrDefaultAsync(p => p.Id == playlistId, cancellationToken).ConfigureAwait(false)
                           ?? throw new InvalidOperationException(Loc.T("Library.SourceChanged"));
            folder = string.IsNullOrWhiteSpace(playlist.DownloadFolder) ? null : playlist.DownloadFolder;
        }

        return await MoveAsync(videoIds, $"playlist {playlistId}", async (context, video) =>
        {
            var links = context.PlaylistVideos.Where(p => p.PlaylistId == playlistId);
            if (await links.AnyAsync(p => p.VideoId == video.Id, cancellationToken).ConfigureAwait(false))
                return (false, null);
            var last = await links.MaxAsync(p => (int?)p.Position, cancellationToken).ConfigureAwait(false) ?? -1;
            context.PlaylistVideos.Add(new PlaylistVideo
            {
                PlaylistId = playlistId,
                Playlist = null!,
                VideoId = video.Id,
                Video = video,
                Position = last + 1,
                AddedAt = DateTime.UtcNow,
                AddedByHand = true
            });
            return (true, video.ChannelId == null ? folder : null);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <param name="change">Changes the video (not saved); gives whether it did, and the folder its files go to.</param>
    private async Task<SourceMoveResult> MoveAsync(IReadOnlyCollection<int> videoIds, string target,
        Func<MakeItOfflineDbContext, Video, Task<(bool Changed, string? Folder)>> change, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Moving {Count} videos to {Target}", videoIds.Count, target);
        int moved = 0, there = 0;
        var problems = new List<string>();
        foreach (var id in videoIds.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Closing the app or a scan must not come between the files and the library
            using var turn = await LibraryFileMoves.EnterAsync(cancellationToken).ConfigureAwait(false);
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var video = await context.Videos.Include(v => v.SubtitleFiles).FirstOrDefaultAsync(v => v.Id == id, cancellationToken).ConfigureAwait(false);
            if (video == null)
                continue;
            if (video.Status == DownloadStatus.Downloading)
            {
                problems.Add($"{video.Title}: {Loc.T("Library.MoveIsDownloading")}");
                continue;
            }

            var done = new List<(string From, string To)>();
            try
            {
                var (changed, folder) = await change(context, video).ConfigureAwait(false);
                if (!changed)
                {
                    there++;
                    continue;
                }

                if (folder != null && await MoveFilesAsync(context, video, folder, done, cancellationToken).ConfigureAwait(false) is { } problem)
                {
                    problems.Add($"{video.Title}: {problem}");
                    _logger.LogWarning("Did not move VideoId={VideoId} to {Target}: {Reason}", id, target, problem);
                    _mover.PutBack(done);
                    continue;
                }

                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                moved++;
            }
            catch (Exception ex)
            {
                // The library still has the old paths, also when the save failed or was cancelled
                _mover.PutBack(done);
                if (ex is not (IOException or UnauthorizedAccessException or DbUpdateException))
                    throw;
                problems.Add($"{video.Title}: {ex.Message}");
                _logger.LogError(ex, "Could not move VideoId={VideoId} to {Target}", id, target);
            }
        }

        _logger.LogInformation("Moved {Moved} videos to {Target}: There={There}, Problems={Problems}", moved, target, there, problems.Count);
        return new SourceMoveResult(moved, there, problems);
    }

    /// <summary>Null when the files are in the folder or there are none, otherwise why they did not move.</summary>
    private async Task<string?> MoveFilesAsync(MakeItOfflineDbContext context, Video video, string folder, List<(string From, string To)> done, CancellationToken cancellationToken)
    {
        if (!video.IsDownloaded || video.IsFileRemoved || LibraryVideoRemover.FullPath(video.FilePath, _downloadFolder()) is not { } file)
            return null;
        // On a drive that is not connected, or gone: linked to the new channel it would look like another channel's file
        if (!File.Exists(file))
            return Loc.F("Library.MoveFileNotFound", file);
        if (AppPaths.SamePath(Path.GetDirectoryName(file) ?? string.Empty, folder))
            return null;
        video.FilePath = file;
        var problem = _mover.MoveFiles(video, folder, done, await SeparateFiles.SharedAsync(context, video, cancellationToken).ConfigureAwait(false));
        if (problem == null)
            video.IsTemporary = false;
        return problem;
    }
}
