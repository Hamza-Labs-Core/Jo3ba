using FluentAssertions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Search;
using MakeItOffline.Avalonia.Services.Search;
using Data = MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Tests.Services;

public class SearchServiceTests : IDisposable
{
    private readonly MakeItOfflineDbContext _context;
    private readonly SearchService _searchService;
    private readonly Mock<ILogger<SearchService>> _loggerMock;

    public SearchServiceTests()
    {
        // Set up in-memory SQLite database for testing
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite("DataSource=:memory:")
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.OpenConnection();
        _context.Database.EnsureCreated();

        // Initialize FTS5 tables
        InitializeFts5Tables();

        _loggerMock = new Mock<ILogger<SearchService>>();
        _searchService = new SearchService(_context, _loggerMock.Object);
    }

    private void InitializeFts5Tables()
    {
        // The same index, triggers and indexes as the application makes on start
        new LibraryIndexSetup(_context).RunAsync().GetAwaiter().GetResult();
    }

    #region Basic Search Tests

    [Fact]
    public async Task SearchAsync_WithSimpleQuery_ReturnsMatchingVideos()
    {
        // Arrange
        await SeedTestData();
        var query = "programming";

        // Act
        var results = await _searchService.SearchAsync(query);

        // Assert
        Assert.NotNull(results);
        Assert.Equal(2, results.Count());
        Assert.All(results, r =>
        {
            var hasProgramming = r.Video.Title.ToLower().Contains("programming") ||
                                 (r.Video.Description?.ToLower().Contains("programming") ?? false);
            Assert.True(hasProgramming);
        });
    }

    [Fact]
    public async Task SearchAsync_WithNoMatches_ReturnsEmpty()
    {
        // Arrange
        await SeedTestData();
        var query = "nonexistent";

        // Act
        var results = await _searchService.SearchAsync(query);

        // Assert
        Assert.NotNull(results);
        Assert.Empty(results);
    }

    [Fact]
    public async Task SearchAsync_WithEmptyQuery_ReturnsAllVideos()
    {
        // Arrange
        await SeedTestData();
        var query = "";

        // Act
        var results = await _searchService.SearchAsync(query);

        // Assert
        Assert.NotNull(results);
        Assert.Equal(5, results.Count());
    }

    [Fact]
    public async Task SearchAsync_IsCaseInsensitive()
    {
        // Arrange
        await SeedTestData();

        // Act
        var resultsLower = await _searchService.SearchAsync("python");
        var resultsUpper = await _searchService.SearchAsync("PYTHON");
        var resultsMixed = await _searchService.SearchAsync("PyThOn");

        // Assert
        Assert.Equal(resultsLower.Count(), resultsUpper.Count());
        Assert.Equal(resultsLower.Count(), resultsMixed.Count());
    }

    #endregion

    #region Advanced Query Syntax Tests

    [Fact]
    public async Task SearchAsync_WithPhraseQuery_ReturnsExactMatches()
    {
        // Arrange
        await SeedTestData();
        var query = "\"C# programming\"";

        // Act
        var results = await _searchService.SearchAsync(query);

        // Assert
        Assert.Single(results);
        Assert.Contains("C# programming", results.First().Video.Title);
    }

    [Fact]
    public async Task SearchAsync_WithAndOperator_ReturnsIntersection()
    {
        // Arrange
        await SeedTestData();
        var query = "programming AND tutorial";

        // Act
        var results = await _searchService.SearchAsync(query);

        // Assert
        Assert.Single(results);
        var video = results.First().Video;
        Assert.Contains("programming", video.Title.ToLower());
        Assert.Contains("tutorial", video.Title.ToLower());
    }

    [Fact]
    public async Task SearchAsync_WithOrOperator_ReturnsUnion()
    {
        // Arrange
        await SeedTestData();
        var query = "Python OR JavaScript";

        // Act
        var results = await _searchService.SearchAsync(query);

        // Assert: the two titles, and the web tutorial whose description names JavaScript
        Assert.Equal(3, results.Count());
        Assert.All(results, r =>
            Assert.Contains(new[] { "python", "javascript" },
                keyword => (r.Video.Title + " " + r.Video.Description).ToLower().Contains(keyword)));
    }

    [Fact]
    public async Task SearchAsync_WithNotOperator_ExcludesResults()
    {
        // Arrange
        await SeedTestData();
        var query = "programming NOT Python";

        // Act
        var results = await _searchService.SearchAsync(query);

        // Assert
        Assert.Single(results);
        Assert.DoesNotContain("Python", results.First().Video.Title);
        Assert.Contains("programming", results.First().Video.Title.ToLower());
    }

    [Fact]
    public async Task SearchAsync_WithFieldSpecificSearch_SearchesOnlySpecifiedField()
    {
        // Arrange
        await SeedTestData();
        var query = "channel:TechGuru";

        // Act
        var results = await _searchService.SearchAsync(query);

        // Assert
        Assert.Equal(2, results.Count());
        Assert.All(results, r => Assert.Equal("TechGuru", r.Video.Uploader));
    }

    #endregion

    #region Filter Tests

    [Fact]
    public async Task SearchAsync_WithDateFilter_ReturnsVideosInRange()
    {
        // Arrange
        await SeedTestData();
        var filters = new SearchFilters
        {
            StartDate = new DateTime(2024, 1, 1),
            EndDate = new DateTime(2024, 6, 30)
        };

        // Act
        var results = await _searchService.SearchAsync("", filters);

        // Assert (SeedTestData has 3 videos in Jan-Jun 2024: Feb 28, Mar 15, May 20)
        Assert.Equal(3, results.Count());
        Assert.All(results, r =>
        {
            Assert.NotNull(r.Video.UploadDate);
            Assert.InRange(r.Video.UploadDate.Value, filters.StartDate.Value, filters.EndDate.Value);
        });
    }

    [Fact]
    public async Task SearchAsync_WithDurationFilter_ReturnsVideosInRange()
    {
        // Arrange
        await SeedTestData();
        var filters = new SearchFilters
        {
            MinDuration = TimeSpan.FromMinutes(10),
            MaxDuration = TimeSpan.FromMinutes(30)
        };

        // Act
        var results = await _searchService.SearchAsync("", filters);

        // Assert (SeedTestData has 4 videos between 10 and 30 min: 15m, 25m, 20m, 30m)
        Assert.Equal(4, results.Count());
        Assert.All(results, r =>
        {
            Assert.NotNull(r.Video.Duration);
            Assert.InRange(r.Video.Duration.Value, filters.MinDuration.Value, filters.MaxDuration.Value);
        });
    }

    [Fact]
    public async Task SearchAsync_WithSizeFilter_ReturnsVideosInRange()
    {
        // Arrange
        await SeedTestData();
        var filters = new SearchFilters
        {
            MinFileSize = 50 * 1024 * 1024, // 50 MB
            MaxFileSize = 150 * 1024 * 1024 // 150 MB
        };

        // Act
        var results = await _searchService.SearchAsync("", filters);

        // Assert (SeedTestData has 4 videos in 50-150 MB: 80MB, 100MB, 120MB, 150MB)
        Assert.Equal(4, results.Count());
        Assert.All(results, r =>
        {
            Assert.NotNull(r.Video.FileSizeBytes);
            Assert.InRange(r.Video.FileSizeBytes.Value, filters.MinFileSize.Value, filters.MaxFileSize.Value);
        });
    }

    [Fact]
    public async Task SearchAsync_WithStatusFilter_ReturnsVideosWithStatus()
    {
        // Arrange
        await SeedTestData();
        var filters = new SearchFilters
        {
            Statuses = new[] { MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete }
        };

        // Act
        var results = await _searchService.SearchAsync("", filters);

        // Assert
        Assert.Equal(3, results.Count());
        Assert.All(results, r => Assert.Equal(MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete, r.Video.Status));
    }

    [Fact]
    public async Task SearchAsync_WithTagFilter_ReturnsVideosWithTags()
    {
        // Arrange
        await SeedTestData();
        var filters = new SearchFilters
        {
            Tags = new[] { "tutorial" }
        };

        // Act
        var results = await _searchService.SearchAsync("", filters);

        // Assert
        Assert.Equal(2, results.Count());
        Assert.All(results, r =>
            Assert.Contains(r.Video.Tags, t => t.Name == "tutorial"));
    }

    #endregion

    #region Sorting Tests

    [Fact]
    public async Task SearchAsync_SortByRelevance_ReturnsSortedByScore()
    {
        // Arrange
        await SeedTestData();
        var sortOptions = new SearchSortOptions
        {
            SortBy = SearchSortField.Relevance,
            Descending = true
        };

        // Act
        var results = await _searchService.SearchAsync("programming", null, sortOptions);

        // Assert
        var scores = results.Select(r => r.Score).ToList();
        Assert.Equal(scores.OrderByDescending(s => s), scores);
    }

    [Fact]
    public async Task SearchAsync_SortByDate_ReturnsSortedByDate()
    {
        // Arrange
        await SeedTestData();
        var sortOptions = new SearchSortOptions
        {
            SortBy = SearchSortField.Date,
            Descending = true
        };

        // Act
        var results = await _searchService.SearchAsync("", null, sortOptions);

        // Assert
        var dates = results.Select(r => r.Video.UploadDate ?? r.Video.CreatedAt).ToList();
        Assert.Equal(dates.OrderByDescending(d => d), dates);
    }

    [Fact]
    public async Task SearchAsync_SortByDuration_ReturnsSortedByDuration()
    {
        // Arrange
        await SeedTestData();
        var sortOptions = new SearchSortOptions
        {
            SortBy = SearchSortField.Duration,
            Descending = false
        };

        // Act
        var results = await _searchService.SearchAsync("", null, sortOptions);

        // Assert
        var durations = results.Select(r => r.Video.Duration ?? TimeSpan.Zero).ToList();
        Assert.Equal(durations.OrderBy(d => d), durations);
    }

    #endregion

    #region Highlighting Tests

    [Fact]
    public async Task SearchAsync_WithHighlighting_ReturnsHighlightedSnippets()
    {
        // Arrange
        await SeedTestData();
        var query = "Python";

        // Act
        var results = await _searchService.SearchAsync(query, highlightResults: true);

        // Assert
        var result = results.First();
        Assert.NotNull(result.HighlightedTitle);
        Assert.Contains("<mark>", result.HighlightedTitle);
        Assert.Contains("</mark>", result.HighlightedTitle);
        Assert.Contains("<mark>Python</mark>", result.HighlightedTitle);
    }

    #endregion

    #region Suggestion Tests

    [Fact]
    public async Task GetSuggestionsAsync_WithPartialQuery_ReturnsSuggestions()
    {
        // Arrange
        await SeedTestData();
        var partialQuery = "prog";

        // Act
        var suggestions = await _searchService.GetSuggestionsAsync(partialQuery);

        // Assert
        Assert.NotNull(suggestions);
        Assert.Contains(suggestions, s => s.StartsWith("prog", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("programming", suggestions, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetSuggestionsAsync_LimitsResults()
    {
        // Arrange
        await SeedTestData();
        var partialQuery = "p";
        var maxSuggestions = 3;

        // Act
        var suggestions = await _searchService.GetSuggestionsAsync(partialQuery, maxSuggestions);

        // Assert
        Assert.NotNull(suggestions);
        Assert.True(suggestions.Count() <= maxSuggestions);
    }

    #endregion

    #region Search History Tests

    [Fact]
    public async Task SaveSearchAsync_SavesSearchQuery()
    {
        // Arrange
        var query = "test query";

        // Act
        await _searchService.SaveSearchAsync(query);

        // Assert
        var savedSearch = await _context.SavedSearches
            .FirstOrDefaultAsync(s => s.Query == query);
        Assert.NotNull(savedSearch);
        Assert.Equal(query, savedSearch.Query);
    }

    [Fact]
    public async Task SaveSearchAsync_WithFilters_SavesFilters()
    {
        // Arrange
        var query = "test";
        var filters = new SearchFilters
        {
            MinDuration = TimeSpan.FromMinutes(10),
            Tags = new[] { "tutorial" }
        };

        // Act
        await _searchService.SaveSearchAsync(query, filters, "My Search");

        // Assert
        var savedSearch = await _context.SavedSearches
            .FirstOrDefaultAsync(s => s.Name == "My Search");
        Assert.NotNull(savedSearch);
        Assert.NotNull(savedSearch.FiltersJson);
        Assert.Contains("MinDuration", savedSearch.FiltersJson);
        Assert.Contains("tutorial", savedSearch.FiltersJson);
    }

    [Fact]
    public async Task GetSavedSearchesAsync_ReturnsAllSavedSearches()
    {
        // Arrange
        await _searchService.SaveSearchAsync("query1", name: "Search 1");
        await _searchService.SaveSearchAsync("query2", name: "Search 2");

        // Act
        var savedSearches = await _searchService.GetSavedSearchesAsync();

        // Assert
        Assert.Equal(2, savedSearches.Count());
        Assert.Contains(savedSearches, s => s.Name == "Search 1");
        Assert.Contains(savedSearches, s => s.Name == "Search 2");
    }

    [Fact]
    public async Task RecordSearchHistoryAsync_RecordsSearch()
    {
        // Arrange
        var query = "history test";

        // Act
        await _searchService.RecordSearchHistoryAsync(query);

        // Assert
        var history = await _context.SearchHistories
            .FirstOrDefaultAsync(h => h.Query == query);
        Assert.NotNull(history);
        Assert.Equal(query, history.Query);
    }

    [Fact]
    public async Task GetSearchHistoryAsync_ReturnsRecentSearches()
    {
        // Arrange
        await _searchService.RecordSearchHistoryAsync("search1");
        await Task.Delay(10);
        await _searchService.RecordSearchHistoryAsync("search2");
        await Task.Delay(10);
        await _searchService.RecordSearchHistoryAsync("search3");

        // Act
        var history = await _searchService.GetSearchHistoryAsync(2);

        // Assert
        Assert.Equal(2, history.Count());
        var queries = history.Select(h => h.Query).ToList();
        Assert.Equal(new[] { "search3", "search2" }, queries);
    }

    #endregion

    #region Large Dataset Tests

    // How fast these run is measured in Performance/SearchServiceTimingTests, which CI does not run: a time limit
    // here failed whenever the test machine was busy.

    [Fact]
    public async Task SearchAsync_WithLargeDataset_ReturnsEveryMatch()
    {
        await SeedLargeDataset(1000);

        var results = (await _searchService.SearchAsync("video")).ToList();

        // Every seeded title starts with "Video"
        results.Should().NotBeEmpty();
        results.Should().OnlyContain(r => r.Video.Title.StartsWith("Video "));
    }

    [Fact]
    public async Task GetSuggestionsAsync_WithLargeDataset_ReturnsSuggestions()
    {
        await SeedLargeDataset(1000);

        var suggestions = await _searchService.GetSuggestionsAsync("vid");

        suggestions.Should().NotBeEmpty();
    }

    #endregion

    #region Index Tests

    [Fact]
    public async Task SearchAsync_WithTheIndex_ShouldNotFallBack()
    {
        await SeedTestData();
        (await LibraryIndexSetup.IsSearchIndexReadyAsync(_context)).Should().BeTrue();

        var results = await _searchService.SearchAsync("programming");

        results.Should().NotBeEmpty();
        _loggerMock.Verify(l => l.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Never);
    }

    [Fact]
    public async Task RebuildSearchIndexAsync_ShouldKeepResults()
    {
        await SeedTestData();
        var before = (await _searchService.SearchAsync("programming")).Count();

        await _searchService.RebuildSearchIndexAsync();

        (await _searchService.SearchAsync("programming")).Should().HaveCount(before);
    }

    #endregion

    #region Helper Methods

    private async Task SeedTestData()
    {
        var tag1 = new Tag { Name = "tutorial" };
        var tag2 = new Tag { Name = "programming" };
        var tag3 = new Tag { Name = "web" };

        _context.Tags.AddRange(tag1, tag2, tag3);

        var videos = new[]
        {
            new Video
            {
                Title = "Python programming tutorial",
                Url = "https://youtube.com/watch?v=1",
                Description = "Learn Python programming from scratch",
                Uploader = "TechGuru",
                UploadDate = new DateTime(2024, 3, 15),
                Duration = TimeSpan.FromMinutes(15),
                FileSizeBytes = 100 * 1024 * 1024, // 100 MB
                Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete,
                CreatedAt = DateTime.Now,
                Tags = new List<Tag> { tag1, tag2 }
            },
            new Video
            {
                Title = "C# programming basics",
                Url = "https://youtube.com/watch?v=2",
                Description = "Introduction to C# and .NET",
                Uploader = "CodeMaster",
                UploadDate = new DateTime(2024, 5, 20),
                Duration = TimeSpan.FromMinutes(25),
                FileSizeBytes = 150 * 1024 * 1024, // 150 MB
                Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete,
                CreatedAt = DateTime.Now,
                Tags = new List<Tag> { tag2 }
            },
            new Video
            {
                Title = "JavaScript for beginners",
                Url = "https://youtube.com/watch?v=3",
                Description = "Learn JavaScript step by step",
                Uploader = "WebDev",
                UploadDate = new DateTime(2024, 7, 10),
                Duration = TimeSpan.FromMinutes(20),
                FileSizeBytes = 80 * 1024 * 1024, // 80 MB
                Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete,
                CreatedAt = DateTime.Now,
                Tags = new List<Tag> { tag3 }
            },
            new Video
            {
                Title = "Machine Learning with TensorFlow",
                Url = "https://youtube.com/watch?v=4",
                Description = "Deep dive into ML concepts",
                Uploader = "TechGuru",
                UploadDate = new DateTime(2024, 8, 5),
                Duration = TimeSpan.FromMinutes(45),
                FileSizeBytes = 200 * 1024 * 1024, // 200 MB
                Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued,
                CreatedAt = DateTime.Now
            },
            new Video
            {
                Title = "Web Development tutorial",
                Url = "https://youtube.com/watch?v=5",
                Description = "HTML, CSS, and JavaScript",
                Uploader = "WebMaster",
                UploadDate = new DateTime(2024, 2, 28),
                Duration = TimeSpan.FromMinutes(30),
                FileSizeBytes = 120 * 1024 * 1024, // 120 MB
                Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Failed,
                ErrorMessage = "Network error",
                CreatedAt = DateTime.Now,
                Tags = new List<Tag> { tag1, tag3 }
            }
        };

        _context.Videos.AddRange(videos);
        await _context.SaveChangesAsync();
    }

    private async Task SeedLargeDataset(int count)
    {
        var videos = new List<Video>();
        var random = new Random(42); // Fixed seed for reproducibility

        for (int i = 1; i <= count; i++)
        {
            videos.Add(new Video
            {
                Title = $"Video {i} - {GetRandomWords(random, 3)}",
                Url = $"https://youtube.com/watch?v={i}",
                Description = $"Description for video {i} - {GetRandomWords(random, 10)}",
                Uploader = $"Channel{random.Next(1, 20)}",
                UploadDate = DateTime.Now.AddDays(-random.Next(1, 365)),
                Duration = TimeSpan.FromMinutes(random.Next(1, 120)),
                FileSizeBytes = random.Next(10, 500) * 1024 * 1024,
                Status = (MakeItOffline.Avalonia.Models.Data.DownloadStatus)random.Next(0, 4),
                CreatedAt = DateTime.Now.AddDays(-random.Next(1, 30))
            });
        }

        _context.Videos.AddRange(videos);
        await _context.SaveChangesAsync();
    }

    private string GetRandomWords(Random random, int count)
    {
        var words = new[] { "tutorial", "programming", "video", "learn", "course",
            "guide", "introduction", "advanced", "beginner", "expert", "master",
            "professional", "complete", "ultimate", "best", "top" };

        var selected = new List<string>();
        for (int i = 0; i < count; i++)
        {
            selected.Add(words[random.Next(words.Length)]);
        }

        return string.Join(" ", selected);
    }

    #endregion

    public void Dispose()
    {
        _context?.Database?.CloseConnection();
        _context?.Dispose();
    }
}