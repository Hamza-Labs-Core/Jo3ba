using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A library entry's repair fields as the scan saw them. The repair writes only while they are unchanged.</summary>
public sealed record FailedEntryStamp(string? FilePath, string? PartialFilePath, string? ErrorMessage, DateTime? DownloadedAt);

/// <summary>A Failed entry whose file was checked and is complete.</summary>
public sealed record FailedRepairCandidate(
    int VideoId,
    string Title,
    string Url,
    string FilePath,
    long SizeBytes,
    DateTime LastWriteUtc,
    string Reason,
    FailedEntryStamp Stamp);

/// <summary>A Failed entry that stays failed, and why.</summary>
public sealed record FailedRepairSkip(int VideoId, string Title, string Reason);

/// <summary>What a scan found. Nothing is written by a scan.</summary>
public sealed record FailedRepairScan(
    IReadOnlyList<FailedRepairCandidate> Ready,
    IReadOnlyList<FailedRepairSkip> Skipped,
    int Checked,
    bool Cancelled);

/// <summary>What a repair wrote.</summary>
public sealed record FailedRepairResult(IReadOnlyList<FailedRepairCandidate> Repaired, IReadOnlyList<FailedRepairSkip> Skipped);

/// <summary>
/// Finds library entries marked Failed whose file is in fact complete, and marks them downloaded after the user
/// confirms the preview.
/// </summary>
/// <remarks>
/// A file counts only with positive evidence that it is this video's (its info file or its tags carry the video's ID)
/// and a full check of its streams (<see cref="CompletedDownloadVerifier"/>). Files are looked for only where the entry
/// itself points (its file path, its part file's final name, and the same name with another container); folders are
/// never searched for a similar title. The scan writes nothing. The repair writes only Status, FilePath, FileSizeBytes,
/// DownloadedAt and ErrorMessage, only while the entry is still Failed and unchanged since the scan, only while its
/// file is unchanged, and never for a video that is in the download queue. Nothing is deleted.
/// </remarks>
public sealed class FailedDownloadRepairService
{
    private static readonly string[] MergedExtensions = [".mp4", ".mkv", ".webm", ".m4a", ".mp3", ".opus"];

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "m4a", "mp3", "opus", "ogg", "aac", "flac", "wav", "mka", "weba"
    };

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly Func<CompletedDownloadVerifier> _createVerifier;
    private readonly Func<string, bool> _isInQueue;
    private readonly ILoggerService _logger;

    /// <param name="contextFactory">The library database.</param>
    /// <param name="createVerifier">A fresh verifier for each scan or repair, so dead drives and folder listings are remembered only for it.</param>
    /// <param name="isInQueue">True when a video's address is queued, downloading or paused.</param>
    /// <param name="logger">The log.</param>
    public FailedDownloadRepairService(
        IDbContextFactory<MakeItOfflineDbContext> contextFactory,
        Func<CompletedDownloadVerifier> createVerifier,
        Func<string, bool> isInQueue,
        ILoggerService logger)
    {
        _contextFactory = contextFactory;
        _createVerifier = createVerifier;
        _isInQueue = isInQueue;
        _logger = logger;
    }

    /// <summary>Checks every Failed entry. Writes nothing. A cancelled scan returns what it found so far.</summary>
    public async Task<FailedRepairScan> ScanAsync(IProgress<string>? progress, CancellationToken ct)
    {
        _logger.LogInformation("Failed download scan started");
        List<Video> failed;
        HashSet<string> ownedFiles;
        await using (var context = await _contextFactory.CreateDbContextAsync(ct))
        {
            failed = await context.Videos.AsNoTracking()
                .Where(v => v.Status == DownloadStatus.Failed)
                .OrderBy(v => v.Id)
                .ToListAsync(ct);
            // A file another entry already holds is never given to a Failed one
            ownedFiles = (await context.Videos.AsNoTracking()
                    .Where(v => v.Status != DownloadStatus.Failed && v.FilePath != null)
                    .Select(v => v.FilePath!)
                    .ToListAsync(ct))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        var verifier = _createVerifier();
        var ready = new List<FailedRepairCandidate>();
        var skipped = new List<FailedRepairSkip>();
        var checkedCount = 0;
        var cancelled = false;
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var video in failed)
        {
            if (ct.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            checkedCount++;
            progress?.Report($"Checking {checkedCount} of {failed.Count}: {video.Title}");
            try
            {
                var outcome = await CheckAsync(video, verifier, ownedFiles, claimed, ct);
                if (outcome.Candidate != null)
                {
                    ready.Add(outcome.Candidate);
                    claimed.Add(outcome.Candidate.FilePath);
                }
                else
                {
                    skipped.Add(new FailedRepairSkip(video.Id, video.Title, outcome.Reason));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }
        }

        _logger.LogInformation("Failed download scan ended: Checked={Checked}, Ready={Ready}, Skipped={Skipped}, Cancelled={Cancelled}",
            checkedCount, ready.Count, skipped.Count, cancelled);
        return new FailedRepairScan(ready, skipped, checkedCount, cancelled);
    }

    /// <summary>
    /// Marks the confirmed entries downloaded. Each one is written only if it is still Failed and unchanged since the
    /// scan, its file has the same size and time, and its video is not in the download queue.
    /// </summary>
    public async Task<FailedRepairResult> RepairAsync(IReadOnlyList<FailedRepairCandidate> confirmed, CancellationToken ct)
    {
        var verifier = _createVerifier();
        var repaired = new List<FailedRepairCandidate>();
        var skipped = new List<FailedRepairSkip>();

        foreach (var candidate in confirmed)
        {
            ct.ThrowIfCancellationRequested();
            if (_isInQueue(candidate.Url))
            {
                skipped.Add(Skip(candidate, "It is in the download queue."));
                continue;
            }

            var file = await verifier.Files.GetFileAsync(candidate.FilePath, ct);
            if (file == null || file.Length != candidate.SizeBytes || file.LastWriteTimeUtc != candidate.LastWriteUtc)
            {
                skipped.Add(Skip(candidate, "The file changed or is gone since the check."));
                continue;
            }

            var stamp = candidate.Stamp;
            var now = DateTime.UtcNow;
            await using var context = await _contextFactory.CreateDbContextAsync(ct);
            // One conditional write: nothing happens when the entry changed since the scan (a retry, a delete, an edit)
            var written = await context.Videos
                .Where(v => v.Id == candidate.VideoId &&
                            v.Status == DownloadStatus.Failed &&
                            v.FilePath == stamp.FilePath &&
                            v.PartialFilePath == stamp.PartialFilePath &&
                            v.ErrorMessage == stamp.ErrorMessage &&
                            v.DownloadedAt == stamp.DownloadedAt)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(v => v.Status, DownloadStatus.Complete)
                    .SetProperty(v => v.FilePath, candidate.FilePath)
                    .SetProperty(v => v.FileSizeBytes, (long?)candidate.SizeBytes)
                    .SetProperty(v => v.DownloadedAt, (DateTime?)now)
                    .SetProperty(v => v.ErrorMessage, (string?)null), ct);

            if (written == 1)
            {
                repaired.Add(candidate);
                _logger.LogInformation("Event: {Event}, VideoId={VideoId}, Path={Path}, Reason={Reason}",
                    LogEvents.FailedDownloadRepaired, candidate.VideoId, candidate.FilePath, candidate.Reason);
            }
            else
            {
                skipped.Add(Skip(candidate, "The entry changed since the check."));
            }
        }

        _logger.LogInformation("Failed download repair ended: Repaired={Repaired}, Skipped={Skipped}", repaired.Count, skipped.Count);
        return new FailedRepairResult(repaired, skipped);

        static FailedRepairSkip Skip(FailedRepairCandidate candidate, string reason) => new(candidate.VideoId, candidate.Title, reason);
    }

    private async Task<(FailedRepairCandidate? Candidate, string Reason)> CheckAsync(
        Video video,
        CompletedDownloadVerifier verifier,
        HashSet<string> ownedFiles,
        HashSet<string> claimed,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_isInQueue(video.Url))
            return (null, "It is in the download queue.");

        var videoId = DuplicateDetectionService.VideoIdOf(video.Url);
        if (videoId == null)
            return (null, "The video's ID is not known from its address.");

        var seconds = video.Duration?.TotalSeconds ?? video.DurationSeconds;
        if (seconds is not > 0)
            return (null, "The video's length is not known.");

        var audioOnly = AudioExtensions.Contains((video.Format ?? string.Empty).TrimStart('.'));
        var paths = await CandidatePathsAsync(video, verifier, ct);
        if (paths.Count == 0)
            return (null, "No file where the entry points.");

        var reason = "No complete file found.";
        foreach (var path in paths)
        {
            if (ownedFiles.Contains(path) || claimed.Contains(path))
            {
                reason = "Its file belongs to another library entry.";
                continue;
            }

            var check = await verifier.VerifyAsync(new CompletionExpectation
            {
                CandidatePath = path,
                VideoId = videoId,
                DurationSeconds = seconds,
                ExpectsVideo = !audioOnly,
                ExpectsAudio = true,
                RecordedByThisRun = false
            }, ct);

            if (check.IsComplete)
            {
                return (new FailedRepairCandidate(video.Id, video.Title, video.Url, path, check.SizeBytes ?? 0,
                    check.LastWriteUtc ?? DateTime.MinValue, check.Reason,
                    new FailedEntryStamp(video.FilePath, video.PartialFilePath, video.ErrorMessage, video.DownloadedAt)), check.Reason);
            }

            reason = check.Reason;
        }

        return (null, reason);
    }

    /// <summary>
    /// Where the entry itself points: its file, its part file's final name, and those names with another container
    /// (yt-dlp merges into .mkv when .mp4 cannot hold the streams). Only names that are in the folder are returned.
    /// </summary>
    private static async Task<IReadOnlyList<string>> CandidatePathsAsync(Video video, CompletedDownloadVerifier verifier, CancellationToken ct)
    {
        var named = new List<string>();
        if (!string.IsNullOrWhiteSpace(video.FilePath))
            named.Add(video.FilePath);
        if (!string.IsNullOrWhiteSpace(video.PartialFilePath))
        {
            var partial = video.PartialFilePath;
            named.Add(partial.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ? partial[..^".part".Length] : partial);
        }

        var result = new List<string>();
        foreach (var path in named.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var folder = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(folder))
                continue;
            var names = await verifier.Files.ListFolderAsync(folder, ct);
            if (names == null)
                continue;

            var stem = Path.GetFileNameWithoutExtension(path);
            var options = new[] { Path.GetFileName(path) }
                .Concat(MergedExtensions.Select(ext => stem + ext))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var option in options)
            {
                if (names.Contains(option, StringComparer.OrdinalIgnoreCase))
                    result.Add(Path.Combine(folder, option));
            }
        }

        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
