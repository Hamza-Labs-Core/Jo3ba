using System;
using System.Collections.Generic;
using System.Data.Common;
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

namespace MakeItOffline.Tests.Data;

/// <summary>
/// The counts of the sidebar and of Subscriptions are answered from their indexes, never from the videos' whole rows.
/// SQLite uses a partial index only when the query has the same conditions, which a small change can break unnoticed.
/// Checked by the query plan, not by timing, so that it can run in CI.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class CountQueryPlanTests : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"count-plan-{Guid.NewGuid():N}.db");
    private readonly Recorder _recorder = new();
    private VideoRepository _videos = null!;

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

    public async Task InitializeAsync()
    {
        await new DatabaseService(_path).InitializeAsync();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_path}").AddInterceptors(_recorder).Options;
        await using (var context = new MakeItOfflineDbContext(options))
        {
            context.Channels.AddRange(Enumerable.Range(1, 10).Select(i => new Channel { Id = i, Name = $"Channel {i}", Url = $"https://www.youtube.com/channel/{i}", IsSubscribed = i != 10 }));
            context.Playlists.AddRange(Enumerable.Range(1, 3).Select(i => new Playlist { Id = i, Name = $"Playlist {i}", Url = $"https://www.youtube.com/playlist?list={i}", IsSubscribed = i != 3 }));
            context.Videos.AddRange(Enumerable.Range(1, 4000).Select(i => new Video
            {
                Id = i,
                Url = $"https://www.youtube.com/watch?v={i:00000000000}",
                Title = $"Video {i}",
                Description = new string('x', 500),
                ChannelId = 1 + i % 10,
                IsNew = i % 13 == 0,
                Status = i % 5 == 0 ? DownloadStatus.Queued : DownloadStatus.Complete,
                FilePath = i % 5 == 0 ? null : $"/videos/{i}.mp4",
                CreatedAt = new DateTime(2026, 1, 1).AddMinutes(i)
            }));
            context.PlaylistVideos.AddRange(Enumerable.Range(1, 4000).Where(i => i % 7 == 0).Select(i => new PlaylistVideo { PlaylistId = 1 + i % 3, VideoId = i, Position = i, Playlist = null!, Video = null! }));
            // Downloaded under another row, missing, not wanted, and live: none is pending
            context.Videos.AddRange(
                new Video { Id = 5001, Url = "https://www.youtube.com/watch?v=00000000005", Title = "Copy", Status = DownloadStatus.Complete, FilePath = "/videos/copy.mp4", ChannelId = 2 },
                new Video { Id = 5002, Url = "https://example.com/missing", Title = "Missing", IsMissing = true, ChannelId = 2 },
                new Video { Id = 5003, Url = "https://example.com/unwanted", Title = "Unwanted", DontDownload = true, ChannelId = 2 },
                new Video { Id = 5004, Url = "https://example.com/live", Title = "Live", LiveStatus = VideoLiveStatus.Live, ChannelId = 2 });
            await context.SaveChangesAsync();
        }

        // As after the next start, which tells SQLite the sizes of the tables
        await new DatabaseService(_path).InitializeAsync();
        _videos = new VideoRepository(new TestDbContextFactory(options));
        _recorder.Commands.Clear();
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            File.Delete(file);
        return Task.CompletedTask;
    }

    private async Task<string> PlanAsync(string table)
    {
        var (sql, parameters) = _recorder.Commands.First(c => c.Sql.Contains($"FROM \"{table}\"", StringComparison.Ordinal));
        await using var connection = new SqliteConnection($"Data Source={_path}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var plan = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            plan.Add(reader.GetString(3));
        return string.Join("\n", plan);
    }

    [Fact]
    public async Task NewByChannel()
    {
        var counts = await _videos.GetNewCountsByChannelAsync();

        counts.Values.Sum().Should().Be(4000 / 13);
        (await PlanAsync("Videos")).Should().Contain("COVERING INDEX IX_Videos_NewByChannel");
    }

    [Fact]
    public async Task PendingByChannel()
    {
        var counts = await _videos.GetPendingCountsAsync(playlists: false);

        // Every fifth video, in channels 1 and 6; the one downloaded under another row does not count
        counts.Should().BeEquivalentTo(new Dictionary<int, int> { [1] = 400, [6] = 399 });
        (await PlanAsync("Videos")).Should().Contain("COVERING INDEX IX_Videos_Pending").And.Contain("INDEX IX_Videos_DownloadedUrl");
    }

    [Fact]
    public async Task PendingByPlaylist()
    {
        var counts = await _videos.GetPendingCountsAsync(playlists: true);

        var expected = Enumerable.Range(1, 4000).Where(i => i % 35 == 0 && i % 3 != 2).GroupBy(i => 1 + i % 3).ToDictionary(g => g.Key, g => g.Count());
        counts.Should().BeEquivalentTo(expected);
        (await PlanAsync("PlaylistVideos")).Should().Contain("COVERING INDEX IX_Videos_Pending").And.Contain("INDEX IX_Videos_DownloadedUrl");
    }

    [Fact]
    public async Task SubscriptionStats()
    {
        var (pending, _, _) = await _videos.GetSubscriptionVideoStatsAsync(new DateTime(2026, 1, 1));

        pending.Should().Be(799);
        (await PlanAsync("Videos")).Should().Contain("COVERING INDEX IX_Videos_Pending").And.Contain("INDEX IX_Videos_DownloadedUrl");
    }

    [Fact]
    public async Task SystemViews()
    {
        var counts = await _videos.GetSystemViewCountsAsync();

        counts.All.Should().Be(4004);
        counts.NotDownloaded.Should().Be(803);
        counts.New.Should().Be(4000 / 13);
        counts.Missing.Should().Be(1);
        counts.Livestreams.Should().Be(1);
        (await PlanAsync("Videos")).Should().Contain("INDEX IX_Videos_SystemViews");
    }
}
