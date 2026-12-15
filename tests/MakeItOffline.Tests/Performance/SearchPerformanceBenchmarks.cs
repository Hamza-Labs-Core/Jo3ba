using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using Xunit.Abstractions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Search;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Tests.Fixtures;
using LibraryFilter = MakeItOffline.Avalonia.Models.LibraryFilter;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Performance;

/// <summary>
/// Performance benchmarks for search functionality
/// Target: <100ms for 100k videos, <50ms for suggestions
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public class SearchPerformanceBenchmarks : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly MakeItOfflineDbContext _context;
    private readonly SearchService _searchService;
    private readonly Mock<ILogger<SearchService>> _loggerMock;

    public SearchPerformanceBenchmarks(ITestOutputHelper output)
    {
        _output = output;

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite("DataSource=:memory:")
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.OpenConnection();
        _context.Database.EnsureCreated();

        InitializeFts5Tables();

        _loggerMock = new Mock<ILogger<SearchService>>();
        _searchService = new SearchService(_context, _loggerMock.Object);
    }

    private void InitializeFts5Tables()
    {
        // The same index, triggers and indexes as the application makes on start
        new LibraryIndexSetup(_context).RunAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// The Library search on 100,000 videos: the first page (rows and count) comes back in under 100 ms. The median of
    /// five warm runs of each search is measured.
    /// </summary>
    [Fact]
    public async Task Search_100k_FirstPage_Under100ms()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"search-100k-{Guid.NewGuid():N}.db");
        try
        {
            await new DatabaseService(path).InitializeAsync();
            await MakeItOffline.Tests.Data.LargeLibrary.FillAsync(path, 100_000);
            var repository = new VideoRepository(new TestDbContextFactory(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
                .UseSqlite($"Data Source={path}").Options));

            foreach (var (search, sort) in new[]
                     {
                         ("python", VideoSortBy.DateDownloaded),
                         ("guide py", VideoSortBy.DateDownloaded),
                         ("\"live stream\" -chess", VideoSortBy.Relevance),
                         ("title:tutorial uploader:rust", VideoSortBy.Relevance)
                     })
            {
                var filter = new LibraryFilter { SearchText = search };
                await repository.GetPageAsync(filter, sort, true, 0, 25);
                await repository.CountAsync(filter);

                var times = new List<long>();
                for (var run = 0; run < 5; run++)
                {
                    var watch = Stopwatch.StartNew();
                    var page = await repository.GetPageAsync(filter, sort, true, 0, 25);
                    var count = await repository.CountAsync(filter);
                    watch.Stop();
                    times.Add(watch.ElapsedMilliseconds);
                    Assert.NotEmpty(page);
                    Assert.True(count >= page.Count);
                }

                var median = times.Order().ElementAt(times.Count / 2);
                _output.WriteLine($"'{search}' ({sort}): median {median} ms, runs {string.Join(", ", times)}");
                Assert.True(median < 100, $"'{search}' took {median} ms (median), over the 100 ms target");
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var file in new[] { path, path + "-wal", path + "-shm" })
                System.IO.File.Delete(file);
        }
    }

    [Fact]
    public async Task Benchmark_Search_With_1000_Videos()
    {
        // Arrange
        var videoCount = 1000;
        await SeedVideos(videoCount);

        var queries = new[] { "tutorial", "programming", "video course", "python" };
        var results = new Dictionary<string, long>();

        // Act & Measure
        foreach (var query in queries)
        {
            var stopwatch = Stopwatch.StartNew();
            var searchResults = await _searchService.SearchAsync(query);
            stopwatch.Stop();

            results[query] = stopwatch.ElapsedMilliseconds;
            _output.WriteLine($"Query '{query}': {stopwatch.ElapsedMilliseconds}ms ({searchResults.Count()} results)");
        }

        // Assert
        var averageTime = results.Values.Average();
        _output.WriteLine($"Average search time for {videoCount} videos: {averageTime:F2}ms");

        Assert.True(averageTime < 100, $"Average search time {averageTime:F2}ms exceeds 100ms target");
        Assert.All(results.Values, time => Assert.True(time < 200, $"Search time {time}ms exceeds 200ms limit"));
    }

    [Fact]
    public async Task Benchmark_Search_With_10000_Videos()
    {
        // Arrange
        var videoCount = 10000;
        _output.WriteLine($"Seeding {videoCount} videos...");
        await SeedVideos(videoCount);
        _output.WriteLine("Seeding complete");

        var queries = new[] { "tutorial", "programming", "video course" };
        var results = new Dictionary<string, long>();

        // Act & Measure
        foreach (var query in queries)
        {
            var stopwatch = Stopwatch.StartNew();
            var searchResults = await _searchService.SearchAsync(query);
            stopwatch.Stop();

            results[query] = stopwatch.ElapsedMilliseconds;
            _output.WriteLine($"Query '{query}': {stopwatch.ElapsedMilliseconds}ms ({searchResults.Count()} results)");
        }

        // Assert
        var averageTime = results.Values.Average();
        _output.WriteLine($"Average search time for {videoCount} videos: {averageTime:F2}ms");

        Assert.True(averageTime < 150, $"Average search time {averageTime:F2}ms exceeds 150ms target for 10k videos");
    }

    [Fact]
    public async Task Benchmark_Search_With_100000_Videos()
    {
        // Arrange - This is a long-running test
        var videoCount = 100000;
        _output.WriteLine($"Seeding {videoCount} videos (this may take a while)...");

        var stopwatch = Stopwatch.StartNew();
        await SeedVideosInBatches(videoCount, batchSize: 5000);
        stopwatch.Stop();

        _output.WriteLine($"Seeding complete in {stopwatch.Elapsed.TotalSeconds:F2}s");

        var queries = new[] { "tutorial", "programming python", "video course" };
        var results = new Dictionary<string, long>();

        // Act & Measure
        foreach (var query in queries)
        {
            var searchStopwatch = Stopwatch.StartNew();
            var searchResults = await _searchService.SearchAsync(query);
            searchStopwatch.Stop();

            results[query] = searchStopwatch.ElapsedMilliseconds;
            _output.WriteLine($"Query '{query}': {searchStopwatch.ElapsedMilliseconds}ms ({searchResults.Count()} results)");
        }

        // Assert
        var averageTime = results.Values.Average();
        _output.WriteLine($"Average search time for {videoCount} videos: {averageTime:F2}ms");

        Assert.True(averageTime < 200, $"Average search time {averageTime:F2}ms exceeds 200ms target for 100k videos");
    }

    [Fact]
    public async Task Benchmark_Suggestions_Performance()
    {
        // Arrange
        var videoCount = 10000;
        await SeedVideos(videoCount);

        var partialQueries = new[] { "tu", "pro", "vid", "pyt" };
        var results = new Dictionary<string, long>();

        // Act & Measure
        foreach (var partialQuery in partialQueries)
        {
            var stopwatch = Stopwatch.StartNew();
            var suggestions = await _searchService.GetSuggestionsAsync(partialQuery);
            stopwatch.Stop();

            results[partialQuery] = stopwatch.ElapsedMilliseconds;
            _output.WriteLine($"Suggestions for '{partialQuery}': {stopwatch.ElapsedMilliseconds}ms ({suggestions.Count()} suggestions)");
        }

        // Assert - Target: <50ms for suggestions
        var averageTime = results.Values.Average();
        _output.WriteLine($"Average suggestion time: {averageTime:F2}ms");

        Assert.True(averageTime < 50, $"Average suggestion time {averageTime:F2}ms exceeds 50ms target");
    }

    [Fact]
    public async Task Benchmark_Complex_Query_Performance()
    {
        // Arrange
        var videoCount = 5000;
        await SeedVideos(videoCount);

        var complexQueries = new[]
        {
            "programming AND tutorial",
            "\"python course\" OR \"javascript tutorial\"",
            "programming NOT java",
            "channel:TechGuru tutorial"
        };

        var results = new Dictionary<string, long>();

        // Act & Measure
        foreach (var query in complexQueries)
        {
            var stopwatch = Stopwatch.StartNew();
            var searchResults = await _searchService.SearchAsync(query);
            stopwatch.Stop();

            results[query] = stopwatch.ElapsedMilliseconds;
            _output.WriteLine($"Complex query '{query}': {stopwatch.ElapsedMilliseconds}ms ({searchResults.Count()} results)");
        }

        // Assert
        var averageTime = results.Values.Average();
        _output.WriteLine($"Average complex query time: {averageTime:F2}ms");

        Assert.True(averageTime < 150, $"Average complex query time {averageTime:F2}ms exceeds 150ms target");
    }

    [Fact]
    public async Task Benchmark_Search_With_Filters()
    {
        // Arrange
        var videoCount = 5000;
        await SeedVideos(videoCount);

        var filters = new[]
        {
            new { Name = "Date range", Filters = new MakeItOffline.Avalonia.Models.Search.SearchFilters { StartDate = DateTime.Now.AddMonths(-6) } },
            new { Name = "Duration range", Filters = new MakeItOffline.Avalonia.Models.Search.SearchFilters { MinDuration = TimeSpan.FromMinutes(10), MaxDuration = TimeSpan.FromMinutes(30) } },
            new { Name = "File size", Filters = new MakeItOffline.Avalonia.Models.Search.SearchFilters { MinFileSize = 50 * 1024 * 1024 } }
        };

        var results = new Dictionary<string, long>();

        // Act & Measure
        foreach (var filter in filters)
        {
            var stopwatch = Stopwatch.StartNew();
            var searchResults = await _searchService.SearchAsync("video", filter.Filters);
            stopwatch.Stop();

            results[filter.Name] = stopwatch.ElapsedMilliseconds;
            _output.WriteLine($"Filter '{filter.Name}': {stopwatch.ElapsedMilliseconds}ms ({searchResults.Count()} results)");
        }

        // Assert
        var averageTime = results.Values.Average();
        _output.WriteLine($"Average filtered search time: {averageTime:F2}ms");

        Assert.True(averageTime < 100, $"Average filtered search time {averageTime:F2}ms exceeds 100ms target");
    }

    [Fact]
    public async Task Benchmark_Index_Rebuild_Performance()
    {
        // Arrange
        var videoCount = 10000;
        await SeedVideos(videoCount);

        // Act & Measure
        var stopwatch = Stopwatch.StartNew();
        await _searchService.RebuildSearchIndexAsync();
        stopwatch.Stop();

        _output.WriteLine($"Index rebuild for {videoCount} videos: {stopwatch.ElapsedMilliseconds}ms");

        // Assert - Should complete in reasonable time (< 5 seconds for 10k videos)
        Assert.True(stopwatch.ElapsedMilliseconds < 5000,
            $"Index rebuild took {stopwatch.ElapsedMilliseconds}ms, exceeds 5000ms target");
    }

    private async Task SeedVideos(int count)
    {
        var videos = GenerateVideos(count);
        _context.Videos.AddRange(videos);
        await _context.SaveChangesAsync();
    }

    private async Task SeedVideosInBatches(int totalCount, int batchSize)
    {
        var batches = (int)Math.Ceiling((double)totalCount / batchSize);

        for (int i = 0; i < batches; i++)
        {
            var currentBatchSize = Math.Min(batchSize, totalCount - (i * batchSize));
            var videos = GenerateVideos(currentBatchSize, startId: i * batchSize);

            _context.Videos.AddRange(videos);
            await _context.SaveChangesAsync();
            _context.ChangeTracker.Clear();

            if ((i + 1) % 10 == 0)
            {
                _output.WriteLine($"Seeded {(i + 1) * batchSize} / {totalCount} videos");
            }
        }
    }

    private List<Video> GenerateVideos(int count, int startId = 0)
    {
        var random = new Random(42);
        var videos = new List<Video>();

        var words = new[] { "tutorial", "programming", "video", "learn", "course",
            "guide", "introduction", "advanced", "beginner", "expert", "master",
            "professional", "complete", "ultimate", "best", "top", "python",
            "javascript", "java", "csharp", "web", "mobile", "development",
            "design", "data", "science", "machine", "learning", "ai" };

        var uploaders = new[] { "TechGuru", "CodeMaster", "WebDev", "DataScience",
            "MLExpert", "DevOps", "FullStack", "FrontEnd", "BackEnd", "MobileDev" };

        for (int i = 0; i < count; i++)
        {
            var titleWords = Enumerable.Range(0, random.Next(3, 6))
                .Select(_ => words[random.Next(words.Length)])
                .ToArray();

            var descWords = Enumerable.Range(0, random.Next(10, 30))
                .Select(_ => words[random.Next(words.Length)])
                .ToArray();

            videos.Add(new Video
            {
                Title = $"{string.Join(" ", titleWords)} {i + startId}",
                Url = $"https://youtube.com/watch?v={Guid.NewGuid():N}",
                Description = string.Join(" ", descWords),
                Uploader = uploaders[random.Next(uploaders.Length)],
                UploadDate = DateTime.Now.AddDays(-random.Next(1, 365)),
                Duration = TimeSpan.FromMinutes(random.Next(5, 120)),
                FileSizeBytes = random.Next(10, 500) * 1024 * 1024,
                Status = (DownloadStatus)random.Next(0, 4),
                CreatedAt = DateTime.Now.AddDays(-random.Next(1, 30)),
                Format = random.Next(2) == 0 ? "mp4" : "webm",
                Quality = random.Next(2) == 0 ? "1080p" : "720p"
            });
        }

        return videos;
    }

    public void Dispose()
    {
        _context?.Database?.CloseConnection();
        _context?.Dispose();
    }
}
