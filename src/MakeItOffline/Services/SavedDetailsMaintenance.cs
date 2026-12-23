using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What a pass over the whole library did.</summary>
/// <param name="Videos">Videos looked at, or cleared.</param>
/// <param name="Found">Videos that have timestamps, or comments, now.</param>
public sealed record SavedDetailsResult(int Videos, int Found);

/// <summary>
/// The timestamps and comments the library keeps, for every video at once (LI34, Tartube's System preferences → Files →
/// Update). No file is changed: chapters and comments stay in the .info.json files that have them.
/// </summary>
public sealed class SavedDetailsMaintenance
{
    private const int BatchSize = 200;

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly Func<CommentSearchIndex> _comments;
    private readonly ILoggerService _logger = LoggerService.ForContext<SavedDetailsMaintenance>();

    public SavedDetailsMaintenance(IDbContextFactory<MakeItOfflineDbContext> contextFactory, Func<CommentSearchIndex>? comments = null)
    {
        _contextFactory = contextFactory;
        _comments = comments ?? (() => new CommentSearchIndex(contextFactory));
    }

    /// <summary>
    /// Saves each video's chapters (its .info.json), else the times in its description, as its timestamps. A video
    /// with neither keeps the timestamps it has. What is done when it is stopped stays done.
    /// </summary>
    public async Task<SavedDetailsResult> RebuildTimestampsAsync(IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        _logger.LogInformation("Reading the timestamps of every video again");
        int videos = 0, found = 0, lastId = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var batch = await context.Videos.Where(v => v.Id > lastId).OrderBy(v => v.Id).Take(BatchSize)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (batch.Count == 0)
                break;
            foreach (var video in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stamps = VideoTimestamps.FromVideoDetails(video);
                if (stamps.Count == 0)
                    continue;
                video.Timestamps = VideoTimestamps.Serialize(stamps);
                found++;
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            lastId = batch[^1].Id;
            videos += batch.Count;
            progress?.Report(videos);
        }

        _logger.LogInformation("Read timestamps again: {Videos} videos, {Found} with timestamps, in {Elapsed} ms", videos, found, watch.ElapsedMilliseconds);
        return new SavedDetailsResult(videos, found);
    }

    /// <summary>Forgets the saved timestamps of every video; they are read from the video's details again when needed.</summary>
    public async Task<SavedDetailsResult> ClearTimestampsAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var cleared = await context.Videos.Where(v => v.Timestamps != null)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.Timestamps, (string?)null), cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Cleared the saved timestamps of {Count} videos", cleared);
        return new SavedDetailsResult(cleared, 0);
    }

    /// <summary>
    /// Reads the comments of every video's .info.json again, for searching and, when Settings say so, to keep them in
    /// the database. A thread kept there whose file is gone stays.
    /// </summary>
    public async Task<SavedDetailsResult> RebuildCommentsAsync(CancellationToken cancellationToken = default)
    {
        var index = _comments();
        await index.ClearAsync(keepThreads: true, cancellationToken).ConfigureAwait(false);
        var result = await index.IndexMissingAsync(storeThreads: true, cancellationToken).ConfigureAwait(false);
        return new SavedDetailsResult(result.Videos, result.WithComments);
    }

    /// <summary>Forgets the comments kept in the database; the .info.json files keep theirs.</summary>
    public async Task<SavedDetailsResult> ClearCommentsAsync(CancellationToken cancellationToken = default) =>
        new(await _comments().ClearAsync(cancellationToken: cancellationToken).ConfigureAwait(false), 0);
}
