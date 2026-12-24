using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for managing database initialization and migrations
/// </summary>
public class DatabaseService : System.IDisposable
{
    private readonly MakeItOfflineDbContext _context;
    private readonly string _databasePath;
    public void Dispose() => _context.Dispose();

    public DatabaseService()
        : this(null)
    {
    }

    public DatabaseService(string? customDatabasePath)
    {
        if (string.IsNullOrWhiteSpace(customDatabasePath))
        {
            _databasePath = MakeItOfflineDbContext.DatabasePath;
            _context = new MakeItOfflineDbContext();
        }
        else
        {
            _databasePath = customDatabasePath;
            var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
                .UseSqlite(new SqliteConnectionStringBuilder { DataSource = _databasePath }.ToString())
                .Options;
            _context = new MakeItOfflineDbContext(options);
        }
    }

    /// <summary>
    /// After <see cref="InitializeAsync"/>: the library is large and its search index is still to be built, in the
    /// background (<see cref="LibraryIndexSetup.BuildSearchIndexAsync"/>). Until then searches use LIKE.
    /// </summary>
    public bool SearchIndexPending { get; private set; }

    /// <summary>
    /// Initialize the database, creating it if it doesn't exist
    /// </summary>
    public async Task InitializeAsync()
    {
        // Ensure database is created and migrations are applied
        // Use ConfigureAwait(false) to prevent deadlock when called with .Wait()
        await _context.Database.MigrateAsync().ConfigureAwait(false);

        // The migration history is incomplete, so a new database lacks parts of the model
        await new SchemaRepair(_context).AddMissingPartsAsync().ConfigureAwait(false);
        var repaired = await FileLinkRepair.RunOnceAsync(_context).ConfigureAwait(false);
        if (repaired > 0)
            LoggerService.ForContext<DatabaseService>().LogInformation("Detached {Count} incorrect partial title matches. Original links saved in RepairedFileLinks.", repaired);
        await VideoRepository.BackfillUnavailableAsync(_context).ConfigureAwait(false);
        var cleared = await WatchHistoryRepository.ClearStaleNewMarksAsync(_context).ConfigureAwait(false);
        if (cleared > 0)
            LoggerService.ForContext<DatabaseService>().LogInformation("Cleared stale New marks on {Count} played videos.", cleared);

        // Indexes on tables that existing databases already have, and the search index
        var indexSetup = new LibraryIndexSetup(_context);
        await indexSetup.RunAsync().ConfigureAwait(false);
        SearchIndexPending = indexSetup.SearchIndexPending;

        // Apply SQLite performance optimizations
        await OptimizeDatabaseAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Apply SQLite performance optimizations for large datasets
    /// </summary>
    private async Task OptimizeDatabaseAsync()
    {
        await using var connection = new SqliteConnection(_context.Database.GetConnectionString());

        await connection.OpenAsync().ConfigureAwait(false);

        // Enable Write-Ahead Logging (WAL) mode for better concurrent performance
        await using var walCommand = connection.CreateCommand();
        walCommand.CommandText = "PRAGMA journal_mode=WAL;";
        await walCommand.ExecuteNonQueryAsync().ConfigureAwait(false);

        // Increase cache size for better query performance (10MB)
        await using var cacheCommand = connection.CreateCommand();
        cacheCommand.CommandText = "PRAGMA cache_size=-10000;";
        await cacheCommand.ExecuteNonQueryAsync().ConfigureAwait(false);

        // Enable memory-mapped I/O for faster reads
        await using var mmapCommand = connection.CreateCommand();
        mmapCommand.CommandText = "PRAGMA mmap_size=268435456;";  // 256MB
        await mmapCommand.ExecuteNonQueryAsync().ConfigureAwait(false);

        // Optimize for speed over durability (safe for local desktop app)
        await using var syncCommand = connection.CreateCommand();
        syncCommand.CommandText = "PRAGMA synchronous=NORMAL;";
        await syncCommand.ExecuteNonQueryAsync().ConfigureAwait(false);

        // Analyze the tables for the query optimizer, not the search indexes' own (shadow) tables: those are large and
        // would be read whole on every start for nothing
        var tables = new System.Collections.Generic.List<string>();
        await using (var tablesCommand = connection.CreateCommand())
        {
            tablesCommand.CommandText = "SELECT name FROM pragma_table_list WHERE schema = 'main' AND type = 'table' AND name NOT LIKE 'sqlite_%'";
            await using var reader = await tablesCommand.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
                tables.Add(reader.GetString(0));
        }

        await using var analyzeCommand = connection.CreateCommand();
        analyzeCommand.CommandText = string.Concat(tables.Select(table => $"ANALYZE \"{table}\";"));
        await analyzeCommand.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Get the database file path
    /// </summary>
    public string GetDatabasePath()
    {
        return _databasePath;
    }

    /// <summary>
    /// Check if database exists
    /// </summary>
    public Task<bool> DatabaseExistsAsync()
    {
        return Task.FromResult(File.Exists(_databasePath));
    }
}
