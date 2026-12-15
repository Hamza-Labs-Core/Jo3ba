using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Xunit.Abstractions;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Performance;

/// <summary>
/// The counts of the Library's system views stay fast on a 100k-video library. Timing based, so not run in CI.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class SystemViewCountsBenchmarks : IDisposable
{
    private const int VideoCount = 100_000;

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"system-views-{Guid.NewGuid():N}.db");
    private readonly ITestOutputHelper _output;

    public SystemViewCountsBenchmarks(ITestOutputHelper output) => _output = output;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    [Fact]
    public async Task SystemViewCounts_On100kVideos_ShouldTakeUnder100Ms()
    {
        await new DatabaseService(_path).InitializeAsync();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_path}").Options;
        await using (var context = new MakeItOfflineDbContext(options))
        {
            // One statement: every 10th video new, every 7th in watch later, every 13th bookmarked, every 3rd downloaded
            await context.Database.ExecuteSqlRawAsync("""
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 100000)
                INSERT INTO Videos (Url, Title, Status, CreatedAt, IsFavorite, IsArchived, IsNew, IsWatchLater, IsBookmarked, DownloadedAt)
                SELECT 'https://example.com/' || i, 'Video ' || i, 2, '2026-01-01 00:00:00', i % 11 = 0, 0,
                       i % 10 = 0, i % 7 = 0, i % 13 = 0,
                       CASE WHEN i % 3 = 0 THEN '2026-11-30 00:00:00' END
                FROM n
                """);
        }

        var repository = new VideoRepository(new TestDbContextFactory(options));
        await repository.GetSystemViewCountsAsync();

        var watch = Stopwatch.StartNew();
        var counts = await repository.GetSystemViewCountsAsync();
        watch.Stop();

        _output.WriteLine($"System view counts on {VideoCount} videos: {watch.ElapsedMilliseconds} ms ({counts})");
        counts.All.Should().Be(VideoCount);
        counts.New.Should().Be(VideoCount / 10);
        watch.ElapsedMilliseconds.Should().BeLessThan(100);
    }
}
