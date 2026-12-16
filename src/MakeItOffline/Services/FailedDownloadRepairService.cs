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

/// <summary>
/// A library entry as the scan saw it: every field that says which video it is, where its file is and how it failed.
/// The repair writes only while all of them are unchanged.
/// </summary>
public sealed record FailedEntryStamp(
    string Url,
    string? FilePath,
    string? PartialFilePath,
    string? ErrorMessage,
    DateTime? DownloadedAt,
    long? FileSizeBytes,
    int? DurationSeconds,
    string? Format,
    string? Quality,
    int? DownloadProfileId,
    string? InfoJsonPath)
{
    public static FailedEntryStamp Of(Video video) => new(video.Url, video.FilePath, video.PartialFilePath, video.ErrorMessage,
        video.DownloadedAt, video.FileSizeBytes, video.DurationSeconds, video.Format, video.Quality, video.DownloadProfileId,
        video.InfoJsonPath);
}

/// <summary>A Failed entry whose file was checked and is complete, with what it was checked against.</summary>
public sealed record FailedRepairCandidate(
    int VideoId,
    string Title,
    string Url,
    string FilePath,
    long SizeBytes,
    DateTime LastWriteUtc,
    string Reason,
    FailedEntryStamp Stamp,
    string SiteVideoId,
    double ExpectedSeconds,
    bool ExpectsVideo);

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
/// A file counts only with positive evidence that it is this video's (its embedded tags name the video and no other
/// one) and a full check of its streams (<see cref="CompletedDownloadVerifier"/>). Files are looked for only where the
/// entry itself points (its file path, its part file's final name, and the same name with another container); folders
/// are never searched for a similar title. The scan writes nothing. Before each write the file is checked again in full.
/// The write is one conditional update inside a database transaction, made while no download can be added to the
/// queue: only while the entry is still Failed and every field the scan saw is unchanged, only while no other entry
/// holds the file, and never for a video that is in the download queue. It sets only Status, FilePath, FileSizeBytes,
/// DownloadedAt and ErrorMessage. Nothing is deleted.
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
    private readonly Func<Func<Task>, Task> _whileQueueClosed;
    private readonly Func<BoundedFileSystem> _createFiles;
    private readonly ILoggerService _logger;

    /// <param name="contextFactory">The library database.</param>
    /// <param name="createVerifier">The file check.</param>
    /// <param name="isInQueue">True when a download of this video's address is in the download queue in any state but Complete.</param>
    /// <param name="logger">The log.</param>
    /// <param name="whileQueueClosed">
    /// Runs a write while no download can be added to the queue, so a retry queued at the same moment is either seen
    /// by the queue check or starts after the write.
    /// </param>
    /// <param name="createFiles">File access with time limits; one is made for each scan and each repair.</param>
    public FailedDownloadRepairService(
        IDbContextFactory<MakeItOfflineDbContext> contextFactory,
        Func<CompletedDownloadVerifier> createVerifier,
        Func<string, bool> isInQueue,
        ILoggerService logger,
        Func<Func<Task>, Task>? whileQueueClosed = null,
        Func<BoundedFileSystem>? createFiles = null)
    {
        _contextFactory = contextFactory;
        _createVerifier = createVerifier;
        _isInQueue = isInQueue;
        _logger = logger;
        _whileQueueClosed = whileQueueClosed ?? (work => work());
        _createFiles = createFiles ?? (() => new BoundedFileSystem());
    }

    /// <summary>Checks every Failed entry. Writes nothing. A cancelled scan returns what it found so far.</summary>
    public async Task<FailedRepairScan> ScanAsync(IProgress<string>? progress, CancellationToken ct)
    {
        _logger.LogInformation("Failed download scan started");
        List<Video> failed;
        HashSet<string> ownedFiles;
        await using (var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            failed = await context.Videos.AsNoTracking()
                .Where(v => v.Status == DownloadStatus.Failed)
                .OrderBy(v => v.Id)
                .ToListAsync(ct).ConfigureAwait(false);
            // A file another entry already holds is never given to a Failed one
            ownedFiles = (await context.Videos.AsNoTracking()
                    .Where(v => v.Status != DownloadStatus.Failed && v.FilePath != null)
                    .Select(v => v.FilePath!)
                    .ToListAsync(ct).ConfigureAwait(false))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        // One file access for the whole scan: a drive that stops answering is given up on once, then skipped
        var files = _createFiles();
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
                var outcome = await CheckAsync(video, verifier, files, ownedFiles, claimed, ct).ConfigureAwait(false);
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
    /// Marks the confirmed entries downloaded. Each file is checked again in full, and each entry is written only if
    /// it is still Failed and unchanged since the scan, its file is the one checked, no other entry holds that file,
    /// and its video is not in the download queue.
    /// </summary>
    public async Task<FailedRepairResult> RepairAsync(IReadOnlyList<FailedRepairCandidate> confirmed, CancellationToken ct)
    {
        var files = _createFiles();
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

            // The whole check again: the file may have been replaced by one with the same size and time
            var check = await verifier.VerifyAsync(new CompletionExpectation
            {
                CandidatePath = candidate.FilePath,
                VideoId = candidate.SiteVideoId,
                DurationSeconds = candidate.ExpectedSeconds,
                ExpectsVideo = candidate.ExpectsVideo,
                ExpectsAudio = true
            }, ct, files).ConfigureAwait(false);
            if (!check.IsComplete || check.SizeBytes != candidate.SizeBytes || check.LastWriteUtc != candidate.LastWriteUtc)
            {
                skipped.Add(Skip(candidate, check.IsComplete ? "The file changed since the check." : $"The file changed since the check: {check.Reason}"));
                continue;
            }

            var outcome = "The entry changed since the check.";
            await _whileQueueClosed(async () =>
            {
                // Checked again while nothing can be queued: a retry queued after the scan wins over the repair
                if (_isInQueue(candidate.Url))
                {
                    outcome = "It is in the download queue.";
                    return;
                }

                outcome = await WriteAsync(candidate, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);

            if (outcome.Length == 0)
            {
                repaired.Add(candidate);
                _logger.LogInformation("Event: {Event}, VideoId={VideoId}, Path={Path}, Reason={Reason}",
                    LogEvents.FailedDownloadRepaired, candidate.VideoId, candidate.FilePath, candidate.Reason);
            }
            else
            {
                skipped.Add(Skip(candidate, outcome));
            }
        }

        _logger.LogInformation("Failed download repair ended: Repaired={Repaired}, Skipped={Skipped}", repaired.Count, skipped.Count);
        return new FailedRepairResult(repaired, skipped);

        static FailedRepairSkip Skip(FailedRepairCandidate candidate, string reason) => new(candidate.VideoId, candidate.Title, reason);
    }

    /// <summary>
    /// One transaction: no other entry holds the file, then one conditional update of the repair fields. Returns an
    /// empty text when the entry was written, else why not.
    /// </summary>
    private async Task<string> WriteAsync(FailedRepairCandidate candidate, CancellationToken ct)
    {
        var stamp = candidate.Stamp;
        var path = candidate.FilePath;
        var now = DateTime.UtcNow;
        await using var context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        // SQLite takes the write lock when the transaction begins, so nothing changes between the check and the write
        await using var transaction = await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        var sameLength = await context.Videos.AsNoTracking()
            .Where(v => v.Id != candidate.VideoId && v.FilePath != null && v.FilePath.Length == path.Length)
            .Select(v => v.FilePath!)
            .ToListAsync(ct).ConfigureAwait(false);
        if (sameLength.Any(other => string.Equals(other, path, StringComparison.OrdinalIgnoreCase)))
            return "Its file belongs to another library entry.";

        var written = await context.Videos
            .Where(v => v.Id == candidate.VideoId &&
                        v.Status == DownloadStatus.Failed &&
                        v.Url == stamp.Url &&
                        v.FilePath == stamp.FilePath &&
                        v.PartialFilePath == stamp.PartialFilePath &&
                        v.ErrorMessage == stamp.ErrorMessage &&
                        v.DownloadedAt == stamp.DownloadedAt &&
                        v.FileSizeBytes == stamp.FileSizeBytes &&
                        v.DurationSeconds == stamp.DurationSeconds &&
                        v.Format == stamp.Format &&
                        v.Quality == stamp.Quality &&
                        v.DownloadProfileId == stamp.DownloadProfileId &&
                        v.InfoJsonPath == stamp.InfoJsonPath)
            .ExecuteUpdateAsync(update => update
                .SetProperty(v => v.Status, DownloadStatus.Complete)
                .SetProperty(v => v.FilePath, path)
                .SetProperty(v => v.FileSizeBytes, (long?)candidate.SizeBytes)
                .SetProperty(v => v.DownloadedAt, (DateTime?)now)
                .SetProperty(v => v.ErrorMessage, (string?)null), ct).ConfigureAwait(false);
        if (written != 1)
            return "The entry changed since the check.";

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return string.Empty;
    }

    private async Task<(FailedRepairCandidate? Candidate, string Reason)> CheckAsync(
        Video video,
        CompletedDownloadVerifier verifier,
        BoundedFileSystem files,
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

        var paths = await CandidatePathsAsync(video, files, ct).ConfigureAwait(false);
        if (paths.Count == 0)
            return (null, "No file where the entry points, or its folder could not be read.");

        var reason = "No complete file found.";
        foreach (var path in paths)
        {
            if (ownedFiles.Contains(path) || claimed.Contains(path))
            {
                reason = "Its file belongs to another library entry.";
                continue;
            }

            var expectsVideo = !IsAudioOnly(video.Format);
            var check = await verifier.VerifyAsync(new CompletionExpectation
            {
                CandidatePath = path,
                VideoId = videoId,
                DurationSeconds = seconds,
                ExpectsVideo = expectsVideo,
                ExpectsAudio = true
            }, ct, files).ConfigureAwait(false);

            if (check.IsComplete && check.SizeBytes is { } size && check.LastWriteUtc is { } written)
            {
                return (new FailedRepairCandidate(video.Id, video.Title, video.Url, path, size, written, check.Reason,
                    FailedEntryStamp.Of(video), videoId, seconds.Value, expectsVideo), check.Reason);
            }

            reason = check.Reason;
        }

        return (null, reason);
    }

    private static bool IsAudioOnly(string? format) => AudioExtensions.Contains((format ?? string.Empty).TrimStart('.'));

    /// <summary>
    /// Where the entry itself points: its file, its part file's final name, and those names with another container
    /// (yt-dlp merges into .mkv when .mp4 cannot hold the streams). Only names that are in the folder are returned.
    /// </summary>
    private static async Task<IReadOnlyList<string>> CandidatePathsAsync(Video video, BoundedFileSystem files, CancellationToken ct)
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
            var names = await files.ListFolderAsync(folder, ct).ConfigureAwait(false);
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
