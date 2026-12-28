using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace MakeItOffline.Tests.Performance;

/// <summary>
/// The counts of the sidebar and of Subscriptions, which are read again after every check and download, on a library of
/// 200,000 videos with long descriptions. Timing based, so not run in CI.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class LargeLibraryCountsTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"library-counts-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            File.Delete(file);
    }

    private sealed class Recorder : DbCommandInterceptor
    {
        public List<(string Sql, List<(string Name, object? Value)> Parameters)> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add((command.CommandText, command.Parameters.Cast<DbParameter>().Select(p => (p.ParameterName, p.Value)).ToList()));
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task Counts_On200kVideos_ShouldBeQuick()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var context = new MakeItOfflineDbContext(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_path}").Options))
        {
            context.Channels.AddRange(Enumerable.Range(1, 74).Select(i => new Channel { Id = i, Name = $"Channel {i}", Url = $"https://www.youtube.com/channel/{i}", IsSubscribed = true }));
            context.Playlists.AddRange(Enumerable.Range(1, 30).Select(i => new Playlist { Id = i, Name = $"Playlist {i}", Url = $"https://www.youtube.com/playlist?list={i}", IsSubscribed = true }));
            await context.SaveChangesAsync();
        }

        await using (var connection = new SqliteConnection($"Data Source={_path}"))
        {
            await connection.OpenAsync();
            // The search indexes play no part here and take minutes to fill
            await RunAsync(connection, string.Concat(LibraryIndexSetup.TrigramTriggers.Select(t => $"DROP TRIGGER IF EXISTS {t.Name};")));
            var triggers = new List<string>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'Videos'";
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    triggers.Add(reader.GetString(0));
            }

            await RunAsync(connection, string.Concat(triggers.Select(t => $"DROP TRIGGER \"{t}\";")));
            // Channel 1 has a quarter of the videos; a fifth is not downloaded and a thirteenth is new
            await RunAsync(connection, """
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 200000)
                INSERT INTO Videos (Url, Title, Description, Status, CreatedAt, IsFavorite, IsArchived, IsNew, IsWatchLater, IsBookmarked, DownloadedAt, FilePath, ChannelId)
                SELECT 'https://www.youtube.com/watch?v=' || printf('%011d', i), 'Video ' || i, hex(zeroblob(700)), CASE WHEN i % 5 = 0 THEN 0 ELSE 2 END,
                       datetime('2026-01-01', '+' || i || ' minutes'), 0, 0, i % 13 = 0, 0, 0,
                       CASE WHEN i % 5 <> 0 THEN datetime('2026-01-01', '+' || i || ' minutes') END,
                       CASE WHEN i % 5 <> 0 THEN 'O:\Videos\' || i || '.mp4' END,
                       CASE WHEN i % 4 = 0 THEN 1 ELSE 2 + i % 73 END
                FROM n;
                INSERT INTO PlaylistVideos (PlaylistId, VideoId, Position, AddedAt)
                SELECT 1 + Id % 30, Id, Id, '2026-01-01 00:00:00' FROM Videos WHERE Id % 7 = 0;
                """);
        }

        // As the next start does: ANALYZE knows the videos then
        SqliteConnection.ClearAllPools();
        await new DatabaseService(_path).InitializeAsync();

        var recorder = new Recorder();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_path}").AddInterceptors(recorder).Options;
        var factory = new TestDbContextFactory(options);
        var videos = new VideoRepository(factory);
        var channels = new ChannelRepository(factory);

        var slow = new List<string>();
        await MeasureAsync("new by channel", videos.GetNewCountsByChannelAsync);
        await MeasureAsync("pending by channel", () => videos.GetPendingCountsAsync(playlists: false));
        await MeasureAsync("pending by playlist", () => videos.GetPendingCountsAsync(playlists: true));
        await MeasureAsync("subscription stats", () => videos.GetSubscriptionVideoStatsAsync(new DateTime(2026, 5, 1)));
        await MeasureAsync("videos by channel", channels.GetVideoCountsAsync);
        await MeasureAsync("system views", () => videos.GetSystemViewCountsAsync());
        slow.Should().BeEmpty("reading every video's whole row takes seconds");

        async Task MeasureAsync<T>(string what, Func<Task<T>> query)
        {
            recorder.Commands.Clear();
            var times = new List<long>();
            for (var i = 0; i < 3; i++)
            {
                var watch = Stopwatch.StartNew();
                await query();
                times.Add(watch.ElapsedMilliseconds);
            }

            output.WriteLine($"## {what}: {string.Join(", ", times)} ms");
            slow.AddRange(times.Min() > 1000 ? [what] : []);
            await using var connection = new SqliteConnection($"Data Source={_path}");
            await connection.OpenAsync();
            foreach (var (sql, parameters) in recorder.Commands.Take(recorder.Commands.Count / 3))
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "EXPLAIN QUERY PLAN " + sql;
                foreach (var (name, value) in parameters)
                    command.Parameters.AddWithValue(name, value);
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    output.WriteLine("    " + reader.GetString(3));
            }
        }
    }

    private static async Task RunAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 300;
        await command.ExecuteNonQueryAsync();
    }
}
