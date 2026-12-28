using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data;

/// <summary>
/// An index the Library's filters need on a table that existing databases already have.
/// </summary>
public sealed record LibraryIndex(string Name, string Sql);

/// <summary>What building or rebuilding the search index did.</summary>
/// <param name="Built">Whether the index was written; false when it was already there.</param>
/// <param name="Videos">How many videos are in the index.</param>
/// <param name="ElapsedMilliseconds">How long it took.</param>
public sealed record SearchIndexResult(bool Built, int Videos, long ElapsedMilliseconds);

/// <summary>
/// Adds the indexes the Library's filters and search need, on start, after <see cref="SchemaRepair"/>. Schema repair adds
/// indexes only together with a new table, and cannot make a full-text table or triggers, so they are added here. Every
/// statement only creates what is missing, so this can run on every start.
/// </summary>
public sealed partial class LibraryIndexSetup
{
    /// <summary>The full-text index of video titles, descriptions and uploaders.</summary>
    public const string SearchTable = "videos_fts";

    /// <summary>
    /// The full-text index. Its rows are the rows of <c>Videos</c> (external content, so the text is not stored twice),
    /// accents are ignored and two- and three-letter prefixes are indexed, so that a word typed in part is found fast.
    /// If the columns or tokenizer change, make a new table under a new name, build it and drop this one.
    /// </summary>
    internal const string SearchTableSql =
        "CREATE VIRTUAL TABLE videos_fts USING fts5(Title, Description, Uploader, content='Videos', content_rowid='Id', " +
        "tokenize='unicode61 remove_diacritics 2', prefix='2 3')";

    /// <summary>Keep the index in step with <c>Videos</c>. Only a change of the indexed text writes to it.</summary>
    internal static IReadOnlyList<(string Name, string Sql)> SearchTriggers { get; } =
    [
        ("videos_fts_ai",
            "CREATE TRIGGER IF NOT EXISTS videos_fts_ai AFTER INSERT ON Videos BEGIN " +
            "INSERT INTO videos_fts(rowid, Title, Description, Uploader) VALUES (new.Id, new.Title, new.Description, new.Uploader); END"),
        ("videos_fts_ad",
            "CREATE TRIGGER IF NOT EXISTS videos_fts_ad AFTER DELETE ON Videos BEGIN " +
            "INSERT INTO videos_fts(videos_fts, rowid, Title, Description, Uploader) VALUES ('delete', old.Id, old.Title, old.Description, old.Uploader); END"),
        ("videos_fts_au",
            "CREATE TRIGGER IF NOT EXISTS videos_fts_au AFTER UPDATE OF Title, Description, Uploader ON Videos " +
            "WHEN old.Title IS NOT new.Title OR old.Description IS NOT new.Description OR old.Uploader IS NOT new.Uploader BEGIN " +
            "INSERT INTO videos_fts(videos_fts, rowid, Title, Description, Uploader) VALUES ('delete', old.Id, old.Title, old.Description, old.Uploader); " +
            "INSERT INTO videos_fts(rowid, Title, Description, Uploader) VALUES (new.Id, new.Title, new.Description, new.Uploader); END")
    ];

    /// <summary>The full-text index of the saved comments (SE4), kept apart so the videos' own index is never rebuilt for it.</summary>
    public const string CommentsSearchTable = "video_comments_fts";

    /// <summary>
    /// The comments' full-text index: its rows are the rows of <c>VideoCommentTexts</c>, by video id, with the same
    /// tokenizer and prefixes as the videos' index. If the columns or tokenizer change, it is made again on start.
    /// </summary>
    internal const string CommentsSearchTableSql =
        "CREATE VIRTUAL TABLE video_comments_fts USING fts5(Text, content='VideoCommentTexts', content_rowid='VideoId', " +
        "tokenize='unicode61 remove_diacritics 2', prefix='2 3')";

    /// <summary>Keep the comments' index in step with <c>VideoCommentTexts</c>.</summary>
    internal static IReadOnlyList<(string Name, string Sql)> CommentsSearchTriggers { get; } =
    [
        ("video_comments_fts_ai",
            "CREATE TRIGGER IF NOT EXISTS video_comments_fts_ai AFTER INSERT ON VideoCommentTexts BEGIN " +
            "INSERT INTO video_comments_fts(rowid, Text) VALUES (new.VideoId, new.Text); END"),
        ("video_comments_fts_ad",
            "CREATE TRIGGER IF NOT EXISTS video_comments_fts_ad AFTER DELETE ON VideoCommentTexts BEGIN " +
            "INSERT INTO video_comments_fts(video_comments_fts, rowid, Text) VALUES ('delete', old.VideoId, old.Text); END"),
        ("video_comments_fts_au",
            "CREATE TRIGGER IF NOT EXISTS video_comments_fts_au AFTER UPDATE OF Text ON VideoCommentTexts " +
            "WHEN old.Text IS NOT new.Text BEGIN " +
            "INSERT INTO video_comments_fts(video_comments_fts, rowid, Text) VALUES ('delete', old.VideoId, old.Text); " +
            "INSERT INTO video_comments_fts(rowid, Text) VALUES (new.VideoId, new.Text); END")
    ];

    /// <summary>The index of every three letters in a row, which finds text inside words (SE1).</summary>
    public const string TrigramTable = "videos_trigrams";

    /// <summary>
    /// The three-letter pieces that are in the index, to look up shorter texts. Made last, so it is only there once
    /// every video is in the index.
    /// </summary>
    public const string TrigramVocabulary = "videos_trigrams_vocab";

    /// <summary>
    /// The three-letter index, by video id. It holds no copy of the text, and a video can be written again or removed
    /// without knowing its old text, so it can be filled bit by bit while the library is in use. Two spaces after each
    /// text make its last letters the start of a piece too.
    /// </summary>
    internal const string TrigramTableSql =
        "CREATE VIRTUAL TABLE videos_trigrams USING fts5(Title, Description, Uploader, content='', contentless_delete=1, " +
        "tokenize='trigram remove_diacritics 1')";

    private const string TrigramVocabularySql =
        "CREATE VIRTUAL TABLE videos_trigrams_vocab USING fts5vocab('videos_trigrams', 'instance')";

    /// <summary>Keep the three-letter index in step with <c>Videos</c>.</summary>
    internal static IReadOnlyList<(string Name, string Sql)> TrigramTriggers { get; } =
    [
        ("videos_trigrams_ai",
            "CREATE TRIGGER IF NOT EXISTS videos_trigrams_ai AFTER INSERT ON Videos BEGIN " +
            "INSERT INTO videos_trigrams(rowid, Title, Description, Uploader) VALUES (new.Id, new.Title || '  ', new.Description || '  ', new.Uploader || '  '); END"),
        ("videos_trigrams_ad",
            "CREATE TRIGGER IF NOT EXISTS videos_trigrams_ad AFTER DELETE ON Videos BEGIN " +
            "DELETE FROM videos_trigrams WHERE rowid = old.Id; END"),
        ("videos_trigrams_au",
            "CREATE TRIGGER IF NOT EXISTS videos_trigrams_au AFTER UPDATE OF Title, Description, Uploader ON Videos " +
            "WHEN old.Title IS NOT new.Title OR old.Description IS NOT new.Description OR old.Uploader IS NOT new.Uploader BEGIN " +
            "DELETE FROM videos_trigrams WHERE rowid = old.Id; " +
            "INSERT INTO videos_trigrams(rowid, Title, Description, Uploader) VALUES (new.Id, new.Title || '  ', new.Description || '  ', new.Uploader || '  '); END")
    ];

    /// <summary>How many videos are put in the three-letter index at a time; other writes get their turn in between.</summary>
    private const int TrigramBatch = 500;

    /// <summary>How long a background fill waits between two batches: a blocked write tries again after 150 ms.</summary>
    private static readonly TimeSpan TrigramPause = TimeSpan.FromMilliseconds(160);

    /// <summary>
    /// The indexes this adds. The migrations made some of them, but databases whose tables were added by
    /// <see cref="SchemaRepair"/> may lack them.
    /// </summary>
    public static IReadOnlyList<LibraryIndex> Indexes { get; } =
    [
        // Library folders: the videos of one folder
        // Few videos have another title: this holds only those, for the search
        new("IX_Videos_OtherTitle", "CREATE INDEX IF NOT EXISTS \"IX_Videos_OtherTitle\" ON \"Videos\" (\"OtherTitle\") WHERE \"OtherTitle\" IS NOT NULL"),
        new("IX_Videos_FolderId", "CREATE INDEX IF NOT EXISTS \"IX_Videos_FolderId\" ON \"Videos\" (\"FolderId\")"),
        new("IX_Folders_ParentFolderId", "CREATE INDEX IF NOT EXISTS \"IX_Folders_ParentFolderId\" ON \"Folders\" (\"ParentFolderId\")"),

        // Channels and playlists in library folders
        new("IX_Channels_LibraryFolderId", "CREATE INDEX IF NOT EXISTS \"IX_Channels_LibraryFolderId\" ON \"Channels\" (\"LibraryFolderId\")"),
        new("IX_Playlists_LibraryFolderId", "CREATE INDEX IF NOT EXISTS \"IX_Playlists_LibraryFolderId\" ON \"Playlists\" (\"LibraryFolderId\")"),

        // Watched and unwatched: one history row per video
        new("IX_WatchHistories_VideoId", "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_WatchHistories_VideoId\" ON \"WatchHistories\" (\"VideoId\")"),

        // New, watch later and bookmarks: the system views and their counts
        new("IX_Videos_IsNew_NewSince", "CREATE INDEX IF NOT EXISTS \"IX_Videos_IsNew_NewSince\" ON \"Videos\" (\"IsNew\", \"NewSince\")"),
        new("IX_Videos_IsWatchLater_WatchLaterSince", "CREATE INDEX IF NOT EXISTS \"IX_Videos_IsWatchLater_WatchLaterSince\" ON \"Videos\" (\"IsWatchLater\", \"WatchLaterSince\")"),
        new("IX_Videos_IsBookmarked_BookmarkedAt", "CREATE INDEX IF NOT EXISTS \"IX_Videos_IsBookmarked_BookmarkedAt\" ON \"Videos\" (\"IsBookmarked\", \"BookmarkedAt\")"),

        // The counts read again after every check and download. Without these SQLite reads every video's whole row,
        // description included. They hold every column the count uses, also those the WHERE already decides.
        new("IX_Videos_NewByChannel", "CREATE INDEX IF NOT EXISTS \"IX_Videos_NewByChannel\" ON \"Videos\" (\"ChannelId\", \"IsNew\") WHERE \"IsNew\" AND \"ChannelId\" IS NOT NULL"),
        new("IX_Videos_Pending", "CREATE INDEX IF NOT EXISTS \"IX_Videos_Pending\" ON \"Videos\" (\"ChannelId\", \"FolderId\", \"LiveStatus\", \"Status\", \"Url\", \"FilePath\", \"DontDownload\", \"IsMissing\") WHERE NOT \"DontDownload\" AND NOT \"IsMissing\" AND (\"FilePath\" IS NULL OR \"FilePath\" = '')"),
        new("IX_Videos_DownloadedUrl", "CREATE INDEX IF NOT EXISTS \"IX_Videos_DownloadedUrl\" ON \"Videos\" (\"Url\") WHERE \"Status\" = 2 AND NOT \"IsMissing\" AND \"FilePath\" IS NOT NULL AND \"FilePath\" <> ''"),
        new("IX_Videos_SystemViews", "CREATE INDEX IF NOT EXISTS \"IX_Videos_SystemViews\" ON \"Videos\" (\"ChannelId\", \"FolderId\", \"IsNew\", \"IsWatchLater\", \"IsBookmarked\", \"IsFavorite\", \"IsMissing\", \"IsArchived\", \"IsTemporary\", \"LiveStatus\", \"ClipOfVideoId\", \"DownloadedAt\", \"FoundAt\", (" + VideoRepository.NotDownloadedSql + "))"),

        // Advanced filters: length, size and upload date
        new("IX_Videos_DurationSeconds", "CREATE INDEX IF NOT EXISTS \"IX_Videos_DurationSeconds\" ON \"Videos\" (\"DurationSeconds\")"),
        new("IX_Videos_FileSizeBytes", "CREATE INDEX IF NOT EXISTS \"IX_Videos_FileSizeBytes\" ON \"Videos\" (\"FileSizeBytes\")"),
        new("IX_Videos_UploadDate", "CREATE INDEX IF NOT EXISTS \"IX_Videos_UploadDate\" ON \"Videos\" (\"UploadDate\")"),
        new("IX_Videos_CreatedAt", "CREATE INDEX IF NOT EXISTS \"IX_Videos_CreatedAt\" ON \"Videos\" (\"CreatedAt\")"),

        // Large libraries (100k+): the default sort by download date, in the whole library and in a channel. Videos
        // that are not downloaded follow in the site's order.
        new("IX_Videos_DownloadedOrder", "CREATE INDEX IF NOT EXISTS \"IX_Videos_DownloadedOrder\" ON \"Videos\" (\"DownloadedAt\", COALESCE(\"UploadDate\", \"ListedDate\"), \"ListRank\")"),
        new("IX_Videos_ChannelId_DownloadedOrder", "CREATE INDEX IF NOT EXISTS \"IX_Videos_ChannelId_DownloadedOrder\" ON \"Videos\" (\"ChannelId\", \"DownloadedAt\", COALESCE(\"UploadDate\", \"ListedDate\"), \"ListRank\")"),

        // Sort by upload date, or about when from a check's list. Newest first needs no more (NULLs sort last in DESC);
        // oldest first keeps the videos without a date last, which the NullsLast indexes match.
        new("IX_Videos_DateOrder", "CREATE INDEX IF NOT EXISTS \"IX_Videos_DateOrder\" ON \"Videos\" (COALESCE(\"UploadDate\", \"ListedDate\"), \"ListRank\")"),
        new("IX_Videos_DateOrder_NullsLast", "CREATE INDEX IF NOT EXISTS \"IX_Videos_DateOrder_NullsLast\" ON \"Videos\" (\"UploadDate\" IS NULL AND \"ListedDate\" IS NULL, COALESCE(\"UploadDate\", \"ListedDate\"), \"ListRank\")"),
        new("IX_Videos_ChannelId_DateOrder", "CREATE INDEX IF NOT EXISTS \"IX_Videos_ChannelId_DateOrder\" ON \"Videos\" (\"ChannelId\", COALESCE(\"UploadDate\", \"ListedDate\"), \"ListRank\")"),
        new("IX_Videos_ChannelId_DateOrder_NullsLast", "CREATE INDEX IF NOT EXISTS \"IX_Videos_ChannelId_DateOrder_NullsLast\" ON \"Videos\" (\"ChannelId\", \"UploadDate\" IS NULL AND \"ListedDate\" IS NULL, COALESCE(\"UploadDate\", \"ListedDate\"), \"ListRank\")")
    ];

    /// <summary>Indexes of earlier versions that <see cref="Indexes"/> replaces.</summary>
    private static readonly string[] ReplacedIndexes =
    [
        "IX_Videos_ChannelId_DownloadedAt", "IX_Videos_UploadDate_NullsLast", "IX_Videos_ChannelId_UploadDate",
        "IX_Videos_ChannelId_UploadDate_NullsLast"
    ];

    /// <summary>
    /// Fills in <c>DurationSeconds</c> for videos written by a version that did not have it. A duration is stored as
    /// <c>[d.]hh:mm:ss[.fffffff]</c>; the hours part may hold days before a dot.
    /// </summary>
    internal static readonly string DurationBackfillSql = BuildDurationBackfillSql();

    private readonly MakeItOfflineDbContext _context;
    private readonly ILoggerService _logger;

    public LibraryIndexSetup(MakeItOfflineDbContext context)
    {
        _context = context;
        _logger = LoggerService.ForContext<LibraryIndexSetup>();
    }

    /// <summary>
    /// A library with at most this many videos is indexed on start; a larger one is indexed in the background
    /// (<see cref="BuildSearchIndexAsync"/>), so that the start is not slower.
    /// </summary>
    public int InlineSearchIndexLimit { get; init; } = 2000;

    /// <summary>After <see cref="RunAsync"/>: the search index is missing and should be built in the background.</summary>
    public bool SearchIndexPending { get; private set; }

    /// <summary>Whether the comments' search index exists; until then searches of comments use LIKE.</summary>
    public static async Task<bool> IsCommentsSearchIndexReadyAsync(MakeItOfflineDbContext context)
    {
        if (!context.Database.IsSqlite())
            return false;

        var count = await context.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'table' AND name = {CommentsSearchTable}")
            .SingleAsync()
            .ConfigureAwait(false);
        return count > 0;
    }

    /// <summary>Whether the search indexes exist and are complete; until then searches use LIKE.</summary>
    public static async Task<bool> IsSearchIndexReadyAsync(MakeItOfflineDbContext context)
    {
        if (!context.Database.IsSqlite())
            return false;

        var count = await context.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'table' AND name IN ({SearchTable}, {TrigramVocabulary})")
            .SingleAsync()
            .ConfigureAwait(false);
        return count == 2;
    }

    /// <summary>Adds what is missing and returns the names of what was added.</summary>
    public async Task<IReadOnlyList<string>> RunAsync()
    {
        var watch = Stopwatch.StartNew();
        var created = new List<string>();
        await _context.Database.OpenConnectionAsync().ConfigureAwait(false);
        try
        {
            var connection = (SqliteConnection)_context.Database.GetDbConnection();
            await BackfillDurationSecondsAsync(connection).ConfigureAwait(false);

            foreach (var index in Indexes)
            {
                if (await ExistsAsync(connection, "index", index.Name).ConfigureAwait(false))
                {
                    continue;
                }

                try
                {
                    await ExecuteAsync(connection, index.Sql).ConfigureAwait(false);
                    created.Add(index.Name);
                    _logger.LogInformation("Added to the database: index {Index}", index.Name);
                }
                catch (SqliteException ex)
                {
                    // A missing index only makes the Library slower; the app starts without it
                    _logger.LogWarning("Could not add the index {Index}: {Error}", index.Name, ex.Message);
                }
            }

            foreach (var name in ReplacedIndexes)
                await ExecuteAsync(connection, $"DROP INDEX IF EXISTS \"{name}\"").ConfigureAwait(false);

            await SetUpSearchIndexAsync(connection, created).ConfigureAwait(false);
            await SetUpTrigramIndexAsync(connection, created).ConfigureAwait(false);
            await SetUpCommentsSearchIndexAsync(connection, created).ConfigureAwait(false);
        }
        finally
        {
            await _context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }

        _logger.LogInformation("Library indexes checked in {Elapsed} ms: {Created} added, {Total} in all",
            watch.ElapsedMilliseconds, created.Count, Indexes.Count);
        return created;
    }

    /// <summary>One lock for each database file: a second build of its index would fail with "database is locked".</summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Builds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Waits until no other build of this database's search index runs; the next one may start when the result is disposed.</summary>
    private async Task<IDisposable> WaitForTurnAsync(CancellationToken cancellationToken = default)
    {
        var builds = Builds.GetOrAdd(_context.Database.GetDbConnection().DataSource, _ => new SemaphoreSlim(1, 1));
        await builds.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Turn(builds);
    }

    private sealed class Turn(SemaphoreSlim builds) : IDisposable
    {
        public void Dispose() => builds.Release();
    }

    /// <summary>
    /// Builds what is missing of the search indexes, for use in the background: the word index in one transaction, the
    /// three-letter index in batches. Searches use them only once they are complete; a build that was interrupted goes
    /// on where it stopped.
    /// </summary>
    public async Task<SearchIndexResult> BuildSearchIndexAsync(CancellationToken cancellationToken = default)
    {
        using var turn = await WaitForTurnAsync(cancellationToken).ConfigureAwait(false);
        await _context.Database.OpenConnectionAsync().ConfigureAwait(false);
        try
        {
            var watch = Stopwatch.StartNew();
            var connection = (SqliteConnection)_context.Database.GetDbConnection();
            var built = false;
            if (!await IsSearchIndexCompleteAsync(connection).ConfigureAwait(false))
            {
                await CreateSearchIndexAsync(connection).ConfigureAwait(false);
                built = true;
            }

            if (!await IsTrigramIndexCompleteAsync(connection).ConfigureAwait(false))
            {
                await CreateTrigramIndexAsync(connection, TrigramPause, cancellationToken).ConfigureAwait(false);
                built = true;
            }

            return new SearchIndexResult(built, await CountVideosAsync(connection).ConfigureAwait(false), built ? watch.ElapsedMilliseconds : 0);
        }
        finally
        {
            await _context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Builds only the word index if it is missing, which is quick; searches use LIKE until the other is there.</summary>
    public async Task BuildWordIndexAsync()
    {
        await _context.Database.OpenConnectionAsync().ConfigureAwait(false);
        try
        {
            var connection = (SqliteConnection)_context.Database.GetDbConnection();
            if (!await IsSearchIndexCompleteAsync(connection).ConfigureAwait(false))
                await CreateSearchIndexAsync(connection).ConfigureAwait(false);
        }
        finally
        {
            await _context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes the whole search index again from <c>Videos</c>, for when it is out of step (for example after videos
    /// were changed while the triggers were missing). Builds it if it is missing.
    /// </summary>
    public async Task<SearchIndexResult> RebuildSearchIndexAsync()
    {
        using var turn = await WaitForTurnAsync().ConfigureAwait(false);
        _logger.LogInformation("Rebuilding the search index");
        await _context.Database.OpenConnectionAsync().ConfigureAwait(false);
        try
        {
            var connection = (SqliteConnection)_context.Database.GetDbConnection();
            var watch = Stopwatch.StartNew();
            await DropTrigramIndexAsync(connection).ConfigureAwait(false);
            await CreateTrigramIndexAsync(connection, TrigramPause).ConfigureAwait(false);
            if (!await HasExpectedSearchTableAsync(connection).ConfigureAwait(false))
            {
                return await CreateSearchIndexAsync(connection).ConfigureAwait(false);
            }

            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync().ConfigureAwait(false);
            foreach (var trigger in SearchTriggers)
            {
                await ExecuteAsync(connection, trigger.Sql, transaction).ConfigureAwait(false);
            }

            await ExecuteAsync(connection, "INSERT INTO videos_fts(videos_fts) VALUES ('rebuild')", transaction, noTimeout: true)
                .ConfigureAwait(false);
            var videos = await CountVideosAsync(connection, transaction).ConfigureAwait(false);
            await transaction.CommitAsync().ConfigureAwait(false);

            // The comments' index too: made again if missing, refilled otherwise
            if (await HasExpectedTableAsync(connection, CommentsSearchTable, CommentsSearchTableSql).ConfigureAwait(false))
            {
                await ExecuteAsync(connection, "INSERT INTO video_comments_fts(video_comments_fts) VALUES ('rebuild')", noTimeout: true)
                    .ConfigureAwait(false);
            }
            else
            {
                await SetUpCommentsSearchIndexAsync(connection, []).ConfigureAwait(false);
            }

            _logger.LogInformation("Search index rebuilt in {Elapsed} ms: {Videos} videos", watch.ElapsedMilliseconds, videos);
            return new SearchIndexResult(true, videos, watch.ElapsedMilliseconds);
        }
        finally
        {
            await _context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    private async Task SetUpSearchIndexAsync(SqliteConnection connection, List<string> created)
    {
        try
        {
            if (await IsSearchIndexCompleteAsync(connection).ConfigureAwait(false))
            {
                return;
            }

            var videos = await CountVideosAsync(connection).ConfigureAwait(false);
            if (videos > InlineSearchIndexLimit)
            {
                SearchIndexPending = true;
                _logger.LogInformation("The search index will be built in the background for {Videos} videos", videos);
                return;
            }

            await CreateSearchIndexAsync(connection).ConfigureAwait(false);
            created.Add(SearchTable);
        }
        catch (SqliteException ex)
        {
            // Without the index, searches use LIKE as before
            _logger.LogError(ex, "Could not set up the search index: {Error}", ex.Message);
        }
    }

    private async Task SetUpTrigramIndexAsync(SqliteConnection connection, List<string> created)
    {
        try
        {
            if (await IsTrigramIndexCompleteAsync(connection).ConfigureAwait(false))
            {
                return;
            }

            var videos = await CountVideosAsync(connection).ConfigureAwait(false);
            if (videos > InlineSearchIndexLimit)
            {
                SearchIndexPending = true;
                _logger.LogInformation("The index for text inside words will be filled in the background for {Videos} videos", videos);
                return;
            }

            await CreateTrigramIndexAsync(connection, TimeSpan.Zero).ConfigureAwait(false);
            created.Add(TrigramTable);
        }
        catch (SqliteException ex)
        {
            // Without it, searches use LIKE
            _logger.LogError(ex, "Could not set up the index for text inside words: {Error}", ex.Message);
        }
    }

    /// <summary>The table is as this version makes it, with all its triggers, and every video was put in it.</summary>
    private static async Task<bool> IsTrigramIndexCompleteAsync(SqliteConnection connection) =>
        await ExistsAsync(connection, "table", TrigramVocabulary).ConfigureAwait(false)
        && await CanFillTrigramIndexAsync(connection).ConfigureAwait(false);

    private static async Task<bool> CanFillTrigramIndexAsync(SqliteConnection connection) =>
        await HasExpectedTableAsync(connection, TrigramTable, TrigramTableSql).ConfigureAwait(false)
        && await AllExistAsync(connection, TrigramTriggers).ConfigureAwait(false);

    private static async Task DropTrigramIndexAsync(SqliteConnection connection)
    {
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync().ConfigureAwait(false);
        foreach (var trigger in TrigramTriggers)
            await ExecuteAsync(connection, "DROP TRIGGER IF EXISTS " + trigger.Name, transaction).ConfigureAwait(false);
        await ExecuteAsync(connection, "DROP TABLE IF EXISTS " + TrigramVocabulary, transaction).ConfigureAwait(false);
        await ExecuteAsync(connection, "DROP TABLE IF EXISTS " + TrigramTable, transaction).ConfigureAwait(false);
        await transaction.CommitAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Puts every video that is not there yet in the three-letter index, a batch at a time. The triggers come first,
    /// so videos that are added, changed or removed meanwhile are right too.
    /// </summary>
    private async Task CreateTrigramIndexAsync(SqliteConnection connection, TimeSpan pause, CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        if (!await CanFillTrigramIndexAsync(connection).ConfigureAwait(false))
        {
            await DropTrigramIndexAsync(connection).ConfigureAwait(false);
            await using var setUp = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, TrigramTableSql, setUp).ConfigureAwait(false);
            foreach (var trigger in TrigramTriggers)
                await ExecuteAsync(connection, trigger.Sql, setUp).ConfigureAwait(false);
            await setUp.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        var last = 0L;
        while (true)
        {
            await using (var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                await using var end = connection.CreateCommand();
                end.Transaction = transaction;
                end.CommandText = "SELECT MAX(Id) FROM (SELECT Id FROM Videos WHERE Id > $last ORDER BY Id LIMIT $count)";
                end.Parameters.AddWithValue("$last", last);
                end.Parameters.AddWithValue("$count", TrigramBatch);
                if (await end.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not long until)
                {
                    await ExecuteAsync(connection, "DROP TABLE IF EXISTS " + TrigramVocabulary, transaction).ConfigureAwait(false);
                    await ExecuteAsync(connection, TrigramVocabularySql, transaction).ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }

                await using var fill = connection.CreateCommand();
                fill.Transaction = transaction;
                fill.CommandText =
                    "INSERT INTO videos_trigrams(rowid, Title, Description, Uploader) " +
                    "SELECT Id, Title || '  ', Description || '  ', Uploader || '  ' FROM Videos WHERE Id > $last AND Id <= $until " +
                    "AND Id NOT IN (SELECT id FROM videos_trigrams_docsize WHERE id > $last AND id <= $until)";
                fill.Parameters.AddWithValue("$last", last);
                fill.Parameters.AddWithValue("$until", until);
                await fill.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                last = until;
            }

            if (pause > TimeSpan.Zero)
                await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
        }

        _logger.LogInformation("Index for text inside words ready in {Elapsed} ms, database now {Size} KB",
            watch.ElapsedMilliseconds, await DatabaseSizeKbAsync(connection).ConfigureAwait(false));
    }

    /// <summary>
    /// Makes the comments' index when it is missing or was made differently, filled from <c>VideoCommentTexts</c>, in one
    /// transaction. Comments are only there once read, so this is quick on start.
    /// </summary>
    private async Task SetUpCommentsSearchIndexAsync(SqliteConnection connection, List<string> created)
    {
        try
        {
            if (!await ExistsAsync(connection, "table", "VideoCommentTexts").ConfigureAwait(false))
            {
                _logger.LogWarning("The comments' search index waits for the table VideoCommentTexts");
                return;
            }

            if (await HasExpectedTableAsync(connection, CommentsSearchTable, CommentsSearchTableSql).ConfigureAwait(false)
                && await AllExistAsync(connection, CommentsSearchTriggers).ConfigureAwait(false))
            {
                return;
            }

            var watch = Stopwatch.StartNew();
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync().ConfigureAwait(false);
            foreach (var trigger in CommentsSearchTriggers)
                await ExecuteAsync(connection, "DROP TRIGGER IF EXISTS " + trigger.Name, transaction).ConfigureAwait(false);
            await ExecuteAsync(connection, "DROP TABLE IF EXISTS " + CommentsSearchTable, transaction).ConfigureAwait(false);
            await ExecuteAsync(connection, CommentsSearchTableSql, transaction).ConfigureAwait(false);
            foreach (var trigger in CommentsSearchTriggers)
                await ExecuteAsync(connection, trigger.Sql, transaction).ConfigureAwait(false);
            await ExecuteAsync(connection, "INSERT INTO video_comments_fts(video_comments_fts) VALUES ('rebuild')", transaction, noTimeout: true)
                .ConfigureAwait(false);
            await transaction.CommitAsync().ConfigureAwait(false);
            created.Add(CommentsSearchTable);
            _logger.LogInformation("Comments' search index built in {Elapsed} ms", watch.ElapsedMilliseconds);
        }
        catch (SqliteException ex)
        {
            // Without it, searches of comments use LIKE
            _logger.LogError(ex, "Could not set up the comments' search index: {Error}", ex.Message);
        }
    }

    private static async Task<bool> AllExistAsync(SqliteConnection connection, IEnumerable<(string Name, string Sql)> triggers)
    {
        foreach (var trigger in triggers)
        {
            if (!await ExistsAsync(connection, "trigger", trigger.Name).ConfigureAwait(false))
                return false;
        }

        return true;
    }

    private static async Task<bool> HasExpectedTableAsync(SqliteConnection connection, string name, string expectedSql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = $name";
        command.Parameters.AddWithValue("$name", name);
        var sql = await command.ExecuteScalarAsync().ConfigureAwait(false) as string;
        return sql != null && Normalize(sql) == Normalize(expectedSql);
    }

    /// <summary>The table exists as this version makes it, with all its triggers.</summary>
    private async Task<bool> IsSearchIndexCompleteAsync(SqliteConnection connection)
    {
        if (!await HasExpectedSearchTableAsync(connection).ConfigureAwait(false))
        {
            return false;
        }

        foreach (var trigger in SearchTriggers)
        {
            if (!await ExistsAsync(connection, "trigger", trigger.Name).ConfigureAwait(false))
            {
                _logger.LogWarning("The search index trigger {Trigger} is missing; the index is built again", trigger.Name);
                return false;
            }
        }

        return true;
    }

    private static async Task<bool> HasExpectedSearchTableAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = $name";
        command.Parameters.AddWithValue("$name", SearchTable);
        var sql = await command.ExecuteScalarAsync().ConfigureAwait(false) as string;
        return sql != null && Normalize(sql) == Normalize(SearchTableSql);
    }

    /// <summary>Drops what is there of the index and makes it again, filled from <c>Videos</c>, in one transaction.</summary>
    private async Task<SearchIndexResult> CreateSearchIndexAsync(SqliteConnection connection)
    {
        var watch = Stopwatch.StartNew();
        _logger.LogInformation("Building the search index");
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync().ConfigureAwait(false);

        foreach (var trigger in SearchTriggers)
        {
            // The names are this class's constants
            await ExecuteAsync(connection, "DROP TRIGGER IF EXISTS " + trigger.Name, transaction).ConfigureAwait(false);
        }

        await ExecuteAsync(connection, "DROP TABLE IF EXISTS " + SearchTable, transaction).ConfigureAwait(false);
        await ExecuteAsync(connection, SearchTableSql, transaction).ConfigureAwait(false);
        foreach (var trigger in SearchTriggers)
        {
            await ExecuteAsync(connection, trigger.Sql, transaction).ConfigureAwait(false);
        }

        await ExecuteAsync(connection, "INSERT INTO videos_fts(videos_fts) VALUES ('rebuild')", transaction, noTimeout: true)
            .ConfigureAwait(false);
        var videos = await CountVideosAsync(connection, transaction).ConfigureAwait(false);
        await transaction.CommitAsync().ConfigureAwait(false);

        _logger.LogInformation("Search index built in {Elapsed} ms: {Videos} videos, database now {Size} KB",
            watch.ElapsedMilliseconds, videos, await DatabaseSizeKbAsync(connection).ConfigureAwait(false));
        return new SearchIndexResult(true, videos, watch.ElapsedMilliseconds);
    }

    private async Task BackfillDurationSecondsAsync(SqliteConnection connection)
    {
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = DurationBackfillSql;
            var filled = await command.ExecuteNonQueryAsync().ConfigureAwait(false);
            if (filled > 0)
            {
                _logger.LogInformation("Filled in the length in seconds of {Count} videos", filled);
            }
        }
        catch (SqliteException ex)
        {
            // Only the length filter is affected; it then leaves these videos out
            _logger.LogWarning("Could not fill in the length in seconds of videos: {Error}", ex.Message);
        }
    }

    private static string BuildDurationBackfillSql()
    {
        const string head = "substr(Duration, 1, instr(Duration, ':') - 1)";
        const string rest = "substr(Duration, instr(Duration, ':') + 1)";
        var hours = $"(CASE WHEN instr({head}, '.') > 0 " +
                    $"THEN CAST(substr({head}, 1, instr({head}, '.') - 1) AS INTEGER) * 24 + CAST(substr({head}, instr({head}, '.') + 1) AS INTEGER) " +
                    $"ELSE CAST({head} AS INTEGER) END)";
        return "UPDATE \"Videos\" SET \"DurationSeconds\" = " +
               $"{hours} * 3600 + CAST(substr({rest}, 1, 2) AS INTEGER) * 60 + CAST(substr({rest}, 4, 2) AS INTEGER) " +
               "WHERE \"DurationSeconds\" IS NULL AND \"Duration\" IS NOT NULL AND instr(\"Duration\", ':') > 0 AND substr(\"Duration\", 1, 1) <> '-'";
    }

    private static string Normalize(string sql) => WhitespaceRegex().Replace(sql, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    private static async Task<int> CountVideosAsync(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM Videos";
        return Convert.ToInt32(await command.ExecuteScalarAsync().ConfigureAwait(false));
    }

    private static async Task<long> DatabaseSizeKbAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT page_count * page_size / 1024 FROM pragma_page_count(), pragma_page_size()";
        return Convert.ToInt64(await command.ExecuteScalarAsync().ConfigureAwait(false));
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, SqliteTransaction? transaction = null, bool noTimeout = false)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        if (noTimeout)
        {
            // Indexing a large library takes longer than the default 30 seconds
            command.CommandTimeout = 0;
        }

        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private static async Task<bool> ExistsAsync(SqliteConnection connection, string type, string name)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = $type AND name = $name";
        command.Parameters.AddWithValue("$type", type);
        command.Parameters.AddWithValue("$name", name);
        return Convert.ToInt64(await command.ExecuteScalarAsync().ConfigureAwait(false)) > 0;
    }
}
