using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

public sealed record DatabaseIntegrityReport(
    bool IsHealthy,
    IReadOnlyList<string> IntegrityMessages,
    int ForeignKeyIssues,
    int OrphanedLinks,
    long DatabaseBytes,
    long ReclaimableBytes,
    long ElapsedMilliseconds);

public sealed record DatabaseTidyResult(
    int OrphanedRowsRemoved,
    long BytesBefore,
    long BytesAfter,
    long BytesReclaimed,
    long ElapsedMilliseconds);

/// <summary>
/// User-run SQLite database health check, orphan link cleanup, VACUUM compaction and query planner optimization
/// (Settings → Library &amp; storage → Database maintenance).
/// </summary>
public sealed class DatabaseMaintenanceService
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;

    public DatabaseMaintenanceService(
        IDbContextFactory<MakeItOfflineDbContext> contextFactory,
        ILoggerService? logger = null)
    {
        _contextFactory = contextFactory;
        _logger = logger ?? LoggerService.ForContext<DatabaseMaintenanceService>();
    }

    public async Task<DatabaseIntegrityReport> CheckIntegrityAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        _logger.LogInformation("Database integrity check started");

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        await context.Database.OpenConnectionAsync(cancellationToken);
        var conn = context.Database.GetDbConnection();

        var messages = await QueryStringsAsync(conn, "PRAGMA integrity_check;", cancellationToken);
        var fkIssues = await CountRowsAsync(conn, "PRAGMA foreign_key_check;", cancellationToken);
        var existingTables = await GetExistingTablesAsync(conn, cancellationToken);
        var orphans = await CountOrphanedLinksAsync(conn, existingTables, cancellationToken);

        var pageSize = await QueryLongAsync(conn, "PRAGMA page_size;", cancellationToken);
        var pageCount = await QueryLongAsync(conn, "PRAGMA page_count;", cancellationToken);
        var freelistCount = await QueryLongAsync(conn, "PRAGMA freelist_count;", cancellationToken);

        var dbBytes = pageSize * pageCount;
        var reclaimableBytes = pageSize * freelistCount;
        var integrityOk = messages.Count == 1 && string.Equals(messages[0], "ok", StringComparison.OrdinalIgnoreCase);
        var isHealthy = integrityOk && fkIssues == 0 && orphans == 0;

        sw.Stop();
        _logger.LogInformation(
            "Database integrity check completed: IsHealthy={IsHealthy}, IntegrityMessages={MessageCount}, ForeignKeyIssues={FkIssues}, OrphanedLinks={Orphans}, DatabaseBytes={DbBytes}, ReclaimableBytes={ReclaimableBytes}, ElapsedMs={ElapsedMs}",
            isHealthy, messages.Count, fkIssues, orphans, dbBytes, reclaimableBytes, sw.ElapsedMilliseconds);

        return new DatabaseIntegrityReport(
            IsHealthy: isHealthy,
            IntegrityMessages: messages,
            ForeignKeyIssues: fkIssues,
            OrphanedLinks: orphans,
            DatabaseBytes: dbBytes,
            ReclaimableBytes: reclaimableBytes,
            ElapsedMilliseconds: sw.ElapsedMilliseconds);
    }

    public async Task<DatabaseTidyResult> TidyAndVacuumAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        _logger.LogInformation("Database tidy & vacuum started");

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        await context.Database.OpenConnectionAsync(cancellationToken);
        var conn = context.Database.GetDbConnection();

        var pageSizeBefore = await QueryLongAsync(conn, "PRAGMA page_size;", cancellationToken);
        var pageCountBefore = await QueryLongAsync(conn, "PRAGMA page_count;", cancellationToken);
        var bytesBefore = pageSizeBefore * pageCountBefore;

        var existingTables = await GetExistingTablesAsync(conn, cancellationToken);
        var removed = await CleanOrphanedLinksAsync(conn, existingTables, cancellationToken)
                      + await RepairForeignKeysAsync(conn, cancellationToken);

        // Checkpoint WAL if enabled, then VACUUM (must run outside any transaction) and refresh planner statistics.
        await ExecuteNonQueryAsync(conn, "PRAGMA wal_checkpoint(TRUNCATE);", cancellationToken);
        await ExecuteNonQueryAsync(conn, "VACUUM;", cancellationToken);
        await ExecuteNonQueryAsync(conn, "PRAGMA optimize;", cancellationToken);

        var pageSizeAfter = await QueryLongAsync(conn, "PRAGMA page_size;", cancellationToken);
        var pageCountAfter = await QueryLongAsync(conn, "PRAGMA page_count;", cancellationToken);
        var bytesAfter = pageSizeAfter * pageCountAfter;
        var reclaimed = Math.Max(0L, bytesBefore - bytesAfter);

        sw.Stop();
        _logger.LogInformation(
            "Database tidy & vacuum completed: OrphanedRowsRemoved={Removed}, BytesBefore={BytesBefore}, BytesAfter={BytesAfter}, BytesReclaimed={Reclaimed}, ElapsedMs={ElapsedMs}",
            removed, bytesBefore, bytesAfter, reclaimed, sw.ElapsedMilliseconds);

        return new DatabaseTidyResult(
            OrphanedRowsRemoved: removed,
            BytesBefore: bytesBefore,
            BytesAfter: bytesAfter,
            BytesReclaimed: reclaimed,
            ElapsedMilliseconds: sw.ElapsedMilliseconds);
    }

    private static async Task<HashSet<string>> GetExistingTablesAsync(DbConnection conn, CancellationToken ct)
    {
        var tables = await QueryStringsAsync(conn, "SELECT name FROM sqlite_master WHERE type = 'table';", ct);
        return new HashSet<string>(tables, StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<int> CountOrphanedLinksAsync(
        DbConnection conn,
        HashSet<string> tables,
        CancellationToken ct)
    {
        var total = 0;

        if (tables.Contains("Videos") && tables.Contains("Channels"))
        {
            total += (int)await QueryLongAsync(conn,
                "SELECT COUNT(*) FROM Videos WHERE ChannelId IS NOT NULL AND ChannelId NOT IN (SELECT Id FROM Channels);", ct);
        }

        if (tables.Contains("Videos") && tables.Contains("Folders"))
        {
            total += (int)await QueryLongAsync(conn,
                "SELECT COUNT(*) FROM Videos WHERE FolderId IS NOT NULL AND FolderId NOT IN (SELECT Id FROM Folders);", ct);
        }

        if (tables.Contains("PlaylistVideos") && tables.Contains("Playlists") && tables.Contains("Videos"))
        {
            total += (int)await QueryLongAsync(conn,
                "SELECT COUNT(*) FROM PlaylistVideos WHERE PlaylistId NOT IN (SELECT Id FROM Playlists) OR VideoId NOT IN (SELECT Id FROM Videos);", ct);
        }

        if (tables.Contains("VideoTag") && tables.Contains("Tags") && tables.Contains("Videos"))
        {
            total += (int)await QueryLongAsync(conn,
                "SELECT COUNT(*) FROM VideoTag WHERE TagId NOT IN (SELECT Id FROM Tags) OR VideoId NOT IN (SELECT Id FROM Videos);", ct);
        }

        if (tables.Contains("CollectionVideo") && tables.Contains("Collections") && tables.Contains("Videos"))
        {
            total += (int)await QueryLongAsync(conn,
                "SELECT COUNT(*) FROM CollectionVideo WHERE CollectionId NOT IN (SELECT Id FROM Collections) OR VideoId NOT IN (SELECT Id FROM Videos);", ct);
        }

        return total;
    }

    private static async Task<int> CleanOrphanedLinksAsync(
        DbConnection conn,
        HashSet<string> tables,
        CancellationToken ct)
    {
        var removed = 0;

        if (tables.Contains("Videos") && tables.Contains("Channels"))
        {
            removed += await ExecuteNonQueryAsync(conn,
                "UPDATE Videos SET ChannelId = NULL WHERE ChannelId IS NOT NULL AND ChannelId NOT IN (SELECT Id FROM Channels);", ct);
        }

        if (tables.Contains("Videos") && tables.Contains("Folders"))
        {
            removed += await ExecuteNonQueryAsync(conn,
                "UPDATE Videos SET FolderId = NULL WHERE FolderId IS NOT NULL AND FolderId NOT IN (SELECT Id FROM Folders);", ct);
        }

        if (tables.Contains("PlaylistVideos") && tables.Contains("Playlists") && tables.Contains("Videos"))
        {
            removed += await ExecuteNonQueryAsync(conn,
                "DELETE FROM PlaylistVideos WHERE PlaylistId NOT IN (SELECT Id FROM Playlists) OR VideoId NOT IN (SELECT Id FROM Videos);", ct);
        }

        if (tables.Contains("VideoTag") && tables.Contains("Tags") && tables.Contains("Videos"))
        {
            removed += await ExecuteNonQueryAsync(conn,
                "DELETE FROM VideoTag WHERE TagId NOT IN (SELECT Id FROM Tags) OR VideoId NOT IN (SELECT Id FROM Videos);", ct);
        }

        if (tables.Contains("CollectionVideo") && tables.Contains("Collections") && tables.Contains("Videos"))
        {
            removed += await ExecuteNonQueryAsync(conn,
                "DELETE FROM CollectionVideo WHERE CollectionId NOT IN (SELECT Id FROM Collections) OR VideoId NOT IN (SELECT Id FROM Videos);", ct);
        }

        return removed;
    }

    /// <summary>
    /// Repairs every reference PRAGMA foreign_key_check reports, in whatever table: what removing the row it
    /// points to would have done. The row goes when it belongs to that one (ON DELETE CASCADE) or its column may not be
    /// empty; else the column is emptied.
    /// </summary>
    private static async Task<int> RepairForeignKeysAsync(DbConnection conn, CancellationToken ct)
    {
        var broken = new List<(string Table, long RowId, long Key)>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA foreign_key_check;";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (!reader.IsDBNull(1))
                    broken.Add((reader.GetString(0), reader.GetInt64(1), reader.GetInt64(3)));
            }
        }

        var repaired = 0;
        foreach (var group in broken.GroupBy(b => (b.Table, b.Key)))
        {
            var table = group.Key.Table.Replace("\"", "\"\"");
            var columns = await QueryStringsAsync(conn,
                $"SELECT \"from\" FROM pragma_foreign_key_list('{group.Key.Table.Replace("'", "''")}') WHERE id = {group.Key.Key};", ct);
            var required = await QueryStringsAsync(conn,
                $"SELECT name FROM pragma_table_info('{group.Key.Table.Replace("'", "''")}') WHERE \"notnull\" = 1 OR pk > 0;", ct);
            var rule = await QueryStringsAsync(conn,
                $"SELECT DISTINCT on_delete FROM pragma_foreign_key_list('{group.Key.Table.Replace("'", "''")}') WHERE id = {group.Key.Key};", ct);
            var repair = rule.Contains("CASCADE", StringComparer.OrdinalIgnoreCase) || columns.Any(c => required.Contains(c, StringComparer.OrdinalIgnoreCase))
                ? $"DELETE FROM \"{table}\" WHERE rowid = "
                : $"UPDATE \"{table}\" SET {string.Join(", ", columns.Select(c => $"\"{c}\" = NULL"))} WHERE rowid = ";
            foreach (var (_, rowId, _) in group)
                repaired += await ExecuteNonQueryAsync(conn, repair + rowId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ";", ct);
        }

        return repaired;
    }

    private static async Task<List<string>> QueryStringsAsync(DbConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var results = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (!reader.IsDBNull(0))
                results.Add(Convert.ToString(reader.GetValue(0)) ?? string.Empty);
        }

        return results;
    }

    private static async Task<int> CountRowsAsync(DbConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var count = 0;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            count++;
        return count;
    }

    private static async Task<long> QueryLongAsync(DbConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var value = await cmd.ExecuteScalarAsync(ct);
        return value is null or DBNull ? 0L : Convert.ToInt64(value);
    }

    private static async Task<int> ExecuteNonQueryAsync(DbConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteNonQueryAsync(ct);
    }
}
