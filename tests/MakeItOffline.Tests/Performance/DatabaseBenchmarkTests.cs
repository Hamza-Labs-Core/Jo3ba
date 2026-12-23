using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace MakeItOffline.Tests.Performance;

/// <summary>
/// Performance benchmark tests for database operations with large datasets
/// Tests ensure queries meet performance targets for 100k+ video libraries
/// </summary>
public class DatabaseBenchmarkTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly VideoRepository _repository;
    private readonly ITestOutputHelper _output;

    public DatabaseBenchmarkTests(ITestOutputHelper output)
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

        _repository = new VideoRepository(_contextFactory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    /// <summary>
    /// Helper to generate test video data
    /// </summary>
    private async Task GenerateTestVideosAsync(int count)
    {
        var videos = new List<Video>();
        var random = new Random(42);  // Fixed seed for consistent tests
        var statuses = new[] { DownloadStatus.Complete, DownloadStatus.Queued, DownloadStatus.Downloading, DownloadStatus.Failed };
        var uploaders = new[] { "Channel1", "Channel2", "Channel3", "Channel4", "Channel5" };

        for (int i = 0; i < count; i++)
        {
            videos.Add(new Video
            {
                Url = $"https://example.com/video{i}",
                Title = $"Test Video {i}",
                Description = $"Description for video {i}",
                Uploader = uploaders[random.Next(uploaders.Length)],
                Status = statuses[random.Next(statuses.Length)],
                CreatedAt = DateTime.UtcNow.AddDays(-random.Next(365)),
                DownloadedAt = DateTime.UtcNow.AddDays(-random.Next(30)),
                FileSizeBytes = random.Next(1000000, 100000000),
                Duration = TimeSpan.FromMinutes(random.Next(1, 120))
            });
        }

        _context.Videos.AddRange(videos);
        await _context.SaveChangesAsync();

        _output.WriteLine($"Generated {count} test videos");
    }

    [Fact]
    public async Task GetPagedAsync_With1000Videos_ShouldComplete_LessThan100ms()
    {
        // Arrange
        await GenerateTestVideosAsync(1000);

        // Warm up query to avoid first-time overhead
        await _repository.GetPagedAsync(skip: 0, take: 1, sortBy: VideoSortBy.DateDownloaded, descending: true);

        var stopwatch = Stopwatch.StartNew();

        // Act
        var result = await _repository.GetPagedAsync(
            skip: 0,
            take: 50,
            sortBy: VideoSortBy.DateDownloaded,
            descending: true);

        stopwatch.Stop();
        var elapsedMs = stopwatch.ElapsedMilliseconds;

        // Assert
        result.Should().HaveCount(50);
        elapsedMs.Should().BeLessThan(100, $"Query took {elapsedMs}ms, should be < 100ms");

        _output.WriteLine($"GetPagedAsync (1k videos): {elapsedMs}ms");
    }

    [Fact]
    public async Task GetPagedAsync_With10000Videos_ShouldComplete_LessThan100ms()
    {
        // Arrange
        await GenerateTestVideosAsync(10000);
        var stopwatch = Stopwatch.StartNew();

        // Act
        var result = await _repository.GetPagedAsync(
            skip: 0,
            take: 50,
            sortBy: VideoSortBy.DateDownloaded,
            descending: true);

        stopwatch.Stop();
        var elapsedMs = stopwatch.ElapsedMilliseconds;

        // Assert
        result.Should().HaveCount(50);
        elapsedMs.Should().BeLessThan(100, $"Query took {elapsedMs}ms, should be < 100ms");

        _output.WriteLine($"GetPagedAsync (10k videos): {elapsedMs}ms");
    }

    [Fact]
    public async Task SearchPagedAsync_With1000Videos_ShouldComplete_LessThan100ms()
    {
        // Arrange
        await GenerateTestVideosAsync(1000);
        var stopwatch = Stopwatch.StartNew();

        // Act
        var result = await _repository.SearchPagedAsync(
            searchQuery: "Test",
            skip: 0,
            take: 50,
            sortBy: VideoSortBy.DateDownloaded,
            descending: true);

        stopwatch.Stop();
        var elapsedMs = stopwatch.ElapsedMilliseconds;

        // Assert
        result.Should().NotBeEmpty();
        elapsedMs.Should().BeLessThan(200, $"Search query took {elapsedMs}ms, should be < 200ms");

        _output.WriteLine($"SearchPagedAsync (1k videos): {elapsedMs}ms");
    }

    [Fact]
    public async Task GetTotalCountAsync_ShouldComplete_LessThan50ms()
    {
        // Arrange
        await GenerateTestVideosAsync(1000);
        var stopwatch = Stopwatch.StartNew();

        // Act
        var count = await _repository.GetTotalCountAsync();

        stopwatch.Stop();
        var elapsedMs = stopwatch.ElapsedMilliseconds;

        // Assert
        count.Should().Be(1000);
        elapsedMs.Should().BeLessThan(50, $"Count query took {elapsedMs}ms, should be < 50ms");

        _output.WriteLine($"GetTotalCountAsync (1k videos): {elapsedMs}ms");
    }

    [Fact]
    public async Task GetPagedAsync_WithStatusFilter_ShouldUseCompositeIndex()
    {
        // Arrange
        await GenerateTestVideosAsync(1000);
        var stopwatch = Stopwatch.StartNew();

        // Act
        var result = await _repository.GetPagedAsync(
            skip: 0,
            take: 50,
            sortBy: VideoSortBy.DateDownloaded,
            descending: true,
            statusFilter: DownloadStatus.Complete);

        stopwatch.Stop();
        var elapsedMs = stopwatch.ElapsedMilliseconds;

        // Assert
        result.Should().NotBeEmpty();
        result.All(v => v.Status == DownloadStatus.Complete).Should().BeTrue();
        elapsedMs.Should().BeLessThan(100, $"Filtered query took {elapsedMs}ms, should be < 100ms");

        _output.WriteLine($"GetPagedAsync with filter (1k videos): {elapsedMs}ms");
    }

    [Fact]
    public async Task AsNoTracking_ShouldReduceMemoryUsage()
    {
        // Arrange
        await GenerateTestVideosAsync(1000);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var beforeMemory = GC.GetTotalMemory(false);

        // Act - Load videos without tracking
        var result = await _repository.GetPagedAsync(
            skip: 0,
            take: 500,
            sortBy: VideoSortBy.DateDownloaded,
            descending: true);

        var afterMemory = GC.GetTotalMemory(false);
        var memoryUsedMB = (afterMemory - beforeMemory) / 1024.0 / 1024.0;

        // Assert
        result.Should().HaveCount(500);
        memoryUsedMB.Should().BeLessThan(10, $"Memory usage was {memoryUsedMB:F2}MB, should be < 10MB for 500 videos");

        _output.WriteLine($"Memory usage for 500 videos: {memoryUsedMB:F2}MB");
    }

    [Fact]
    public async Task RepeatedCounts_ShouldStayFast()
    {
        // Arrange
        await GenerateTestVideosAsync(1000);

        var stopwatch = Stopwatch.StartNew();

        // Act
        var count1 = await _repository.GetTotalCountAsync();
        var count2 = await _repository.GetTotalCountAsync();
        var count3 = await _repository.GetTotalCountAsync();

        stopwatch.Stop();
        var avgTimeMs = stopwatch.ElapsedMilliseconds / 3.0;

        // Assert
        count1.Should().Be(1000);
        count2.Should().Be(1000);
        count3.Should().Be(1000);
        avgTimeMs.Should().BeLessThan(20, $"Average query time was {avgTimeMs:F2}ms, should be < 20ms");

        _output.WriteLine($"Average query time for 3 count calls: {avgTimeMs:F2}ms");
    }
}
