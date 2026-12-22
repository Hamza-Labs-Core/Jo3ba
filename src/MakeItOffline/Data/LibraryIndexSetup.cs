using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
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

    /// <summary>
    /// The indexes this adds. The migrations made some of them, but databases whose tables were added by
    /// <see cref="SchemaRepair"/> may lack them.
    /// </summary>
    public static IReadOnlyList<LibraryIndex> Indexes { get; } =
    [
        // Library folders: the videos of one folder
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

    /// <summary>Whether the search index exists and is complete; until then searches use LIKE.</summary>
    public static async Task<bool> IsSearchIndexReadyAsync(MakeItOfflineDbContext context)
    {
        if (!context.Database.IsSqlite())
            return false;

        var count = await context.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'table' AND name = {SearchTable}")
            .SingleAsync()
            .ConfigureAwait(false);
        return count > 0;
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

    /// <summary>
    /// Builds the search index if it is missing, in one transaction, so that searches use it only once it is complete.
    /// </summary>
    public async Task<SearchIndexResult> BuildSearchIndexAsync()
    {
        await _context.Database.OpenConnectionAsync().ConfigureAwait(false);
        try
        {
            var connection = (SqliteConnection)_context.Database.GetDbConnection();
            if (await IsSearchIndexCompleteAsync(connection).ConfigureAwait(false))
            {
                return new SearchIndexResult(false, await CountVideosAsync(connection).ConfigureAwait(false), 0);
            }

            return await CreateSearchIndexAsync(connection).ConfigureAwait(false);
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
        _logger.LogInformation("Rebuilding the search index");
        await _context.Database.OpenConnectionAsync().ConfigureAwait(false);
        try
        {
            var connection = (SqliteConnection)_context.Database.GetDbConnection();
            if (!await HasExpectedSearchTableAsync(connection).ConfigureAwait(false))
            {
                return await CreateSearchIndexAsync(connection).ConfigureAwait(false);
            }

            var watch = Stopwatch.StartNew();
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
