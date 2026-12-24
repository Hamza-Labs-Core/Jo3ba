using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The length and the upload date of files that have none in the library: from their .info.json, else the length from the
/// file with ffprobe and the date the file was changed, as Tartube does.
/// </summary>
public partial class FileScannerService
{
    /// <summary>Files read between two saves, so that a stopped scan keeps nearly all it read.</summary>
    private const int DetailsBatchSize = 100;

    /// <summary>How many files ffprobe reads at a time.</summary>
    private const int LengthsAtOnce = 4;

    /// <summary>Reads lengths with the ffprobe of Settings; null when there is none.</summary>
    public static Func<string, CancellationToken, Task<TimeSpan?>>? LengthReader(AppSettings? settings)
    {
        var tool = new FfmpegSplitMediaTool();
        if (tool.ResolveFFprobeExecutable(settings?.FFmpegPath) == null)
            return null;
        var reader = new FfmpegHoverPreviewFrameExtractor(tool);
        return (file, cancellationToken) => reader.ProbeDurationAsync(file, settings?.FFmpegPath, cancellationToken);
    }

    /// <summary>Fills in what is unknown about the scanned files of the scope's videos; nothing known is changed.</summary>
    private async Task FillDetailsAsync(
        DiskFiles disk, FileScanScope scope, Func<string?, string?> fullPath, FileScanResult result,
        IProgress<FileScanProgress>? progress, CancellationToken cancellationToken)
    {
        var onDisk = disk.Videos.Select(v => v.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // The place in the channel's list says more about the date than the file does
        var unknown = (await VideosOf(scope).AsNoTracking()
                .Where(v => v.Status == DownloadStatus.Complete && v.FilePath != null && v.FilePath != "" &&
                            (v.Duration == null || v.DurationSeconds == 0 || (v.UploadDate == null && v.ListedDate == null)))
                .Select(v => new { v.Id, v.FilePath, HasLength = v.Duration != null && v.DurationSeconds != 0, HasDate = v.UploadDate != null || v.ListedDate != null })
                .ToListAsync(cancellationToken))
            .Select(v => (v.Id, File: fullPath(v.FilePath) ?? v.FilePath!, v.HasLength, v.HasDate))
            .Where(v => onDisk.Contains(v.File))
            .ToList();
        if (_readLength == null && unknown.Any(v => !v.HasLength))
            _logger?.LogInformation("File scan: ffprobe is not there, so lengths are only taken from .info.json files");

        var read = 0;
        foreach (var batch in unknown.Chunk(DetailsBatchSize))
        {
            var found = new ConcurrentDictionary<int, (TimeSpan? Length, DateTime? Date, bool IsFileDate)>();
            try
            {
                await Parallel.ForEachAsync(batch, new ParallelOptions { MaxDegreeOfParallelism = LengthsAtOnce, CancellationToken = cancellationToken },
                    async (video, token) =>
                    {
                        try
                        {
                            var details = disk.InfoJsonFor(video.File) is { } info ? ReadDetails(info) : null;
                            var length = video.HasLength ? null : details?.Duration ?? (_readLength == null ? null : await _readLength(video.File, token));
                            DateTime? date = video.HasDate ? null : details?.UploadDate ?? DateOf(Path.GetFileNameWithoutExtension(video.File));
                            var isFileDate = !video.HasDate && date == null && File.Exists(video.File);
                            if (isFileDate)
                                date = File.GetLastWriteTime(video.File).Date;
                            if (length > TimeSpan.Zero || date != null)
                                found[video.Id] = (length > TimeSpan.Zero ? length : null, date, isFileDate);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _logger?.LogWarning("File scan: could not read the details of {Path}: {Error}", video.File, ex.Message);
                        }
                    });
            }
            finally
            {
                // Also what was read before the scan was stopped
                await SaveDetailsAsync(found, result);
            }

            read += batch.Length;
            progress?.Report(new FileScanProgress
            {
                Stage = ScanStage.ReadingDetails,
                Message = Loc.F("FileScanner.ReadingDetails", read, unknown.Count),
                ProgressPercent = 97,
                MatchedCount = result.MatchedVideos,
                ThumbnailsFound = result.ThumbnailsMatched
            });
        }
    }

    private async Task SaveDetailsAsync(IReadOnlyDictionary<int, (TimeSpan? Length, DateTime? Date, bool IsFileDate)> found, FileScanResult result)
    {
        if (found.Count == 0)
            return;

        var ids = found.Keys.ToList();
        var before = _context.ChangeTracker.Entries().Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        var videos = await _context.Videos.Where(v => ids.Contains(v.Id)).ToListAsync(CancellationToken.None);
        foreach (var video in videos)
        {
            var (length, date, isFileDate) = found[video.Id];
            if (length != null && video.Duration is not { Ticks: > 0 })
                video.Duration = length;
            if (date != null && video.UploadDate == null)
                (video.UploadDate, video.UploadDateFromFile) = (date, isFileDate);
        }

        await _context.SaveChangesAsync(CancellationToken.None);
        result.DetailsFilled += videos.Count;
        foreach (var video in videos.Where(v => !before.Contains(v)))
            _context.Entry(video).State = EntityState.Detached;
    }
}
