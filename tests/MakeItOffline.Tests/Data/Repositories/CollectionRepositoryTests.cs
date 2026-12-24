using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Fixtures;
using Xunit;

namespace MakeItOffline.Tests.Data.Repositories;

/// <summary>
/// Tests for CollectionRepository
/// Following TDD approach - tests written before implementation
/// </summary>
public class CollectionRepositoryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly CollectionRepository _repository;

    public CollectionRepositoryTests()
    {
        // Create in-memory database
        _connection = TestDatabase.InMemory();
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection.ConnectionString)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _contextFactory = new TestDbContextFactory(options);

        _repository = new CollectionRepository(_contextFactory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    #region GetByIdAsync Tests

    [Fact]
    public async Task GetByIdAsync_WhenCollectionExists_ShouldReturnCollection()
    {
        // Arrange
        var collection = new Collection
        {
            Name = "Test Collection",
            Description = "Test Description",
            Color = "#FF5733",
            CreatedAt = DateTime.UtcNow
        };
        _context.Collections.Add(collection);
        await _context.SaveChangesAsync();

        // Act
        var result = await _repository.GetByIdAsync(collection.Id);

        // Assert
        result.Should().NotBeNull();
        result!.Id.Should().Be(collection.Id);
        result.Name.Should().Be("Test Collection");
        result.Description.Should().Be("Test Description");
        result.Color.Should().Be("#FF5733");
    }

    [Fact]
    public async Task GetByIdAsync_WhenCollectionDoesNotExist_ShouldReturnNull()
    {
        // Act
        var result = await _repository.GetByIdAsync(999);

        // Assert
        result.Should().BeNull();
    }

    #endregion

    #region GetAllAsync Tests

    [Fact]
    public async Task GetAllAsync_ShouldReturnAllCollections()
    {
        // Arrange
        _context.Collections.AddRange(
            new Collection { Name = "Collection 1", CreatedAt = DateTime.UtcNow },
            new Collection { Name = "Collection 2", CreatedAt = DateTime.UtcNow },
            new Collection { Name = "Collection 3", CreatedAt = DateTime.UtcNow }
        );
        await _context.SaveChangesAsync();

        // Act
        var results = await _repository.GetAllAsync();

        // Assert
        results.Should().HaveCount(3);
        results.Should().Contain(c => c.Name == "Collection 1");
        results.Should().Contain(c => c.Name == "Collection 2");
        results.Should().Contain(c => c.Name == "Collection 3");
    }

    [Fact]
    public async Task GetAllAsync_WhenNoCollections_ShouldReturnEmptyList()
    {
        // Act
        var results = await _repository.GetAllAsync();

        // Assert
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task GetAllAsync_ShouldOrderByName()
    {
        // Arrange
        _context.Collections.AddRange(
            new Collection { Name = "Zebra Collection", CreatedAt = DateTime.UtcNow },
            new Collection { Name = "Alpha Collection", CreatedAt = DateTime.UtcNow },
            new Collection { Name = "Bravo Collection", CreatedAt = DateTime.UtcNow }
        );
        await _context.SaveChangesAsync();

        // Act
        var results = (await _repository.GetAllAsync()).ToList();

        // Assert
        results.Should().HaveCount(3);
        results[0].Name.Should().Be("Alpha Collection");
        results[1].Name.Should().Be("Bravo Collection");
        results[2].Name.Should().Be("Zebra Collection");
    }

    #endregion

    #region CreateAsync Tests

    [Fact]
    public async Task CreateAsync_WithNameOnly_ShouldCreateCollection()
    {
        // Act
        var result = await _repository.CreateAsync("My Collection");

        // Assert
        result.Id.Should().BeGreaterThan(0);
        result.Name.Should().Be("My Collection");
        result.Description.Should().BeNull();
        result.Color.Should().BeNull();
        result.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
        result.UpdatedAt.Should().BeNull();
    }

    [Fact]
    public async Task CreateAsync_WithAllParameters_ShouldCreateCollectionWithAllProperties()
    {
        // Act
        var result = await _repository.CreateAsync(
            "Full Collection",
            "This is a full collection",
            "#3498db"
        );

        // Assert
        result.Id.Should().BeGreaterThan(0);
        result.Name.Should().Be("Full Collection");
        result.Description.Should().Be("This is a full collection");
        result.Color.Should().Be("#3498db");
        result.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CreateAsync_WithEmptyName_ShouldThrowArgumentException()
    {
        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _repository.CreateAsync(string.Empty));
    }

    [Fact]
    public async Task CreateAsync_WithWhitespaceName_ShouldThrowArgumentException()
    {
        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _repository.CreateAsync("   "));
    }

    #endregion

    #region UpdateAsync Tests

    [Fact]
    public async Task UpdateAsync_ShouldUpdateCollectionProperties()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Original Name");

        // Act
        collection.Name = "Updated Name";
        collection.Description = "Updated Description";
        collection.Color = "#e74c3c";
        await _repository.UpdateAsync(collection);

        // Assert
        var updated = await _repository.GetByIdAsync(collection.Id);
        updated!.Name.Should().Be("Updated Name");
        updated.Description.Should().Be("Updated Description");
        updated.Color.Should().Be("#e74c3c");
        updated.UpdatedAt.Should().NotBeNull();
        updated.UpdatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task UpdateAsync_ShouldUpdateUpdatedAtTimestamp()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Test");
        var originalCreatedAt = collection.CreatedAt;

        await Task.Delay(100); // Small delay to ensure timestamp difference

        // Act
        collection.Description = "Modified";
        await _repository.UpdateAsync(collection);

        // Assert
        var updated = await _repository.GetByIdAsync(collection.Id);
        updated!.CreatedAt.Should().Be(originalCreatedAt); // CreatedAt should not change
        updated.UpdatedAt.Should().NotBeNull();
        updated.UpdatedAt.Should().BeAfter(originalCreatedAt);
    }

    [Fact]
    public async Task UpdateAsync_WithNonExistentCollection_ShouldThrowDbUpdateConcurrencyException()
    {
        // Arrange
        var collection = new Collection
        {
            Id = 999,
            Name = "Non-existent",
            CreatedAt = DateTime.UtcNow
        };

        // Act & Assert
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            _repository.UpdateAsync(collection));
    }

    #endregion

    #region DeleteAsync Tests

    [Fact]
    public async Task DeleteAsync_ShouldRemoveCollection()
    {
        // Arrange
        var collection = await _repository.CreateAsync("To Delete");

        // Act
        await _repository.DeleteAsync(collection.Id);

        // Assert
        var result = await _repository.GetByIdAsync(collection.Id);
        result.Should().BeNull();
    }

    [Fact]
    public async Task DeleteAsync_WithNonExistentId_ShouldNotThrow()
    {
        // Act
        var act = async () => await _repository.DeleteAsync(999);

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task DeleteAsync_ShouldRemoveVideoRelationships()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Collection with Videos");
        var video = new Video
        {
            Url = "https://youtube.com/watch?v=test",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        await _repository.AddVideoToCollectionAsync(collection.Id, video.Id);

        // Act
        await _repository.DeleteAsync(collection.Id);

        // Assert
        var videoStillExists = await _context.Videos.FindAsync(video.Id);
        videoStillExists.Should().NotBeNull(); // Video should still exist

        var collectionGone = await _repository.GetByIdAsync(collection.Id);
        collectionGone.Should().BeNull();
    }

    #endregion

    #region AddVideoToCollectionAsync Tests

    [Fact]
    public async Task AddVideoToCollectionAsync_ShouldAddVideoToCollection()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Test Collection");
        var video = new Video
        {
            Url = "https://youtube.com/watch?v=abc123",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        // Act
        await _repository.AddVideoToCollectionAsync(collection.Id, video.Id);

        // Assert
        var videos = await _repository.GetVideosInCollectionAsync(collection.Id, 0, 100);
        videos.Should().HaveCount(1);
        videos.First().Id.Should().Be(video.Id);
    }

    [Fact]
    public async Task AddVideoToCollectionAsync_WithMultipleVideos_ShouldAddAllVideos()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Multi Video Collection");
        var video1 = new Video
        {
            Url = "https://youtube.com/watch?v=video1",
            Title = "Video 1",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        var video2 = new Video
        {
            Url = "https://youtube.com/watch?v=video2",
            Title = "Video 2",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.AddRange(video1, video2);
        await _context.SaveChangesAsync();

        // Act
        await _repository.AddVideoToCollectionAsync(collection.Id, video1.Id);
        await _repository.AddVideoToCollectionAsync(collection.Id, video2.Id);

        // Assert
        var count = await _repository.GetVideoCountAsync(collection.Id);
        count.Should().Be(2);
    }

    [Fact]
    public async Task AddVideoToCollectionAsync_WithSameVideoTwice_ShouldNotDuplicate()
    {
        // Arrange
        var collection = await _repository.CreateAsync("No Duplicates");
        var video = new Video
        {
            Url = "https://youtube.com/watch?v=duplicate",
            Title = "Duplicate Test",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        // Act
        await _repository.AddVideoToCollectionAsync(collection.Id, video.Id);
        await _repository.AddVideoToCollectionAsync(collection.Id, video.Id);

        // Assert
        var count = await _repository.GetVideoCountAsync(collection.Id);
        count.Should().Be(1);
    }

    [Fact]
    public async Task AddVideoToCollectionAsync_WithNonExistentCollection_ShouldThrowInvalidOperationException()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://youtube.com/watch?v=orphan",
            Title = "Orphan Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _repository.AddVideoToCollectionAsync(999, video.Id));
    }

    [Fact]
    public async Task AddVideoToCollectionAsync_WithNonExistentVideo_ShouldThrowInvalidOperationException()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Test");

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _repository.AddVideoToCollectionAsync(collection.Id, 999));
    }

    #endregion

    #region RemoveVideoFromCollectionAsync Tests

    [Fact]
    public async Task RemoveVideoFromCollectionAsync_ShouldRemoveVideoFromCollection()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Test Collection");
        var video = new Video
        {
            Url = "https://youtube.com/watch?v=remove",
            Title = "To Remove",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        await _repository.AddVideoToCollectionAsync(collection.Id, video.Id);

        // Act
        await _repository.RemoveVideoFromCollectionAsync(collection.Id, video.Id);

        // Assert
        var count = await _repository.GetVideoCountAsync(collection.Id);
        count.Should().Be(0);
    }

    [Fact]
    public async Task RemoveVideoFromCollectionAsync_ShouldNotDeleteVideo()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Test Collection");
        var video = new Video
        {
            Url = "https://youtube.com/watch?v=preserve",
            Title = "Preserve Me",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        await _repository.AddVideoToCollectionAsync(collection.Id, video.Id);

        // Act
        await _repository.RemoveVideoFromCollectionAsync(collection.Id, video.Id);

        // Assert
        var videoStillExists = await _context.Videos.FindAsync(video.Id);
        videoStillExists.Should().NotBeNull();
    }

    [Fact]
    public async Task RemoveVideoFromCollectionAsync_WithNonExistentRelationship_ShouldNotThrow()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Test");
        var video = new Video
        {
            Url = "https://youtube.com/watch?v=notincollection",
            Title = "Not in collection",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        // Act
        var act = async () => await _repository.RemoveVideoFromCollectionAsync(collection.Id, video.Id);

        // Assert
        await act.Should().NotThrowAsync();
    }

    #endregion

    #region GetVideosInCollectionAsync Tests

    [Fact]
    public async Task GetVideosInCollectionAsync_ShouldReturnVideosInCollection()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Test Collection");
        var video1 = new Video
        {
            Url = "https://youtube.com/watch?v=vid1",
            Title = "Video 1",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        var video2 = new Video
        {
            Url = "https://youtube.com/watch?v=vid2",
            Title = "Video 2",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.AddRange(video1, video2);
        await _context.SaveChangesAsync();

        await _repository.AddVideoToCollectionAsync(collection.Id, video1.Id);
        await _repository.AddVideoToCollectionAsync(collection.Id, video2.Id);

        // Act
        var results = (await _repository.GetVideosInCollectionAsync(collection.Id, 0, 100)).ToList();

        // Assert
        results.Should().HaveCount(2);
        results.Should().Contain(v => v.Title == "Video 1");
        results.Should().Contain(v => v.Title == "Video 2");
    }

    [Fact]
    public async Task GetVideosInCollectionAsync_WithPagination_ShouldReturnCorrectPage()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Paginated Collection");
        for (int i = 1; i <= 10; i++)
        {
            var video = new Video
            {
                Url = $"https://youtube.com/watch?v=vid{i}",
                Title = $"Video {i}",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow
            };
            _context.Videos.Add(video);
            await _context.SaveChangesAsync();
            await _repository.AddVideoToCollectionAsync(collection.Id, video.Id);
        }

        // Act - Get page 2 (skip 5, take 5)
        var results = (await _repository.GetVideosInCollectionAsync(collection.Id, 5, 5)).ToList();

        // Assert
        results.Should().HaveCount(5);
    }

    [Fact]
    public async Task GetVideosInCollectionAsync_WithEmptyCollection_ShouldReturnEmptyList()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Empty Collection");

        // Act
        var results = await _repository.GetVideosInCollectionAsync(collection.Id, 0, 100);

        // Assert
        results.Should().BeEmpty();
    }

    #endregion

    #region GetVideoCountAsync Tests

    [Fact]
    public async Task GetVideoCountAsync_ShouldReturnCorrectCount()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Count Test");
        for (int i = 1; i <= 7; i++)
        {
            var video = new Video
            {
                Url = $"https://youtube.com/watch?v=count{i}",
                Title = $"Video {i}",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow
            };
            _context.Videos.Add(video);
            await _context.SaveChangesAsync();
            await _repository.AddVideoToCollectionAsync(collection.Id, video.Id);
        }

        // Act
        var count = await _repository.GetVideoCountAsync(collection.Id);

        // Assert
        count.Should().Be(7);
    }

    [Fact]
    public async Task GetVideoCountAsync_WithEmptyCollection_ShouldReturnZero()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Empty");

        // Act
        var count = await _repository.GetVideoCountAsync(collection.Id);

        // Assert
        count.Should().Be(0);
    }

    [Fact]
    public async Task GetVideoCountAsync_WithNonExistentCollection_ShouldReturnZero()
    {
        // Act
        var count = await _repository.GetVideoCountAsync(999);

        // Assert
        count.Should().Be(0);
    }

    #endregion

    #region Many-to-Many Relationship Tests

    [Fact]
    public async Task Video_CanBelongToMultipleCollections()
    {
        // Arrange
        var collection1 = await _repository.CreateAsync("Collection 1");
        var collection2 = await _repository.CreateAsync("Collection 2");
        var video = new Video
        {
            Url = "https://youtube.com/watch?v=multi",
            Title = "Multi-Collection Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        // Act
        await _repository.AddVideoToCollectionAsync(collection1.Id, video.Id);
        await _repository.AddVideoToCollectionAsync(collection2.Id, video.Id);

        // Assert
        var count1 = await _repository.GetVideoCountAsync(collection1.Id);
        var count2 = await _repository.GetVideoCountAsync(collection2.Id);
        count1.Should().Be(1);
        count2.Should().Be(1);
    }

    [Fact]
    public async Task Collection_CanContainMultipleVideos()
    {
        // Arrange
        var collection = await _repository.CreateAsync("Multi-Video Collection");
        var video1 = new Video
        {
            Url = "https://youtube.com/watch?v=v1",
            Title = "Video 1",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        var video2 = new Video
        {
            Url = "https://youtube.com/watch?v=v2",
            Title = "Video 2",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        var video3 = new Video
        {
            Url = "https://youtube.com/watch?v=v3",
            Title = "Video 3",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.AddRange(video1, video2, video3);
        await _context.SaveChangesAsync();

        // Act
        await _repository.AddVideoToCollectionAsync(collection.Id, video1.Id);
        await _repository.AddVideoToCollectionAsync(collection.Id, video2.Id);
        await _repository.AddVideoToCollectionAsync(collection.Id, video3.Id);

        // Assert
        var count = await _repository.GetVideoCountAsync(collection.Id);
        count.Should().Be(3);
    }

    #endregion
}
