using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Search;
using Microsoft.EntityFrameworkCore;
using LibraryFilter = MakeItOffline.Avalonia.Models.LibraryFilter;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// The Library's search box and advanced filters. Search uses the full-text index when it is built, and LIKE before
/// that, for Chinese and Japanese, and if the index fails.
/// </summary>
public partial class VideoRepository
{
    private static readonly ILoggerService SearchLogger = LoggerService.ForContext<VideoRepository>();

    /// <summary>A video found by the full-text index and how well it matched (lower is better).</summary>
    private sealed class SearchRank
    {
        public int Id { get; set; }

        public double Rank { get; set; }
    }

    private static LibraryFilter SearchFilter(string? searchQuery, DownloadStatus? status) => new()
    {
        SearchText = string.IsNullOrWhiteSpace(searchQuery) ? null : searchQuery,
        Status = status
    };

    private static void LogSearchIndexFailure(Exception ex, string? searchText)
    {
        SearchLogger.LogWarning("The search index could not run the search {Search}, searching without it: {Error}",
            searchText ?? string.Empty, ex.Message);
    }

    /// <summary>The advanced filters; each runs in SQL.</summary>
    private static IQueryable<Video> ApplyAdvancedFilters(IQueryable<Video> query, LibraryFilter filter)
    {
        if (Lower(filter.Uploader) is { } uploader)
            query = query.Where(v => v.Uploader != null && v.Uploader.ToLower().Contains(uploader));

        if (filter.MinDurationSeconds is { } minSeconds)
            query = query.Where(v => v.DurationSeconds >= minSeconds);

        if (filter.MaxDurationSeconds is { } maxSeconds)
            query = query.Where(v => v.DurationSeconds <= maxSeconds);

        if (filter.MinFileSizeBytes is { } minBytes)
            query = query.Where(v => v.FileSizeBytes >= minBytes);

        if (filter.MaxFileSizeBytes is { } maxBytes)
            query = query.Where(v => v.FileSizeBytes <= maxBytes);

        // A day chosen as "after" or "before" is included
        if (filter.DownloadedAfter is { } downloadedAfter)
        {
            var from = downloadedAfter.Date;
            query = query.Where(v => v.DownloadedAt >= from);
        }

        if (filter.DownloadedBefore is { } downloadedBefore)
        {
            var until = downloadedBefore.Date.AddDays(1);
            query = query.Where(v => v.DownloadedAt < until);
        }

        if (filter.UploadedAfter is { } uploadedAfter)
        {
            var from = uploadedAfter.Date;
            query = query.Where(v => v.UploadDate >= from);
        }

        if (filter.UploadedBefore is { } uploadedBefore)
        {
            var until = uploadedBefore.Date.AddDays(1);
            query = query.Where(v => v.UploadDate < until);
        }

        if (Lower(filter.Quality) is { } quality)
            query = query.Where(v => v.Quality != null && v.Quality.ToLower().Contains(quality));

        if (Lower(filter.Format) is { } format)
            query = query.Where(v => v.Format != null && v.Format.ToLower().Contains(format));

        return query;
    }

    /// <summary>
    /// The videos that match the search box, and how to order them by relevance when there is a word to rank by.
    /// </summary>
    private static async Task<(IQueryable<Video> Query, Func<IQueryable<Video>, IQueryable<Video>>? Relevance)> ApplySearchAsync(
        MakeItOfflineDbContext context, IQueryable<Video> query, string? searchText, bool useSearchIndex)
    {
        var search = LibrarySearchQuery.Parse(searchText);
        if (search.IsEmpty)
            return (query, null);

        // Tags are not in the full-text index: they are matched through the join, by whole name, ignoring case
        foreach (var tag in search.Tags.Select(t => t.ToLower()))
            query = query.Where(v => v.Tags.Any(t => t.Name.ToLower() == tag));

        foreach (var tag in search.ExcludedTags.Select(t => t.ToLower()))
            query = query.Where(v => !v.Tags.Any(t => t.Name.ToLower() == tag));

        if (useSearchIndex && !search.NeedsLikeSearch && await LibraryIndexSetup.IsSearchIndexReadyAsync(context))
            return ApplyIndexSearch(context, query, search);

        return ApplyLikeSearch(query, search);
    }

    /// <summary>The longest a regex search reads videos; what is not read by then is left out, and a warning is logged.</summary>
    private static readonly TimeSpan PatternScanLimit = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The <c>re:/pattern/</c> part of a search. SQLite's full-text index cannot run regular expressions, so the videos
    /// the rest of the filter keeps are read (title, uploader and description only) and checked one by one, with a time
    /// limit for each match and for the whole read. Library queries run off the UI thread.
    /// </summary>
    private static async Task<IQueryable<Video>> ApplyPatternsAsync(IQueryable<Video> query, string? searchText)
    {
        var search = LibrarySearchQuery.Parse(searchText);
        if (search.Patterns.Count == 0)
            return query;

        var watch = Stopwatch.StartNew();
        var matched = new List<int>();
        var read = 0;
        var stopped = false;
        var rows = query.Select(v => new { v.Id, v.Title, v.Uploader, v.Description });
        await foreach (var row in rows.AsAsyncEnumerable())
        {
            read++;
            if (search.MatchesPatterns(row.Title, row.Uploader, row.Description))
                matched.Add(row.Id);

            if (watch.Elapsed > PatternScanLimit)
            {
                stopped = true;
                break;
            }
        }

        if (stopped)
            SearchLogger.LogWarning("Regex search stopped after {Seconds} s: {Read} videos read, {Matched} matched",
                PatternScanLimit.TotalSeconds, read, matched.Count);
        else
            SearchLogger.LogDebug("Regex search read {Read} videos in {Milliseconds} ms, {Matched} matched",
                read, watch.ElapsedMilliseconds, matched.Count);

        return query.Where(v => matched.Contains(v.Id));
    }

    // Older scans could attach a file in another channel's folder by a partial title match.
    // Filter before ranking and paging so the count and every page agree. Keep the original link
    // accessible in All Videos, where the user can inspect it even if the drive is offline.
    private static async Task<IQueryable<Video>> ExcludeForeignFilesAsync(
        MakeItOfflineDbContext context, IQueryable<Video> query)
    {
        var folders = await ChannelFileFolders.LoadAsync(context);
        var candidates = query.Where(v => v.ChannelId != null && v.FilePath != null && v.FilePath != "" &&
                string.IsNullOrEmpty(v.InfoJsonPath))
            .Select(v => new { v.Id, ChannelId = v.ChannelId!.Value, Path = v.FilePath!, v.Url });
        var excluded = new List<int>();
        await foreach (var video in candidates.AsAsyncEnumerable())
        {
            if (folders.HasConflictingLink(video.Path, video.ChannelId, video.Url))
                excluded.Add(video.Id);
        }

        return excluded.Count == 0 ? query : query.Where(v => !excluded.Contains(v.Id));
    }

    private static (IQueryable<Video>, Func<IQueryable<Video>, IQueryable<Video>>?) ApplyIndexSearch(
        MakeItOfflineDbContext context, IQueryable<Video> query, LibrarySearchQuery search)
    {
        Func<IQueryable<Video>, IQueryable<Video>>? relevance = null;
        if (search.MatchExpression is { } match)
        {
            var found = context.Database.SqlQuery<int>(
                $"SELECT rowid AS Value FROM videos_fts WHERE videos_fts MATCH {match}");
            query = query.Where(v => found.Contains(v.Id));

            relevance = videos =>
            {
                // A match counts 10 in the title, 5 in the uploader and 1 in the description
                var ranks = context.Database.SqlQuery<SearchRank>(
                    $"SELECT rowid AS Id, bm25(videos_fts, 10.0, 1.0, 5.0) AS Rank FROM videos_fts WHERE videos_fts MATCH {match}");
                return videos
                    .Join(ranks, v => v.Id, r => r.Id, (v, r) => new { Video = v, r.Rank })
                    .OrderBy(x => x.Rank)
                    .ThenBy(x => x.Video.Id)
                    .Select(x => x.Video);
            };
        }

        if (search.ExcludeExpression is { } exclude)
        {
            var left = context.Database.SqlQuery<int>(
                $"SELECT rowid AS Value FROM videos_fts WHERE videos_fts MATCH {exclude}");
            query = query.Where(v => !left.Contains(v.Id));
        }

        return (query, relevance);
    }

    private static (IQueryable<Video>, Func<IQueryable<Video>, IQueryable<Video>>?) ApplyLikeSearch(
        IQueryable<Video> query, LibrarySearchQuery search)
    {
        foreach (var group in search.Groups)
            query = query.Where(group.Select(Contains).Aggregate(Or));

        foreach (var term in search.Excluded)
            query = query.Where(Not(Contains(term)));

        if (search.Groups.Count == 0)
            return (query, null);

        // Without the index there is no score: matches in the title come first, then in the uploader
        var first = search.Groups[0][0].Text.ToLower();
        return (query, videos => videos
            .OrderByDescending(v => v.Title.ToLower().Contains(first))
            .ThenByDescending(v => v.Uploader != null && v.Uploader.ToLower().Contains(first))
            .ThenByDescending(v => v.DownloadedAt.HasValue)
            .ThenByDescending(v => v.DownloadedAt)
            .ThenBy(v => v.Id));
    }

    /// <summary>
    /// One page in relevance order: the ids are read in that order first, then those videos with their channel and tags.
    /// </summary>
    private static async Task<IReadOnlyList<Video>> GetRankedPageAsync(
        MakeItOfflineDbContext context, IQueryable<Video> ranked, int skip, int take)
    {
        var ids = await ranked.Select(v => v.Id).Skip(skip).Take(take).ToListAsync();
        var videos = await context.Videos
            .AsNoTracking()
            .Include(v => v.Channel)
            .Include(v => v.Tags)
            .Where(v => ids.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id);

        var page = ids.Where(videos.ContainsKey).Select(id => videos[id]).ToList();
        await AddWatchStatesAsync(context, page);
        return page;
    }

    /// <summary>The term's text found in its field, ignoring case.</summary>
    private static Expression<Func<Video, bool>> Contains(SearchTerm term)
    {
        var text = term.Text.ToLower();
        return term.Field switch
        {
            SearchField.Title => v => v.Title.ToLower().Contains(text),
            SearchField.Description => v => v.Description != null && v.Description.ToLower().Contains(text),
            SearchField.Uploader => v => v.Uploader != null && v.Uploader.ToLower().Contains(text),
            _ => v => v.Title.ToLower().Contains(text)
                      || (v.Description != null && v.Description.ToLower().Contains(text))
                      || (v.Uploader != null && v.Uploader.ToLower().Contains(text))
        };
    }

    private static Expression<Func<Video, bool>> Or(Expression<Func<Video, bool>> left, Expression<Func<Video, bool>> right)
    {
        var body = new ReplaceParameter(right.Parameters[0], left.Parameters[0]).Visit(right.Body);
        return Expression.Lambda<Func<Video, bool>>(Expression.OrElse(left.Body, body), left.Parameters);
    }

    private static Expression<Func<Video, bool>> Not(Expression<Func<Video, bool>> predicate) =>
        Expression.Lambda<Func<Video, bool>>(Expression.Not(predicate.Body), predicate.Parameters);

    private static string? Lower(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim().ToLower();

    private sealed class ReplaceParameter(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
