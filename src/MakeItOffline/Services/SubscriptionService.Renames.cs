using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The files a check found named after their video's ID ("youtube video #abc.mp4") get the real title as their name once
/// the check has finished. A channel can have hundreds of them on a slow disk: the check does not wait, nothing runs on
/// the window's thread, and the Queue shows each rename as an operation with its terminal.
/// </summary>
public partial class SubscriptionService
{
    /// <summary>What a check left to rename.</summary>
    private sealed record FileRenames(string Name, SubscriptionFileCheck Files, CancellationToken Stop);

    private readonly object _renamesGate = new();
    private List<FileRenames> _fileRenames = [];
    private Task _renamingFiles = Task.CompletedTask;

    // Why a video's files kept their name: told once, not again by every check
    private readonly ConcurrentDictionary<int, string> _keptNames = new();

    /// <summary>Where the renames after a check write what they do; tests replace it.</summary>
    internal Func<string, IOperationLog> RenameLogFactory { get; init; } = title => QueueOperationLog.Start(title, OperationType.Cleanup);

    /// <inheritdoc />
    public Task RunAfterChecksAsync() => Task.WhenAll(RenameFilesOfChecksAsync(), ReadCommentsOfChecksAsync());

    private void LeaveFilesToRename(string name, SubscriptionFileCheck files, CancellationToken cancellationToken)
    {
        if (files.NamedAfterId.Count == 0)
            return;
        lock (_renamesGate)
            _fileRenames.Add(new FileRenames(name, files, cancellationToken));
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
                        await RenameFilesAsync(check).ConfigureAwait(false);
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
            for (var i = 0; i < videos.Count && !check.Stop.IsCancellationRequested; i++)
            {
                var video = videos[i];
                NamedAfterIdResult? result;
                try
                {
                    // Not stopped halfway through a video
                    result = await _videoRepository.RenameFilesNamedAfterIdAsync(video, _settings, check.Files, CancellationToken.None).ConfigureAwait(false);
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

            if (check.Stop.IsCancellationRequested)
                log?.Line($"[{DateTime.Now:HH:mm:ss}] Stopped; the next check renames the rest");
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
}
