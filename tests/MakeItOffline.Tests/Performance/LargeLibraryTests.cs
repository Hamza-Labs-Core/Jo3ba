using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Utilities;
using Xunit;
using Xunit.Abstractions;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Performance;

/// <summary>
/// Large dataset performance tests to validate 100k+ video support
/// These tests verify that the application meets performance targets with large libraries
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public class LargeLibraryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly VideoRepository _repository;
    private readonly VideoCacheService _cacheService;
    private readonly ITestOutputHelper _output;

    public LargeLibraryTests(ITestOutputHelper output)
    {
        _output = output;

        // Create in-memory database for testing
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _contextFactory = new TestDbContextFactory(options);

        _cacheService = new VideoCacheService();
        _repository = new VideoRepository(_contextFactory, _cacheService);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Startup_With100kVideos_ShouldComplete_LessThan2Seconds()
    {
        // Arrange - Generate 100k test videos
        _output.WriteLine("Generating 100,000 test videos...");
        var generationStopwatch = Stopwatch.StartNew();
        var videos = TestDataGenerator.GenerateVideosWithDistribution(100_000, completePercentage: 80);
        generationStopwatch.Stop();
        _output.WriteLine($"Generation time: {generationStopwatch.ElapsedMilliseconds}ms");

        _output.WriteLine("Inserting videos into database...");
        var insertStopwatch = Stopwatch.StartNew();
        _context.Videos.AddRange(videos);
        await _context.SaveChangesAsync();
        insertStopwatch.Stop();
        _output.WriteLine($"Insert time: {insertStopwatch.ElapsedMilliseconds}ms");

        // Act - Simulate application startup: load first page
        var startupStopwatch = Stopwatch.StartNew();

        var firstPage = await _repository.GetPagedAsync(
            skip: 0,
            take: 50,
            sortBy: VideoSortBy.DateDownloaded,
            descending: true);

        var totalCount = await _repository.GetTotalCountAsync();

        startupStopwatch.Stop();
        var startupTimeMs = startupStopwatch.ElapsedMilliseconds;

        // Assert
        firstPage.Should().HaveCount(50);
        totalCount.Should().Be(100_000);
        startupTimeMs.Should().BeLessThan(2000, $"Startup took {startupTimeMs}ms, should be < 2000ms");

        _output.WriteLine($"✅ Startup time with 100k videos: {startupTimeMs}ms");
    }

    [Fact]
    public async Task MemoryUsage_With100kVideos_ShouldBeLessThan500MB()
    {
        // Arrange
        var videos = TestDataGenerator.GenerateVideosWithDistribution(100_000, completePercentage: 80);
        _context.Videos.AddRange(videos);
        await _context.SaveChangesAsync();

        // Force garbage collection for accurate measurement
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var beforeMemory = GC.GetTotalMemory(false);
        var beforeMemoryMB = beforeMemory / 1024.0 / 1024.0;

        // Act - Load multiple pages to simulate real usage
        var loadedVideos = 0;
        for (int page = 0; page < 20; page++) // Load 1000 videos total
        {
            var pageData = await _repository.GetPagedAsync(
                skip: page * 50,
                take: 50,
                sortBy: VideoSortBy.DateDownloaded,
                descending: true);
            loadedVideos += pageData.Count();
        }

        var afterMemory = GC.GetTotalMemory(false);
        var afterMemoryMB = afterMemory / 1024.0 / 1024.0;
        var memoryUsedMB = afterMemoryMB - beforeMemoryMB;

        // Assert
        loadedVideos.Should().Be(1000);
        memoryUsedMB.Should().BeLessThan(100, $"Memory usage was {memoryUsedMB:F2}MB for 1000 videos, should be < 100MB");

        // For full 100k dataset in memory, we'd expect ~500MB, but we only loaded 1k
        var extrapolatedMemory = memoryUsedMB * 100; // Extrapolate to 100k
        extrapolatedMemory.Should().BeLessThan(500, $"Extrapolated memory for 100k would be {extrapolatedMemory:F2}MB");

        _output.WriteLine($"Memory usage for 1,000 videos: {memoryUsedMB:F2}MB");
        _output.WriteLine($"Extrapolated for 100k videos: ~{extrapolatedMemory:F2}MB");
    }

    [Fact]
    public async Task QueryPerformance_With100kVideos_ShouldMeetTargets()
    {
        // Arrange
        var videos = TestDataGenerator.GenerateVideosWithDistribution(100_000, completePercentage: 80);
        _context.Videos.AddRange(videos);
        await _context.SaveChangesAsync();

        // Warm up queries to avoid first-time overhead
        await _repository.GetPagedAsync(skip: 0, take: 1);
        await _repository.GetTotalCountAsync();
        await _repository.SearchPagedAsync("warmup", skip: 0, take: 1);

        // Test 1: Paged query
        var pagedStopwatch = Stopwatch.StartNew();
        var pagedResult = await _repository.GetPagedAsync(skip: 5000, take: 50);
        pagedStopwatch.Stop();
        var pagedTimeMs = pagedStopwatch.ElapsedMilliseconds;

        // Test 2: Count query (should be cached)
        var countStopwatch = Stopwatch.StartNew();
        var count = await _repository.GetTotalCountAsync();
        countStopwatch.Stop();
        var countTimeMs = countStopwatch.ElapsedMilliseconds;

        // Test 3: Search query
        var searchStopwatch = Stopwatch.StartNew();
        var searchResult = await _repository.SearchPagedAsync("Guide", skip: 0, take: 50);
        searchStopwatch.Stop();
        var searchTimeMs = searchStopwatch.ElapsedMilliseconds;

        // Assert
        pagedResult.Should().HaveCount(50);
        pagedTimeMs.Should().BeLessThan(100, $"Paged query took {pagedTimeMs}ms, should be < 100ms");

        count.Should().Be(100_000);
        countTimeMs.Should().BeLessThan(50, $"Count query took {countTimeMs}ms, should be < 50ms");

        searchResult.Should().NotBeEmpty();
        searchTimeMs.Should().BeLessThan(200, $"Search query took {searchTimeMs}ms, should be < 200ms");

        _output.WriteLine($"✅ Paged query (100k dataset): {pagedTimeMs}ms");
        _output.WriteLine($"✅ Count query (100k dataset): {countTimeMs}ms");
        _output.WriteLine($"✅ Search query (100k dataset): {searchTimeMs}ms");
    }

    [Fact]
    public async Task ScrollPerformance_With100kVideos_ShouldLoadPagesQuickly()
    {
        // Arrange
        var videos = TestDataGenerator.GenerateVideosWithDistribution(100_000, completePercentage: 80);
        _context.Videos.AddRange(videos);
        await _context.SaveChangesAsync();

        // Act - Simulate scrolling through pages
        var totalStopwatch = Stopwatch.StartNew();
        var pageTimes = new System.Collections.Generic.List<long>();

        for (int page = 0; page < 10; page++)
        {
            var pageStopwatch = Stopwatch.StartNew();
            var pageData = await _repository.GetPagedAsync(
                skip: page * 50,
                take: 50,
                sortBy: VideoSortBy.DateDownloaded,
                descending: true);
            pageStopwatch.Stop();

            pageTimes.Add(pageStopwatch.ElapsedMilliseconds);
        }

        totalStopwatch.Stop();
        var avgPageTime = pageTimes.Average();
        var maxPageTime = pageTimes.Max();

        // Assert - Each page should load quickly
        avgPageTime.Should().BeLessThan(50, $"Average page load time was {avgPageTime:F2}ms");
        maxPageTime.Should().BeLessThan(100, $"Max page load time was {maxPageTime}ms");

        _output.WriteLine($"✅ Average page load time (10 pages): {avgPageTime:F2}ms");
        _output.WriteLine($"✅ Max page load time: {maxPageTime}ms");
        _output.WriteLine($"✅ Total time for 10 pages: {totalStopwatch.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task CacheEffectiveness_With100kVideos_ShouldImprovePerformance()
    {
        // Arrange
        var videos = TestDataGenerator.GenerateVideosWithDistribution(100_000, completePercentage: 80);
        _context.Videos.AddRange(videos);
        await _context.SaveChangesAsync();

        // Act - First count (cache miss)
        var firstStopwatch = Stopwatch.StartNew();
        var count1 = await _repository.GetTotalCountAsync();
        firstStopwatch.Stop();
        var firstTimeMs = firstStopwatch.ElapsedMilliseconds;

        // Second count (cache hit)
        var secondStopwatch = Stopwatch.StartNew();
        var count2 = await _repository.GetTotalCountAsync();
        secondStopwatch.Stop();
        var secondTimeMs = secondStopwatch.ElapsedMilliseconds;

        // Third count (cache hit)
        var thirdStopwatch = Stopwatch.StartNew();
        var count3 = await _repository.GetTotalCountAsync();
        thirdStopwatch.Stop();
        var thirdTimeMs = thirdStopwatch.ElapsedMilliseconds;

        // Assert
        count1.Should().Be(100_000);
        count2.Should().Be(100_000);
        count3.Should().Be(100_000);

        // Cached queries should be faster or equal (both might be 0ms if very fast)
        secondTimeMs.Should().BeLessOrEqualTo(firstTimeMs, "Cached queries should not be slower");
        thirdTimeMs.Should().BeLessThan(10, $"Cached query took {thirdTimeMs}ms, should be < 10ms");

        _output.WriteLine($"First count (cache miss): {firstTimeMs}ms");
        _output.WriteLine($"Second count (cache hit): {secondTimeMs}ms");
        _output.WriteLine($"Third count (cache hit): {thirdTimeMs}ms");
        if (secondTimeMs > 0 && firstTimeMs > 0)
        {
            _output.WriteLine($"✅ Cache speedup: {firstTimeMs / (double)secondTimeMs:F2}x faster");
        }
        else
        {
            _output.WriteLine($"✅ Cache effectiveness: Queries too fast to measure accurately (both < 1ms)");
        }
    }

    [Fact]
    public async Task TempSqliteDatabase_With100kVideos_PagedChannelFilterAndSearch_CompleteUnder2Seconds()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"mio-100k-bench-{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={dbPath}";

        try
        {
            var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
                .UseSqlite(connectionString)
                .Options;

            var factory = new TestDbContextFactory(options);
            var repo = new VideoRepository(factory);

            await using (var setupContext = new MakeItOfflineDbContext(options))
            {
                await setupContext.Database.EnsureCreatedAsync();

                // Seed 20 channels
                var channels = Enumerable.Range(1, 20)
                    .Select(i => new MakeItOffline.Avalonia.Models.Data.Channel
                    {
                        Url = $"https://example.com/channel/{i}",
                        Name = $"Channel {i:D2}",
                        CreatedAt = DateTime.UtcNow
                    })
                    .ToList();
                setupContext.Channels.AddRange(channels);
                await setupContext.SaveChangesAsync();
            }

            // Bulk-insert 100,000 video rows via a single parameterized SQLite transaction
            var insertSw = Stopwatch.StartNew();
            await using (var conn = new SqliteConnection(connectionString))
            {
                await conn.OpenAsync();
                await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO "Videos" (
                        "Url", "Title", "Description", "Uploader", "Status",
                        "CreatedAt", "DownloadedAt", "ChannelId", "FilePath", "DurationSeconds", "FileSizeBytes",
                        "LiveStatus", "LiveRecording", "IsFavorite", "IsArchived", "IsNew", "IsWatchLater", "IsBookmarked", "IsMissing"
                    ) VALUES (
                        $url, $title, $desc, $uploader, 2,
                        $created, $downloaded, $channelId, $filePath, $durationSec, $sizeBytes,
                        0, 0, $fav, 0, 0, 0, 0, 0
                    )
                    """;

                var pUrl = cmd.Parameters.Add("$url", SqliteType.Text);
                var pTitle = cmd.Parameters.Add("$title", SqliteType.Text);
                var pDesc = cmd.Parameters.Add("$desc", SqliteType.Text);
                var pUploader = cmd.Parameters.Add("$uploader", SqliteType.Text);
                var pCreated = cmd.Parameters.Add("$created", SqliteType.Text);
                var pDownloaded = cmd.Parameters.Add("$downloaded", SqliteType.Text);
                var pChannelId = cmd.Parameters.Add("$channelId", SqliteType.Integer);
                var pFilePath = cmd.Parameters.Add("$filePath", SqliteType.Text);
                var pDuration = cmd.Parameters.Add("$durationSec", SqliteType.Integer);
                var pSize = cmd.Parameters.Add("$sizeBytes", SqliteType.Integer);
                var pFav = cmd.Parameters.Add("$fav", SqliteType.Integer);
                cmd.Prepare();

                var baseUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                for (int i = 0; i < 100_000; i++)
                {
                    var channelId = (i % 20) + 1;
                    var ts = baseUtc.AddSeconds(i).ToString("yyyy-MM-dd HH:mm:ss");
                    pUrl.Value = $"https://example.com/watch?v=vid{i:D6}";
                    pTitle.Value = i % 250 == 0
                        ? $"Quantum Computing Deep Dive #{i}"
                        : $"Archive Video Title #{i} Episode {i % 500}";
                    pDesc.Value = i % 250 == 0
                        ? "Detailed lecture on quantum algorithms and error correction"
                        : "Standard offline archived video description";
                    pUploader.Value = $"Channel {channelId:D2}";
                    pCreated.Value = ts;
                    pDownloaded.Value = ts;
                    pChannelId.Value = channelId;
                    pFilePath.Value = $"/library/ch{channelId:D2}/vid{i:D6}.mp4";
                    pDuration.Value = 60 + (i % 3600);
                    pSize.Value = 10_000_000L + (i % 500) * 1_000_000L;
                    pFav.Value = i % 50 == 0 ? 1 : 0;
                    cmd.ExecuteNonQuery();
                }

                await tx.CommitAsync();
            }
            insertSw.Stop();
            _output.WriteLine($"Bulk-inserted 100,000 rows into temp SQLite file in {insertSw.ElapsedMilliseconds}ms");

            // Ensure Library indexes + FTS5 search index are built
            await using (var indexContext = new MakeItOfflineDbContext(options))
            {
                var indexSetup = new LibraryIndexSetup(indexContext);
                await indexSetup.RunAsync();
                await indexSetup.BuildSearchIndexAsync();
            }

            // 1. Paged / chunked queries across 100k rows
            var pagedSw = Stopwatch.StartNew();
            var totalCount = await repo.CountAsync(new LibraryFilter());
            var chunk1 = await repo.GetPageAsync(new LibraryFilter(), VideoSortBy.DateDownloaded, descending: true, skip: 0, take: 50);
            var chunk2 = await repo.GetPageAsync(new LibraryFilter(), VideoSortBy.DateDownloaded, descending: true, skip: 50, take: 50);
            var chunkDeep = await repo.GetPageAsync(new LibraryFilter(), VideoSortBy.DateDownloaded, descending: true, skip: 500, take: 50);
            pagedSw.Stop();

            totalCount.Should().Be(100_000);
            chunk1.Should().HaveCount(50);
            chunk2.Should().HaveCount(50);
            chunkDeep.Should().HaveCount(50);
            chunk1.Select(v => v.Id).Intersect(chunk2.Select(v => v.Id)).Should().BeEmpty();
            pagedSw.ElapsedMilliseconds.Should().BeLessThan(2000, $"Paged/chunked queries took {pagedSw.ElapsedMilliseconds}ms");

            // 2. Channel filtering across 100k rows
            var channelSw = Stopwatch.StartNew();
            var channelFilter = new LibraryFilter { ChannelId = 7 };
            var channelCount = await repo.CountAsync(channelFilter);
            var channelPage = await repo.GetPageAsync(channelFilter, VideoSortBy.DateDownloaded, descending: true, skip: 0, take: 50);
            channelSw.Stop();

            channelCount.Should().Be(5_000);
            channelPage.Should().HaveCount(50);
            channelPage.Should().OnlyContain(v => v.ChannelId == 7);
            channelSw.ElapsedMilliseconds.Should().BeLessThan(2000, $"Channel filter query took {channelSw.ElapsedMilliseconds}ms");

            // 3. Search across 100k rows (FTS5)
            var searchSw = Stopwatch.StartNew();
            var searchFilter = new LibraryFilter { SearchText = "Quantum" };
            var searchCount = await repo.CountAsync(searchFilter);
            var searchPage = await repo.GetPageAsync(searchFilter, VideoSortBy.Relevance, descending: true, skip: 0, take: 50);
            searchSw.Stop();

            searchCount.Should().Be(400);
            searchPage.Should().HaveCount(50);
            searchPage.Should().OnlyContain(v => v.Title.Contains("Quantum", StringComparison.OrdinalIgnoreCase));
            searchSw.ElapsedMilliseconds.Should().BeLessThan(2000, $"Search query took {searchSw.ElapsedMilliseconds}ms");

            var combinedMs = pagedSw.ElapsedMilliseconds + channelSw.ElapsedMilliseconds + searchSw.ElapsedMilliseconds;
            combinedMs.Should().BeLessThan(2000, $"Combined 100k queries took {combinedMs}ms");

            _output.WriteLine($"✅ 100k Temp SQLite benchmark — Paged/Chunked: {pagedSw.ElapsedMilliseconds}ms, Channel: {channelSw.ElapsedMilliseconds}ms, Search: {searchSw.ElapsedMilliseconds}ms, Combined: {combinedMs}ms");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var path = dbPath + suffix;
                if (File.Exists(path))
                {
                    try { File.Delete(path); } catch { }
                }
            }
        }
    }
}
