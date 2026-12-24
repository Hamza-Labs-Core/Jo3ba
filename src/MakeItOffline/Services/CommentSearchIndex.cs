using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What one pass of <see cref="CommentSearchIndex.IndexMissingAsync"/> did.</summary>
public sealed record CommentIndexResult(int Videos, int WithComments, int Comments, long ElapsedMilliseconds);

/// <summary>
/// Copies the text of saved comments from each video's .info.json into the database, where the comments' search index
/// reads it (SE4). This only keeps what searching needs; the thread itself stays in the .info.json and, when Settings
/// say so, in <see cref="CommentThreads"/>, which is read when the file is gone. A video is read when its
/// comments are shown or fetched, and every video that was never read is read in the background while "Search in
/// comments" is on (once per video: a file without comments leaves an empty row).
/// </summary>
public sealed class CommentSearchIndex
{
    /// <summary>The most characters kept for one video; a video with more comments is searched in the first ones.</summary>
    public const int MaxTextLength = 2_000_000;

    /// <summary>How many videos are looked up at a time.</summary>
    internal const int BatchSize = 200;

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly AppSettings? _settings;
    private readonly ILoggerService _logger;
    private readonly SemaphoreSlim _running = new(1, 1);
    private int _runAgain;

    public CommentSearchIndex(IDbContextFactory<MakeItOfflineDbContext> contextFactory, AppSettings? settings = null)
    {
        _settings = settings;
        _contextFactory = contextFactory;
        _logger = LoggerService.ForContext<CommentSearchIndex>();
    }

    /// <summary>The text searched for a video's comments: each comment's author and text, one per line.</summary>
    public static string ToText(IReadOnlyList<VideoComment> comments)
    {
        var text = new StringBuilder();
        foreach (var comment in comments)
        {
            var line = string.IsNullOrWhiteSpace(comment.Author) ? comment.Text : comment.Author + ": " + comment.Text;
            if (text.Length + line.Length + 1 > MaxTextLength)
                break;
            if (text.Length > 0)
                text.Append('\n');
            text.Append(line.Replace('\r', ' ').Replace('\n', ' '));
        }

        return text.ToString();
    }

    /// <summary>Keeps the text of a video's comments; none (null) leaves an empty row so the file is not read again.</summary>
    public async Task SaveAsync(int videoId, IReadOnlyList<VideoComment>? comments, DateTime? infoFileWrittenAt,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await SaveAsync(context, videoId, comments, infoFileWrittenAt, cancellationToken).ConfigureAwait(false);
        _logger.LogDebug("Comments kept for search: VideoId={VideoId}, Count={Count}", videoId, comments?.Count ?? 0);
    }

    /// <summary>Written at once and in one statement: a download can keep the comments of the same video meanwhile.</summary>
    internal static Task SaveAsync(MakeItOfflineDbContext context, int videoId, IReadOnlyList<VideoComment>? comments,
        DateTime? infoFileWrittenAt, CancellationToken cancellationToken)
    {
        var text = comments == null ? string.Empty : ToText(comments);
        return context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO VideoCommentTexts (VideoId, Text, CommentCount, InfoFileWrittenAt, IndexedAt)
            SELECT {videoId}, {text}, {comments?.Count ?? 0}, {infoFileWrittenAt}, {DateTime.UtcNow} WHERE EXISTS (SELECT 1 FROM Videos WHERE Id = {videoId})
            ON CONFLICT (VideoId) DO UPDATE SET Text = excluded.Text, CommentCount = excluded.CommentCount,
                InfoFileWrittenAt = excluded.InfoFileWrittenAt, IndexedAt = excluded.IndexedAt
            """, cancellationToken);
    }

    /// <summary>
    /// Reads the comments of a video's .info.json when they changed since they were kept, or were never kept. For a
    /// video whose comments are shown: the file was just read, so <paramref name="comments"/> are what it holds.
    /// </summary>
    public async Task UpdateIfChangedAsync(Video video, string infoFile, IReadOnlyList<VideoComment>? comments,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var written = File.GetLastWriteTimeUtc(infoFile);
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var known = await context.VideoCommentTexts.AsNoTracking()
                .Where(c => c.VideoId == video.Id)
                .Select(c => c.InfoFileWrittenAt)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (known.Count == 1 && known[0] == written)
                return;

            await SaveAsync(video.Id, comments, written, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Could not keep the comments of video {VideoId} for search: {Error}", video.Id, ex.Message);
        }
    }

    /// <summary>
    /// Starts <see cref="IndexMissingAsync"/> in the background, or asks the running pass to go once more when it
    /// ends, so videos downloaded meanwhile are read too.
    /// </summary>
    public void RequestIndexMissing()
    {
        if (!_running.Wait(0))
        {
            Interlocked.Exchange(ref _runAgain, 1);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                do
                {
                    Interlocked.Exchange(ref _runAgain, 0);
                    await IndexMissingCoreAsync(false, CancellationToken.None).ConfigureAwait(false);
                }
                while (Interlocked.Exchange(ref _runAgain, 0) == 1);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Reading saved comments for search failed");
            }
            finally
            {
                _running.Release();
            }
        });
    }

    /// <summary>
    /// Forgets the comments kept for searching and, unless <paramref name="keepThreads"/>, the threads kept for reading
    /// (DL27). Returns how many videos had some.
    /// </summary>
    public async Task<int> ClearAsync(bool keepThreads = false, CancellationToken cancellationToken = default)
    {
        await _running.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var withComments = await context.Videos.CountAsync(v => context.VideoCommentTexts.Any(c => c.VideoId == v.Id && c.CommentCount > 0) ||
                (!keepThreads && context.VideoCommentThreads.Any(t => t.VideoId == v.Id)), cancellationToken).ConfigureAwait(false);
            var rows = await context.VideoCommentTexts.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            var threads = keepThreads ? 0 : await context.VideoCommentThreads.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            // Checks read them again
            if (!keepThreads)
                await context.Videos.Where(v => v.CommentsReadAt != null)
                    .ExecuteUpdateAsync(s => s.SetProperty(v => v.CommentsReadAt, (DateTime?)null), cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Cleared the comments kept for search: {Rows} videos, {WithComments} with comments, {Threads} threads",
                rows, withComments, threads);
            return withComments;
        }
        finally
        {
            _running.Release();
        }
    }

    /// <summary>
    /// Forgets the comments of one video. An empty row stays, so a file that did not change is not read for searching
    /// again.
    /// </summary>
    public async Task ClearVideoAsync(Video video, CancellationToken cancellationToken = default)
    {
        var file = VideoComments.FindInfoFile(video.InfoJsonPath, video.FilePath);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var threads = await context.VideoCommentThreads.Where(t => t.VideoId == video.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await context.Videos.Where(v => v.Id == video.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.CommentsReadAt, (DateTime?)null), cancellationToken).ConfigureAwait(false);
        await SaveAsync(context, video.Id, null, file == null ? null : File.GetLastWriteTimeUtc(file), cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Cleared the comments of video {VideoId}: {Threads} thread", video.Id, threads);
    }

    /// <summary>
    /// Reads the comments of every video whose comments were never read: its .info.json, or else the thread the
    /// database keeps. With <paramref name="storeThreads"/> the comments of the files are kept as threads too, when
    /// Settings say so.
    /// </summary>
    public async Task<CommentIndexResult> IndexMissingAsync(bool storeThreads = false, CancellationToken cancellationToken = default)
    {
        await _running.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await IndexMissingCoreAsync(storeThreads && _settings?.Download?.StoreComments == true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _running.Release();
        }
    }

    private async Task<CommentIndexResult> IndexMissingCoreAsync(bool storeThreads, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var videos = 0;
        var withComments = 0;
        var comments = 0;
        var lastId = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var batch = await context.Videos.AsNoTracking()
                .Where(v => v.Id > lastId
                            && ((v.InfoJsonPath != null && v.InfoJsonPath != "") || (v.FilePath != null && v.FilePath != "")
                                || context.VideoCommentThreads.Any(t => t.VideoId == v.Id))
                            && !context.VideoCommentTexts.Any(c => c.VideoId == v.Id))
                .OrderBy(v => v.Id)
                .Select(v => new { v.Id, v.InfoJsonPath, v.FilePath })
                .Take(BatchSize)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (batch.Count == 0)
                break;

            // All files first, so that the database is locked for the writing only
            var read = new List<(int VideoId, IReadOnlyList<VideoComment>? InFile, IReadOnlyList<VideoComment>? Found, DateTime? Written)>();
            foreach (var video in batch)
            {
                var file = VideoComments.FindInfoFile(video.InfoJsonPath, video.FilePath);
                IReadOnlyList<VideoComment>? found = null;
                DateTime? written = null;
                if (file != null)
                {
                    written = File.GetLastWriteTimeUtc(file);
                    var bytes = await VideoComments.ReadInfoFileAsync(file, cancellationToken).ConfigureAwait(false);
                    found = bytes == null ? null : VideoComments.Read(bytes);
                }

                var inFile = found;
                if (found is not { Count: > 0 })
                    found = await CommentThreads.LoadAsync(context, video.Id, cancellationToken).ConfigureAwait(false) ?? found;
                read.Add((video.Id, inFile, found, written));
                videos++;
                if (found is { Count: > 0 })
                {
                    withComments++;
                    comments += found.Count;
                }
            }

            await using (var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                foreach (var (videoId, inFile, found, written) in read)
                {
                    if (storeThreads && inFile != null)
                        await CommentThreads.StoreAsync(context, videoId, inFile, cancellationToken).ConfigureAwait(false);
                    await SaveAsync(context, videoId, found, written, cancellationToken).ConfigureAwait(false);
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            lastId = batch[^1].Id;
        }

        if (videos > 0)
            _logger.LogInformation("Saved comments read for search: {Videos} videos, {WithComments} with comments, {Comments} comments in {Elapsed} ms",
                videos, withComments, comments, watch.ElapsedMilliseconds);
        return new CommentIndexResult(videos, withComments, comments, watch.ElapsedMilliseconds);
    }

    /// <summary>
    /// Keeps the comments read while "Search in comments" is on: once now, and after each finished download.
    /// </summary>
    public void Watch(AppSettings settings, IDownloadQueueManager? queue)
    {
        if (settings.SearchInComments)
            RequestIndexMissing();

        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.SearchInComments) && settings.SearchInComments)
            {
                _logger.LogInformation("Search in comments turned on: reading the saved comments of every video not read yet");
                RequestIndexMissing();
            }
        };

        if (queue != null)
        {
            queue.DownloadEnded += (_, _) =>
            {
                if (settings.SearchInComments)
                    RequestIndexMissing();
            };
        }
    }
}
