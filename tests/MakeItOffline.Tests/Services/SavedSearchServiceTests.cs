using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Search;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;
using Moq;
using MakeItOffline.Tests.Fixtures;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class SavedSearchServiceTests : IDisposable
{
    private readonly MakeItOfflineDbContext _dbContext;
    private readonly DbContextOptions<MakeItOfflineDbContext> _options;
    private readonly SavedSearchService _service;
    private readonly Mock<ILoggerService> _mockLogger;

    public SavedSearchServiceTests()
    {
        _mockLogger = new Mock<ILoggerService>();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseInMemoryDatabase(databaseName: $"SavedSearchServiceTestDb_{Guid.NewGuid()}")
            .Options;

        _options = options;
        _dbContext = new MakeItOfflineDbContext(options);
        _service = new SavedSearchService(new TestDbContextFactory(options), _mockLogger.Object);
    }

    [Fact]
    public async Task LoadAsync_WithNoData_ShouldReturnEmptyList()
    {
        // Act
        var searches = await _service.LoadAsync();

        // Assert
        searches.Should().BeEmpty();
    }

    [Fact]
    public async Task AddAsync_ShouldAddSearchAndPersist()
    {
        // Arrange
        var search = new SavedSearch
        {
            Name = "Test Search",
            Query = "test query",
            FiltersJson = JsonSerializer.Serialize(new SearchFilter { Query = "test" })
        };

        // Act
        var added = await _service.AddAsync(search);
        var loaded = await _service.LoadAsync();

        // Assert
        added.Should().NotBeNull();
        added.Id.Should().BeGreaterThan(0);
        loaded.Should().ContainSingle();
        loaded.First().Name.Should().Be("Test Search");
    }

    [Fact]
    public async Task AddAsync_WithEmptyName_ShouldThrowException()
    {
        // Arrange
        var search = new SavedSearch
        {
            Name = "",
            Query = "test"
        };

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(
            async () => await _service.AddAsync(search));
    }

    [Fact]
    public async Task DeleteAsync_ShouldRemoveSearch()
    {
        // Arrange
        var search = new SavedSearch
        {
            Name = "To Delete",
            Query = "test"
        };
        await _service.AddAsync(search);

        // Act
        await _service.DeleteAsync(search.Id);
        var loaded = await _service.LoadAsync();

        // Assert
        loaded.Should().BeEmpty();
    }

    [Fact]
    public async Task MarkAsUsedAsync_ShouldUpdateLastUsedAndUseCount()
    {
        // Arrange
        var search = new SavedSearch
        {
            Name = "Test Search",
            Query = "test",
            UseCount = 0
        };
        await _service.AddAsync(search);

        // Act
        await _service.MarkAsUsedAsync(search.Id);
        var updated = await _service.GetByIdAsync(search.Id);

        // Assert
        updated.Should().NotBeNull();
        updated!.UseCount.Should().Be(1);
        updated.LastUsedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task ToggleFavoriteAsync_ShouldToggleFavoriteStatus()
    {
        // Arrange
        var search = new SavedSearch
        {
            Name = "Test Search",
            Query = "test",
            IsFavorite = false
        };
        await _service.AddAsync(search);

        // Act
        await _service.ToggleFavoriteAsync(search.Id);
        var updated = await _service.GetByIdAsync(search.Id);

        // Assert
        updated.Should().NotBeNull();
        updated!.IsFavorite.Should().BeTrue();

        // Toggle again
        await _service.ToggleFavoriteAsync(search.Id);
        updated = await _service.GetByIdAsync(search.Id);
        updated!.IsFavorite.Should().BeFalse();
    }

    [Fact]
    public async Task Exists_ShouldReturnTrueForExistingName()
    {
        // Arrange
        var search = new SavedSearch
        {
            Name = "Unique Search",
            Query = "test"
        };
        await _service.AddAsync(search);

        // Act
        var exists = _service.Exists("Unique Search");
        var notExists = _service.Exists("Non-existent");

        // Assert
        exists.Should().BeTrue();
        notExists.Should().BeFalse();
    }

    [Fact]
    public async Task Exists_ShouldBeCaseInsensitive()
    {
        // Arrange
        var search = new SavedSearch
        {
            Name = "Test Search",
            Query = "test"
        };
        await _service.AddAsync(search);

        // Act
        var exists = _service.Exists("test search");

        // Assert
        exists.Should().BeTrue();
    }

    [Fact]
    public async Task FullLibraryFilter_ShouldRoundTrip()
    {
        var filter = new LibraryFilter
        {
            ChannelId = 3,
            LibraryFolderId = 7,
            IncludeSubfolders = false,
            TagId = 11,
            CollectionId = 13,
            FavoritesOnly = true,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Failed,
            WatchState = WatchStateFilter.Unwatched,
            SearchText = "title:\"long talk\" -music",
            IsDownloaded = false,
            Uploader = "Even",
            MinDurationSeconds = 600,
            MaxDurationSeconds = 90_000,
            MinFileSizeBytes = 1024,
            MaxFileSizeBytes = 1L << 40,
            DownloadedAfter = new DateTime(2026, 1, 31),
            DownloadedBefore = new DateTime(2026, 2, 28),
            UploadedAfter = new DateTime(2020, 5, 1),
            UploadedBefore = new DateTime(2021, 5, 1),
            Quality = "1080p",
            Format = "mp4"
        };

        var added = await _service.AddAsync(SavedLibrarySearch.Create("Long talks not watched", filter));
        var loaded = await _service.GetByIdAsync(added.Id);

        SavedLibrarySearch.ToFilter(loaded!).Should().Be(filter);
        loaded!.Query.Should().Be(filter.SearchText);
    }

    [Fact]
    public async Task OldFormatRow_ShouldStillLoad()
    {
        var old = new SearchFilter
        {
            Query = "python",
            Uploader = "Even uploader",
            MinDuration = 120,
            MaxFileSize = 5L * 1024 * 1024,
            DownloadedAfter = new DateTime(2026, 1, 31),
            Tags = "lecture, deep dive",
            Format = "webm"
        };
        var added = await _service.AddAsync(new SavedSearch { Name = "Old", Query = "python", FiltersJson = JsonSerializer.Serialize(old) });

        var filter = SavedLibrarySearch.ToFilter((await _service.GetByIdAsync(added.Id))!);

        filter.SearchText.Should().Be("python tag:\"lecture\" tag:\"deep dive\"");
        filter.Uploader.Should().Be("Even uploader");
        filter.MinDurationSeconds.Should().Be(120);
        filter.MaxFileSizeBytes.Should().Be(5L * 1024 * 1024);
        filter.DownloadedAfter.Should().Be(new DateTime(2026, 1, 31));
        filter.Format.Should().Be("webm");
    }

    [Theory]
    [InlineData(null, "only a query")]
    [InlineData("not json", "only a query")]
    [InlineData("", "only a query")]
    public void QueryOnlyOrBrokenRow_ShouldSearchForTheQuery(string? json, string query)
    {
        var filter = SavedLibrarySearch.ToFilter(new SavedSearch { Name = "x", Query = query, FiltersJson = json });

        filter.Should().Be(new LibraryFilter { SearchText = query });
    }

    [Fact]
    public async Task TwoUsersAtOnce_ShouldBothWork()
    {
        var other = new SavedSearchService(new TestDbContextFactory(_options), _mockLogger.Object);

        await Task.WhenAll(
            Enumerable.Range(0, 10).Select(i => (i % 2 == 0 ? _service : other)
                .AddAsync(SavedLibrarySearch.Create($"Search {i}", new LibraryFilter { SearchText = $"word{i}" }))));

        (await _service.LoadAsync()).Should().HaveCount(10);
        (await other.LoadAsync()).Should().HaveCount(10);
    }

    [Fact]
    public async Task Rename_ShouldChangeOnlyTheName()
    {
        var added = await _service.AddAsync(SavedLibrarySearch.Create("Before", new LibraryFilter { SearchText = "cats" }));

        await _service.RenameAsync(added.Id, "  After ");

        var loaded = await _service.GetByIdAsync(added.Id);
        loaded!.Name.Should().Be("After");
        SavedLibrarySearch.ToFilter(loaded).SearchText.Should().Be("cats");
    }

    public void Dispose()
    {
        _dbContext?.Dispose();
    }
}
