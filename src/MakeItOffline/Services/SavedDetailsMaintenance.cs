using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What a pass over the whole library did.</summary>
/// <param name="Videos">Videos looked at, or cleared.</param>
/// <param name="Found">Videos that have timestamps, or comments, now; or whose description changed.</param>
public sealed record SavedDetailsResult(int Videos, int Found);

/// <summary>
/// The descriptions, timestamps and comments the library keeps, for many videos at once (LI34, Tartube's System preferences → Files →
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

    /// <summary>
    /// Reads the description of each video in <paramref name="scope"/> again from its .description file, else from its
    /// .info.json. A video with neither keeps the description it has. <see cref="SavedDetailsResult.Found"/> counts those
    /// that changed. What is done when it is stopped stays done.
    /// </summary>
    public async Task<SavedDetailsResult> UpdateDescriptionsAsync(Models.LibraryFilter? scope = null, IReadOnlyCollection<int>? videoIds = null,
        IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        var ids = await IdsAsync(scope, videoIds, cancellationToken).ConfigureAwait(false);
        int videos = 0, changed = 0;
        foreach (var part in ids.Chunk(BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            foreach (var video in await context.Videos.Where(v => part.Contains(v.Id)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await SavedDescription.ReadAsync(video, _logger, cancellationToken).ConfigureAwait(false) is not { } text || text == video.Description)
                    continue;
                video.Description = text;
                changed++;
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            videos += part.Length;
            progress?.Report(videos);
        }

        _logger.LogInformation("Read descriptions again: {Videos} videos, {Changed} changed, in {Elapsed} ms", videos, changed, watch.ElapsedMilliseconds);
        return new SavedDetailsResult(videos, changed);
    }

    /// <summary>Clears the descriptions in the library; the .description and .info.json files keep theirs.</summary>
    public async Task<SavedDetailsResult> ClearDescriptionsAsync(Models.LibraryFilter? scope = null, IReadOnlyCollection<int>? videoIds = null,
        CancellationToken cancellationToken = default)
    {
        var ids = await IdsAsync(scope, videoIds, cancellationToken).ConfigureAwait(false);
        var cleared = 0;
        foreach (var part in ids.Chunk(BatchSize))
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            cleared += await context.Videos.Where(v => part.Contains(v.Id) && v.Description != null && v.Description != "")
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.Description, (string?)null), cancellationToken).ConfigureAwait(false);
        }

        _logger.LogInformation("Cleared the descriptions of {Count} videos", cleared);
        return new SavedDetailsResult(cleared, 0);
    }

    private async Task<IReadOnlyCollection<int>> IdsAsync(Models.LibraryFilter? scope, IReadOnlyCollection<int>? videoIds, CancellationToken cancellationToken)
    {
        if (videoIds != null)
            return videoIds;
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = scope == null ? context.Videos : await Data.Repositories.VideoRepository.QueryAsync(context, scope).ConfigureAwait(false);
        return await query.Select(v => v.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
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
