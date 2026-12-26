using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The files a check found named after their video's ID ("youtube video #abc.mp4") get the real title as their name once
/// the check has finished. A channel can have hundreds of them on a slow disk: the check does not wait, nothing runs on
/// the window's thread, and the Queue shows each rename as an operation with its terminal. Then the pieces of downloads left
/// beside the finished videos are deleted (<see cref="SplitDownloadRepairService.DeleteLeftoversAsync"/>).
/// </summary>
public partial class SubscriptionService
{
    /// <summary>What a check left to do with the files of a channel or playlist.</summary>
    private sealed record FileRenames(string Name, SubscriptionFileCheck Files, int? ChannelId, int? PlaylistId);

    /// <summary>Deletes the pieces left beside finished videos; null leaves them.</summary>
    internal SplitDownloadRepairService? Leftovers { get; set; }

    // Why a piece was kept: told once, like the names
    private readonly ConcurrentDictionary<string, string> _keptPieces = new();

    private readonly object _renamesGate = new();
    private List<FileRenames> _fileRenames = [];
    private Task _renamingFiles = Task.CompletedTask;

    // Why a video's files kept their name: told once, not again by every check
    private readonly ConcurrentDictionary<int, string> _keptNames = new();

    /// <summary>Where the renames after a check write what they do; tests replace it.</summary>
    internal Func<string, IOperationLog> RenameLogFactory { get; init; } = title => QueueOperationLog.Start(title, OperationType.Cleanup);

    /// <inheritdoc />
    public Task RunAfterChecksAsync() => Task.WhenAll(RenameFilesOfChecksAsync(), ReadCommentsOfChecksAsync());

    private void LeaveFiles(string name, SubscriptionFileCheck files, int? channelId, int? playlistId)
    {
        if (files.NamedAfterId.Count == 0 && Leftovers == null)
            return;
        lock (_renamesGate)
            _fileRenames.Add(new FileRenames(name, files, channelId, playlistId));
    }

    private Task RenameFilesOfChecksAsync()
    {
        lock (_renamesGate)
        {
            if (_fileRenames.Count == 0)
                return Task.CompletedTask;
            var (renames, previous) = (_fileRenames, _renamingFiles);
            _fileRenames = [];
            // Taken before the check gives up its own, so the videos stay those of the open database
            var activity = new LibraryActivity();
            return _renamingFiles = Task.Run(async () =>
            {
                using (activity)
                {
                    await previous.ConfigureAwait(false);
                    foreach (var check in renames)
                    {
                        if (check.Files.NamedAfterId.Count > 0)
                            await RenameFilesAsync(check).ConfigureAwait(false);
                        await DeleteLeftoversAsync(check).ConfigureAwait(false);
                    }
                }
            });
        }
    }

    /// <summary>Renames the files of one check, one video at a time. Never fails.</summary>
    private async Task RenameFilesAsync(FileRenames check)
    {
        var videos = check.Files.NamedAfterId.DistinctBy(video => video.Id).ToList();
        IOperationLog? log = null;
        var renamed = 0;
        var kept = 0;
        try
        {
            void Log(string line) => (log ??= RenameLogFactory(Loc.F("Subscriptions.RenameFilesOf", check.Name))).Line(line);
            // Files that kept their name before are tried again, but shown only when that changes
            if (videos.Any(video => !_keptNames.ContainsKey(video.Id)))
                Log($"[{DateTime.Now:HH:mm:ss}] {check.Name}: {videos.Count} videos have files named after their ID");
            for (var i = 0; i < videos.Count; i++)
            {
                var video = videos[i];
                NamedAfterIdResult? result;
                try
                {
                    using var turn = await LibraryFileMoves.InBackgroundAsync().ConfigureAwait(false);
                    // The check has finished, so its time limit is not theirs
                    result = await _videoRepository.RenameFilesNamedAfterIdAsync(video, _settings, check.Files).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "The files of VideoId={VideoId} keep their name", video.Id);
                    result = new NamedAfterIdResult(false, video.FilePath ?? string.Empty, video.Title, Problem: ex.Message);
                }

                log?.Progress(i + 1, videos.Count);
                if (result == null)
                    continue;
                if (result.Renamed)
                {
                    renamed++;
                    _keptNames.TryRemove(video.Id, out _);
                    Log($"  Renamed: {result.OldName} → {result.NewName} ({result.Files} files)");
                    foreach (var file in result.Kept ?? [])
                        Log($"    Kept its name, another file already has the new one: {file}");
                    continue;
                }

                kept++;
                var problem = result.Problem ?? string.Empty;
                if (_keptNames.TryGetValue(video.Id, out var before) && before == problem)
                    continue;
                _keptNames[video.Id] = problem;
                Log($"  Not renamed: {result.OldName} → {result.NewName}: {problem}");
            }

            _logger.LogInformation("Files of a check renamed: Source={Name}, Videos={Count}, Renamed={Renamed}, Kept={Kept}",
                check.Name, videos.Count, renamed, kept);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not rename the files of a check: Source={Name}", check.Name);
        }

        log?.Finish(true, Loc.F("Subscriptions.RenamedAndKept", renamed, kept));
        if (renamed > 0)
            DetailsLoaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Deletes the pieces left beside the finished videos of what was checked. Never fails.</summary>
    private async Task DeleteLeftoversAsync(FileRenames check)
    {
        if (Leftovers == null)
            return;
        IOperationLog? log = null;
        var deleted = 0;
        var kept = 0;
        long bytes = 0;
        var success = true;
        try
        {
            void Log(string line) => (log ??= RenameLogFactory(Loc.F("Subscriptions.DeleteLeftoversOf", check.Name))).Line(line);
            await Leftovers.DeleteLeftoversAsync(check.ChannelId, check.PlaylistId, piece =>
            {
                var name = Path.GetFileName(piece.Path);
                if (piece.Problem == null)
                {
                    deleted++;
                    bytes += piece.SizeBytes;
                    _keptPieces.TryRemove(piece.Path, out _);
                    Log($"  Deleted: {name} ({DiskSpace.Format(piece.SizeBytes)}); the finished video is {Path.GetFileName(piece.FinishedPath)}");
                    return;
                }

                kept++;
                if (_keptPieces.TryGetValue(piece.Path, out var before) && before == piece.Problem)
                    return;
                _keptPieces[piece.Path] = piece.Problem;
                Log($"  Kept: {name}: {Loc.Shown(piece.Problem)}");
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            success = false;
            _logger.LogError(ex, "Could not look for leftover pieces: Source={Name}", check.Name);
            log?.Line(ex.Message);
        }

        log?.Finish(success, Loc.F("Subscriptions.LeftoversDeletedAndKept", deleted, DiskSpace.Format(bytes), kept));
    }
}
