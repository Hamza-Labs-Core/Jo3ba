using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Search;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using LibraryFilter = MakeItOffline.Avalonia.Models.LibraryFilter;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// The Library's search box and advanced filters. Search uses the full-text indexes when they are built, and LIKE
/// before that and if an index fails.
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
        if (filter.IsDownloaded is { } downloaded)
        {
            query = downloaded
                ? query.Where(v => v.FileRemovedAt == null && (v.Status == DownloadStatus.Complete || !string.IsNullOrEmpty(v.FilePath)))
                : query.Where(v => v.FileRemovedAt != null || (v.Status != DownloadStatus.Complete && string.IsNullOrEmpty(v.FilePath)));
        }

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
        MakeItOfflineDbContext context, IQueryable<Video> query, string? searchText, bool useSearchIndex,
        SearchFields searchIn = SearchFields.Default)
    {
        if (await ApplyLinkSearchAsync(context, query, searchText) is { } linked)
            return (linked, null);

        var search = LibrarySearchQuery.Parse(searchText, searchIn);
        if (search.IsEmpty)
            return (query, null);

        // Tags are not in the full-text index: they are matched through the join, by whole name, ignoring case
        foreach (var tag in search.Tags.Select(t => t.ToLowerInvariant()))
            query = query.Where(v => v.Tags.Any(t => t.Name.ToLower() == tag));

        foreach (var tag in search.ExcludedTags.Select(t => t.ToLowerInvariant()))
            query = query.Where(v => !v.Tags.Any(t => t.Name.ToLower() == tag));

        return useSearchIndex && await LibraryIndexSetup.IsSearchIndexReadyAsync(context)
            && (!search.UsesComments || await LibraryIndexSetup.IsCommentsSearchIndexReadyAsync(context))
            ? await ApplyIndexSearchAsync(context, query, search)
            : ApplyLikeSearch(context, query, search);
    }

    /// <summary>
    /// The search with the full-text indexes: each group of words is matched on its own, by <see cref="MatchesAnyAsync"/>.
    /// Videos with every word at the start of one of their words come first, ranked; those with a word only inside
    /// another word, or only in their comments, come after them.
    /// </summary>
    private static async Task<(IQueryable<Video>, Func<IQueryable<Video>, IQueryable<Video>>?)> ApplyIndexSearchAsync(
        MakeItOfflineDbContext context, IQueryable<Video> query, LibrarySearchQuery search)
    {
        foreach (var group in search.Groups)
            query = query.Where(await MatchesAnyAsync(context, search, group));
        if (search.Excluded.Count > 0)
            query = query.Where(Not(await MatchesAnyAsync(context, search, search.Excluded)));

        var rankBy = search.Groups
            .Where(group => search.CommentExpression(group) == null)
            .Select(group => (Main: search.MainExpression(group), group.Count))
            .Where(g => g.Main != null)
            .Select(g => g.Count > 1 ? "(" + g.Main + ")" : g.Main!)
            .ToList();
        if (rankBy.Count == 0)
            return (query, null);

        var match = string.Join(" AND ", rankBy);
        var first = search.Groups[0][0].Text.ToLowerInvariant();
        return (query, videos =>
        {
            // A match counts 10 in the title, 5 in the uploader and 1 in the description. The LIMIT makes the database
            // rank once and look the videos up in the result, instead of asking the index again for every video
            var ranks = context.Database.SqlQuery<SearchRank>(
                $"SELECT rowid AS Id, bm25(videos_fts, 10.0, 1.0, 5.0) AS Rank FROM videos_fts WHERE videos_fts MATCH {match} LIMIT -1");
            return videos
                .GroupJoin(ranks, v => v.Id, r => r.Id, (v, r) => new { Video = v, Ranks = r })
                .SelectMany(x => x.Ranks.DefaultIfEmpty(), (x, r) => new { x.Video, Rank = (double?)r!.Rank })
                .OrderBy(x => x.Rank ?? 0.0)
                .ThenByDescending(x => x.Video.Title.ToLower().Contains(first))
                .ThenBy(x => x.Video.Id)
                .Select(x => x.Video);
        }
        );
    }

    /// <summary>
    /// The videos that have one of the words (SE1). A word is found anywhere in the text, like in Tartube, by the
    /// three-letter index; quoted words are found as whole words, by the word index. One or two letters are too short
    /// for the three-letter index: they are looked up as the start of its pieces, and what has too many or none in the
    /// text itself, with word starts so that accents do not matter there.
    /// </summary>
    private static async Task<Expression<Func<Video, bool>>> MatchesAnyAsync(
        MakeItOfflineDbContext context, LibrarySearchQuery search, IReadOnlyList<SearchTerm> terms)
    {
        var words = new List<string>();
        var inside = new List<string>();
        var found = new List<IQueryable<int>>();
        foreach (var term in terms)
        {
            var fields = search.FieldsOf(term.Field);
            if (fields.HasFlag(SearchFields.Titles))
                found.Add(context.Videos.Where(HasOtherTitle(term.Text)).Select(v => v.Id));
            if (search.MainExpression([term]) is { } word)
            {
                if (!term.SearchesInside || !term.IsOneWord || term.IsShort)
                    words.Add(word);

                if (term.SearchesInside && !term.IsShort)
                    inside.Add(search.InsideExpression(term)!);
                else if (term.SearchesInside && await PiecesOfAsync(context, term) is { } pieces)
                    inside.AddRange(pieces.Count > 0 ? [search.InsideExpression(term, pieces)!] : []);
                else if (term.SearchesInside)
                    found.Add(context.Videos.Where(Contains(term.Text, fields)).Select(v => v.Id));
            }

            if (search.CommentExpression([term]) is { } comment)
            {
                // Comments have no three-letter index, so their text is read
                found.Add(CommentsMatching(context, comment));
                if (term.SearchesInside)
                    found.Add(CommentsContaining(context, term.Text));
            }
        }

        if (words.Count > 0)
            found.Add(VideosMatching(context, string.Join(" OR ", words)));
        if (inside.Count > 0)
        {
            var anywhere = string.Join(" OR ", inside);
            found.Add(context.Database.SqlQuery<int>($"SELECT rowid AS Value FROM videos_trigrams WHERE videos_trigrams MATCH {anywhere}"));
        }

        if (found.Count == 0)
            return v => false;

        // One list of ids, made once. With an OR in the filter instead, the ranks would be read again for every video
        var ids = found.Aggregate((a, b) => a.Concat(b));
        return v => ids.Contains(v.Id);
    }

    /// <summary>The most pieces of the three-letter index one short text is looked up with; more are slower than reading.</summary>
    private const int MaxPieces = 500;

    /// <summary>
    /// The pieces to look a text of one or two letters up with; null when the text itself is read: for one letter that
    /// is not Chinese or Japanese (too many pieces), signs, and a text no piece starts with.
    /// </summary>
    private static async Task<IReadOnlyList<string>?> PiecesOfAsync(MakeItOfflineDbContext context, SearchTerm term)
    {
        if (term.IsCjk)
            return await PiecesStartingWithAsync(context, term.Text);
        if (term.Text.Length != 2 || !term.IsOneWord)
            return null;

        // The index holds small letters, most of them without their accents
        var lower = term.Text.ToLowerInvariant();
        var pieces = await PiecesStartingWithAsync(context, lower);
        if (pieces is { Count: 0 })
            pieces = await PiecesStartingWithAsync(context, new string(lower.Normalize(NormalizationForm.FormD)
                .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()));
        return pieces is { Count: > 0 } ? pieces : null;
    }

    /// <summary>The pieces of the three-letter index that start with a text of one or two letters; null when there are too many.</summary>
    private static async Task<IReadOnlyList<string>?> PiecesStartingWithAsync(MakeItOfflineDbContext context, string text)
    {
        var pieces = new List<string>();
        await context.Database.OpenConnectionAsync();
        try
        {
            await using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT term FROM videos_trigrams_vocab WHERE term >= $from LIMIT 1";
            var from = new SqliteParameter("$from", text);
            command.Parameters.Add(from);
            while (await command.ExecuteScalarAsync() is string piece && piece.StartsWith(text, StringComparison.Ordinal))
            {
                if (pieces.Count == MaxPieces)
                    return null;
                pieces.Add(piece);

                // The next different piece, without going through every place this one is found
                from.Value = piece + "\u0001";
            }
        }
        finally
        {
            await context.Database.CloseConnectionAsync();
        }

        return pieces;
    }

    private static IQueryable<int> VideosMatching(MakeItOfflineDbContext context, string match) =>
        context.Database.SqlQuery<int>($"SELECT rowid AS Value FROM videos_fts WHERE videos_fts MATCH {match}");

    private static IQueryable<int> CommentsMatching(MakeItOfflineDbContext context, string match) =>
        context.Database.SqlQuery<int>($"SELECT rowid AS Value FROM video_comments_fts WHERE video_comments_fts MATCH {match}");

    private static IQueryable<int> CommentsContaining(MakeItOfflineDbContext context, string text)
    {
        var lower = text.ToLowerInvariant();
        return context.VideoCommentTexts.Where(c => c.Text.ToLower().Contains(lower)).Select(c => c.VideoId);
    }

    /// <summary>The longest a regex search reads videos; what is not read by then is left out, and the Library says so.</summary>
    internal static readonly TimeSpan DefaultPatternScanLimit = TimeSpan.FromSeconds(10);

    /// <summary><see cref="DefaultPatternScanLimit"/>, unless a test sets another.</summary>
    internal TimeSpan PatternScanLimit { get; init; } = DefaultPatternScanLimit;

    /// <summary>The searches whose regex ran out of time the last time they were run.</summary>
    private readonly ConcurrentDictionary<string, bool> _stoppedSearches = new(StringComparer.Ordinal);

    public bool WasSearchStopped(string? searchText) => searchText != null && _stoppedSearches.ContainsKey(searchText);

    private void RememberStopped(string? searchText, bool stopped)
    {
        if (string.IsNullOrWhiteSpace(searchText))
            return;
        if (stopped)
            _stoppedSearches[searchText] = true;
        else
            _stoppedSearches.TryRemove(searchText, out _);
    }

    /// <summary>
    /// The <c>re:/pattern/</c> part of a search. SQLite's full-text index cannot run regular expressions, so the videos
    /// the rest of the filter keeps are read (title, uploader and description only) and checked one by one, with a time
    /// limit for each match and for the whole read. Library queries run off the UI thread.
    /// </summary>
    private static async Task<(IQueryable<Video> Query, bool Stopped)> ApplyPatternsAsync(MakeItOfflineDbContext context, IQueryable<Video> query,
        string? searchText, SearchFields searchIn, TimeSpan limit)
    {
        var search = LibrarySearchQuery.Parse(searchText, searchIn);
        if (search.Patterns.Count == 0)
            return (query, false);

        var watch = Stopwatch.StartNew();
        var matched = new List<int>();
        var read = 0;
        var stopped = false;
        // The comments' text is read only when a pattern looks in comments
        var withComments = search.UsesComments;
        var rows = query.Select(v => new
        {
            v.Id,
            v.Title,
            v.Uploader,
            v.Description,
            Comments = withComments ? context.VideoCommentTexts.Where(c => c.VideoId == v.Id).Select(c => c.Text).FirstOrDefault() : null
        });
        await foreach (var row in rows.AsAsyncEnumerable())
        {
            read++;
            if (search.MatchesPatterns(row.Title, row.Uploader, row.Description, row.Comments))
                matched.Add(row.Id);

            if (watch.Elapsed > limit)
            {
                stopped = true;
                break;
            }
        }

        if (stopped)
            SearchLogger.LogWarning("Regex search stopped after {Seconds} s: {Read} videos read, {Matched} matched",
                limit.TotalSeconds, read, matched.Count);
        else
            SearchLogger.LogDebug("Regex search read {Read} videos in {Milliseconds} ms, {Matched} matched",
                read, watch.ElapsedMilliseconds, matched.Count);

        return (query.Where(v => matched.Contains(v.Id)), stopped);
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

    private static (IQueryable<Video>, Func<IQueryable<Video>, IQueryable<Video>>?) ApplyLikeSearch(
        MakeItOfflineDbContext context, IQueryable<Video> query, LibrarySearchQuery search)
    {
        foreach (var group in search.Groups)
            query = query.Where(group.Select(t => Contains(context, search, t)).Aggregate(Or));

        foreach (var term in search.Excluded)
            query = query.Where(Not(Contains(context, search, term)));

        if (search.Groups.Count == 0)
            return (query, null);

        // Without the index there is no score: matches in the title come first, then in the uploader
        var first = search.Groups[0][0].Text.ToLowerInvariant();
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

    /// <summary>The term's text found in one of the parts it is looked for in, ignoring case.</summary>
    private static Expression<Func<Video, bool>> Contains(MakeItOfflineDbContext context, LibrarySearchQuery search, SearchTerm term)
    {
        var fields = search.FieldsOf(term.Field);
        var inVideo = Contains(term.Text, fields);
        if (!fields.HasFlag(SearchFields.Comments))
            return inVideo;

        var containing = CommentsContaining(context, term.Text);
        return Or(inVideo, v => containing.Contains(v.Id));
    }

    /// <summary>The text found in the video's other title. Few videos have one, and they have an index of their own.</summary>
    private static Expression<Func<Video, bool>> HasOtherTitle(string term)
    {
        var text = term.ToLowerInvariant();
        return v => v.OtherTitle != null && v.OtherTitle.ToLower().Contains(text);
    }

    /// <summary>
    /// The videos a pasted link or video ID is for; null when the text is neither. Eleven letters can also be a word, so
    /// they only count as an ID when the library has that video.
    /// </summary>
    private static async Task<IQueryable<Video>?> ApplyLinkSearchAsync(MakeItOfflineDbContext context, IQueryable<Video> query, string? searchText)
    {
        var text = searchText?.Trim() ?? string.Empty;
        if (VideoIdText().IsMatch(text))
        {
            var url = SubscriptionEntries.YouTubeWatchUrl + text;
            return await context.Videos.AnyAsync(v => v.Url == url) ? query.Where(v => v.Url == url) : null;
        }

        if (text.Any(char.IsWhiteSpace) || !LinkText().IsMatch(text))
            return null;
        var link = text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text;
        // The same video can be stored with a short link or extra parameters
        return DuplicateDetectionService.ExtractId(link) is { } id
            ? query.Where(v => v.Url == link || v.Url.Contains(id))
            : query.Where(v => v.Url == link);
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex VideoIdText();

    [GeneratedRegex(@"^(https?://|(www\.|m\.)?(youtube\.com|youtu\.be)/)\S+$", RegexOptions.IgnoreCase)]
    private static partial Regex LinkText();

    /// <summary>The text found in the video's own title, description or uploader, ignoring case.</summary>
    private static Expression<Func<Video, bool>> Contains(string term, SearchFields fields)
    {
        var text = term.ToLowerInvariant();
        var parts = new List<Expression<Func<Video, bool>>>();
        if (fields.HasFlag(SearchFields.Titles))
        {
            parts.Add(v => v.Title.ToLower().Contains(text));
            parts.Add(HasOtherTitle(term));
        }

        if (fields.HasFlag(SearchFields.Descriptions))
            parts.Add(v => v.Description != null && v.Description.ToLower().Contains(text));
        if (fields.HasFlag(SearchFields.Uploaders))
            parts.Add(v => v.Uploader != null && v.Uploader.ToLower().Contains(text));
        return parts.Count == 0 ? v => false : parts.Aggregate(Or);
    }

    private static Expression<Func<Video, bool>> Or(Expression<Func<Video, bool>> left, Expression<Func<Video, bool>> right)
    {
        var body = new ReplaceParameter(right.Parameters[0], left.Parameters[0]).Visit(right.Body);
        return Expression.Lambda<Func<Video, bool>>(Expression.OrElse(left.Body, body), left.Parameters);
    }

    private static Expression<Func<Video, bool>> Not(Expression<Func<Video, bool>> predicate) =>
        Expression.Lambda<Func<Video, bool>>(Expression.Not(predicate.Body), predicate.Parameters);

    private static string? Lower(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim().ToLowerInvariant();

    private sealed class ReplaceParameter(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
