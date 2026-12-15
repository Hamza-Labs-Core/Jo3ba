using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MakeItOffline.Tests.Performance;

/// <summary>
/// How fast search answers in a 1000-video library. These measure the machine as much as the code, so they live
/// here, where CI does not run them; the unit tests in SearchServiceTests check what the searches return.
/// </summary>
public sealed class SearchServiceTimingTests : IDisposable
{
    private readonly MakeItOfflineDbContext _context;
    private readonly SearchService _searchService;

    public SearchServiceTimingTests()
    {
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite("DataSource=:memory:")
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.OpenConnection();
        _context.Database.EnsureCreated();
        new LibraryIndexSetup(_context).RunAsync().GetAwaiter().GetResult();

        _searchService = new SearchService(_context, NullLogger<SearchService>.Instance);
    }

    [Fact]
    public async Task SearchAsync_WithLargeDataset_PerformsWithinTimeLimit()
    {
        await SeedLargeDatasetAsync(1000);

        // The first search compiles the query and opens the search index, which is not what is measured (the app
        // has done both long before the user searches). The warm-up uses another word, so nothing is cached for it.
        await _searchService.SearchAsync("warm-up");

        var stopwatch = Stopwatch.StartNew();
        var results = await _searchService.SearchAsync("video");
        stopwatch.Stop();

        Assert.NotNull(results);
        Assert.True(stopwatch.ElapsedMilliseconds < 100, $"Search took {stopwatch.ElapsedMilliseconds}ms, expected < 100ms");
    }

    [Fact]
    public async Task GetSuggestionsAsync_WithLargeDataset_PerformsWithinTimeLimit()
    {
        await SeedLargeDatasetAsync(1000);

        // The first search also compiles the query, which is not what is measured
        await _searchService.GetSuggestionsAsync("warm-up");

        var stopwatch = Stopwatch.StartNew();
        var suggestions = await _searchService.GetSuggestionsAsync("vid");
        stopwatch.Stop();

        Assert.NotNull(suggestions);
        Assert.True(stopwatch.ElapsedMilliseconds < 50, $"Suggestions took {stopwatch.ElapsedMilliseconds}ms, expected < 50ms");
    }

    private async Task SeedLargeDatasetAsync(int count)
    {
        var words = new[] { "tutorial", "programming", "video", "learn", "course", "guide", "introduction", "advanced" };
        var random = new Random(42);
        string Words(int n)
        {
            var picked = new List<string>();
            for (var i = 0; i < n; i++)
                picked.Add(words[random.Next(words.Length)]);
            return string.Join(" ", picked);
        }

        var videos = new List<Video>();
        for (var i = 1; i <= count; i++)
        {
            videos.Add(new Video
            {
                Title = $"Video {i} - {Words(3)}",
                Url = $"https://youtube.com/watch?v={i}",
                Description = $"Description for video {i} - {Words(10)}",
                Uploader = $"Channel{random.Next(1, 20)}",
                UploadDate = DateTime.Now.AddDays(-random.Next(1, 365)),
                Duration = TimeSpan.FromMinutes(random.Next(1, 120)),
                FileSizeBytes = random.Next(10, 500) * 1024 * 1024,
                Status = (DownloadStatus)random.Next(0, 4),
                CreatedAt = DateTime.Now.AddDays(-random.Next(1, 30))
            });
        }

        _context.Videos.AddRange(videos);
        await _context.SaveChangesAsync();
    }

    public void Dispose()
    {
        _context.Database.CloseConnection();
        _context.Dispose();
    }
}
