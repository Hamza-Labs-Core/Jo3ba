using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data;

/// <summary>
/// Fills in the upload date of videos that have none from their .info.json (the recorded one, or the one next to the
/// file), so that sort by upload date can place them. Videos without an info file get their date on their channel's
/// next check. Runs in the background after start; a stored date is only replaced when it is that of the file.
/// </summary>
public sealed class UploadDateBackfill
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger = LoggerService.ForContext<UploadDateBackfill>();

    public UploadDateBackfill(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    /// <summary>At most this many videos are looked at on one start, so that a large library does not read for long.</summary>
    public int Limit { get; init; } = 5000;

    /// <summary>Returns how many videos got an upload date.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Paths are compared on disk after loading (they go through the path mapping), never in SQL
        var candidates = await context.Videos
            .AsNoTracking()
            .Where(v => ((v.UploadDate == null || v.UploadDateFromFile) && v.InfoJsonPath != null && v.InfoJsonPath != "") ||
                        (v.UploadDate == null && v.FilePath != null && v.FilePath != ""))
            .OrderBy(v => v.Id)
            .Select(v => new { v.Id, v.InfoJsonPath, v.FilePath })
            .Take(Limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var filled = 0;
        var read = 0;
        foreach (var video in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = VideoComments.FindInfoFile(video.InfoJsonPath, video.FilePath);
            if (path == null)
                continue;

            read++;
            var bytes = await VideoComments.ReadInfoFileAsync(path, cancellationToken).ConfigureAwait(false);
            if (bytes == null || VideoComments.ReadUploadDate(bytes) is not { } date)
                continue;

            filled += await context.Videos
                .Where(v => v.Id == video.Id && (v.UploadDate == null || v.UploadDateFromFile))
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.UploadDate, (DateTime?)date).SetProperty(v => v.UploadDateFromFile, false), cancellationToken)
                .ConfigureAwait(false);
        }

        _logger.LogInformation("Upload date backfill: {Filled} of {Candidates} videos without a date got one from {Read} info files in {Elapsed} ms",
            filled, candidates.Count, read, watch.ElapsedMilliseconds);
        return filled;
    }
}
