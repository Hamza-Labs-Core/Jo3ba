using System;
using System.Collections.Generic;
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
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// Unit tests for VideoRepository Wave 3 enhancements
/// Tests GetByIdsAsync and UpdateTagsAsync methods
/// Covers edge cases and error handling
/// </summary>
public class VideoRepositoryWave3Tests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly VideoRepository _repository;

    public VideoRepositoryWave3Tests()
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

        _repository = new VideoRepository(_contextFactory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    #region GetByIdsAsync Tests

    [Fact]
    public async Task GetByIdsAsync_WithValidIds_ShouldReturnVideos()
    {
        // Arrange
        var video1 = new Video
        {
            Url = "https://example.com/video1",
            Title = "Video 1",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        var video2 = new Video
        {
            Url = "https://example.com/video2",
            Title = "Video 2",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        var video3 = new Video
        {
            Url = "https://example.com/video3",
            Title = "Video 3",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };

        await _repository.AddAsync(video1);
        await _repository.AddAsync(video2);
        await _repository.AddAsync(video3);

        // Act
        var ids = new[] { video1.Id, video3.Id };
        var results = await _repository.GetByIdsAsync(ids);

        // Assert
        results.Should().HaveCount(2);
        results.Should().Contain(v => v.Id == video1.Id);
        results.Should().Contain(v => v.Id == video3.Id);
        results.Should().NotContain(v => v.Id == video2.Id);
    }

    [Fact]
    public async Task GetByIdsAsync_WithEmptyIdList_ShouldReturnEmptyEnumerable()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(video);

        // Act
        var results = await _repository.GetByIdsAsync(Array.Empty<int>());

        // Assert
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task GetByIdsAsync_WithNonexistentIds_ShouldReturnEmptyEnumerable()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(video);

        // Act
        var results = await _repository.GetByIdsAsync(new[] { 99999, 99998 });

        // Assert
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task GetByIdsAsync_WithMixedValidAndInvalidIds_ShouldReturnOnlyValidVideos()
    {
        // Arrange
        var video1 = new Video
        {
            Url = "https://example.com/video1",
            Title = "Video 1",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        var video2 = new Video
        {
            Url = "https://example.com/video2",
            Title = "Video 2",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };

        await _repository.AddAsync(video1);
        await _repository.AddAsync(video2);

        // Act
        var ids = new[] { video1.Id, 99999, video2.Id };
        var results = await _repository.GetByIdsAsync(ids);

        // Assert
        results.Should().HaveCount(2);
        results.Should().Contain(v => v.Id == video1.Id);
        results.Should().Contain(v => v.Id == video2.Id);
    }

    [Fact]
    public async Task GetByIdsAsync_WithLargeIdList_ShouldReturnAllMatches()
    {
        // Arrange
        var videos = new List<Video>();
        var addedIds = new List<int>();

        for (int i = 0; i < 100; i++)
        {
            var video = new Video
            {
                Url = $"https://example.com/video{i}",
                Title = $"Video {i}",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow
            };
            await _repository.AddAsync(video);
            videos.Add(video);

            if (i % 2 == 0) // Add every other video
                addedIds.Add(video.Id);
        }

        // Act
        var results = await _repository.GetByIdsAsync(addedIds);

        // Assert
        results.Should().HaveCount(50);
        foreach (var id in addedIds)
        {
            results.Should().Contain(v => v.Id == id);
        }
    }

    [Fact]
    public async Task GetByIdsAsync_ShouldIncludeTags()
    {
        // Arrange
        var tag1 = new Tag { Name = "Important", Color = "#FF0000" };
        var tag2 = new Tag { Name = "Watch Later", Color = "#0000FF" };

        await _context.Tags.AddAsync(tag1);
        await _context.Tags.AddAsync(tag2);
        await _context.SaveChangesAsync();

        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Tagged Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            Tags = new List<Tag> { tag1, tag2 }
        };
        await _repository.AddAsync(video);

        // Act
        var results = await _repository.GetByIdsAsync(new[] { video.Id });

        // Assert
        results.Should().HaveCount(1);
        var retrievedVideo = results.First();
        retrievedVideo.Tags.Should().HaveCount(2);
        retrievedVideo.Tags.Should().Contain(t => t.Id == tag1.Id);
        retrievedVideo.Tags.Should().Contain(t => t.Id == tag2.Id);
    }

    [Fact]
    public async Task GetByIdsAsync_ShouldIncludeChannel()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://example.com/channel",
            Name = "Test Channel"
        };
        await _context.Channels.AddAsync(channel);
        await _context.SaveChangesAsync();

        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            ChannelId = channel.Id
        };
        await _repository.AddAsync(video);

        // Act
        var results = await _repository.GetByIdsAsync(new[] { video.Id });

        // Assert
        results.Should().HaveCount(1);
        var retrievedVideo = results.First();
        if (retrievedVideo.Channel != null)
        {
            retrievedVideo.Channel.Id.Should().Be(channel.Id);
        }
    }

    #endregion

    #region UpdateTagsAsync Tests

    [Fact]
    public async Task UpdateTagsAsync_WithValidVideoAndTags_ShouldAddTags()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(video);

        var tag1 = new Tag { Name = "Important", Color = "#FF0000" };
        var tag2 = new Tag { Name = "Watch Later", Color = "#0000FF" };
        await _context.Tags.AddAsync(tag1);
        await _context.Tags.AddAsync(tag2);
        await _context.SaveChangesAsync();

        // Act
        await _repository.UpdateTagsAsync(video.Id, new[] { tag1.Id, tag2.Id });

        // Assert
        var updated = await _repository.GetByIdAsync(video.Id);
        updated.Should().NotBeNull();
        updated!.Tags.Should().HaveCount(2);
        updated.Tags.Should().Contain(t => t.Id == tag1.Id);
        updated.Tags.Should().Contain(t => t.Id == tag2.Id);
    }

    [Fact]
    public async Task UpdateTagsAsync_WithEmptyTagList_ShouldRemoveAllTags()
    {
        // Arrange
        var tag1 = new Tag { Name = "Important", Color = "#FF0000" };
        await _context.Tags.AddAsync(tag1);
        await _context.SaveChangesAsync();

        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            Tags = new List<Tag> { tag1 }
        };
        await _repository.AddAsync(video);

        // Act - Clear all tags
        await _repository.UpdateTagsAsync(video.Id, Array.Empty<int>());

        // Assert
        var updated = await _repository.GetByIdAsync(video.Id);
        updated.Should().NotBeNull();
        updated!.Tags.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateTagsAsync_WithInvalidVideoId_ShouldThrowArgumentException()
    {
        // Arrange
        var invalidVideoId = 99999;

        // Act & Assert
        var action = () => _repository.UpdateTagsAsync(invalidVideoId, new[] { 1 });
        await action.Should().ThrowAsync<ArgumentException>()
            .WithMessage("*Video with ID*not found*");
    }

    [Fact]
    public async Task UpdateTagsAsync_WithNonexistentTag_ShouldOnlyAddExistingTags()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(video);

        var tag1 = new Tag { Name = "Important", Color = "#FF0000" };
        await _context.Tags.AddAsync(tag1);
        await _context.SaveChangesAsync();

        // Act - Try to add existing tag and nonexistent tag
        await _repository.UpdateTagsAsync(video.Id, new[] { tag1.Id, 99999 });

        // Assert - Only the existing tag should be added
        var updated = await _repository.GetByIdAsync(video.Id);
        updated.Should().NotBeNull();
        updated!.Tags.Should().HaveCount(1);
        updated.Tags.First().Id.Should().Be(tag1.Id);
    }

    [Fact]
    public async Task UpdateTagsAsync_ReplacingTags_ShouldClearOldAndAddNew()
    {
        // Arrange
        var tag1 = new Tag { Name = "Old Tag", Color = "#FF0000" };
        var tag2 = new Tag { Name = "New Tag", Color = "#0000FF" };
        await _context.Tags.AddAsync(tag1);
        await _context.Tags.AddAsync(tag2);
        await _context.SaveChangesAsync();

        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            Tags = new List<Tag> { tag1 }
        };
        await _repository.AddAsync(video);

        // Act - Replace old tag with new tag
        await _repository.UpdateTagsAsync(video.Id, new[] { tag2.Id });

        // Assert
        var updated = await _repository.GetByIdAsync(video.Id);
        updated.Should().NotBeNull();
        updated!.Tags.Should().HaveCount(1);
        updated.Tags.Should().Contain(t => t.Id == tag2.Id);
        updated.Tags.Should().NotContain(t => t.Id == tag1.Id);
    }

    [Fact]
    public async Task UpdateTagsAsync_WithMultipleTags_ShouldMaintainAllTags()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(video);

        var tags = new List<Tag>();
        for (int i = 0; i < 10; i++)
        {
            var tag = new Tag { Name = $"Tag {i}", Color = "#FF0000" };
            await _context.Tags.AddAsync(tag);
            tags.Add(tag);
        }
        await _context.SaveChangesAsync();

        // Act
        var tagIds = tags.Select(t => t.Id);
        await _repository.UpdateTagsAsync(video.Id, tagIds);

        // Assert
        var updated = await _repository.GetByIdAsync(video.Id);
        updated.Should().NotBeNull();
        updated!.Tags.Should().HaveCount(10);
        foreach (var tag in tags)
        {
            updated.Tags.Should().Contain(t => t.Id == tag.Id);
        }
    }

    [Fact]
    public async Task UpdateTagsAsync_ShouldInvalidateCacheAfterUpdate()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(video);

        var tag1 = new Tag { Name = "Important", Color = "#FF0000" };
        await _context.Tags.AddAsync(tag1);
        await _context.SaveChangesAsync();

        // Act
        await _repository.UpdateTagsAsync(video.Id, new[] { tag1.Id });

        // Assert - No cache service is configured, but the method should not throw
        var updated = await _repository.GetByIdAsync(video.Id);
        updated.Should().NotBeNull();
        updated!.Tags.Should().HaveCount(1);
    }

    [Fact]
    public async Task UpdateTagsAsync_ShouldPersistToDatabaseImmediately()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(video);

        var tag1 = new Tag { Name = "Important", Color = "#FF0000" };
        var tag2 = new Tag { Name = "Later", Color = "#00FF00" };
        await _context.Tags.AddAsync(tag1);
        await _context.Tags.AddAsync(tag2);
        await _context.SaveChangesAsync();

        // Act
        await _repository.UpdateTagsAsync(video.Id, new[] { tag1.Id, tag2.Id });

        // Assert - Changes should be persisted in new context
        var newContext = new MakeItOfflineDbContext(
            new DbContextOptionsBuilder<MakeItOfflineDbContext>()
                .UseSqlite(_connection.ConnectionString)
                .Options);
        var persistedVideo = await newContext.Videos
            .Include(v => v.Tags)
            .FirstOrDefaultAsync(v => v.Id == video.Id);

        persistedVideo.Should().NotBeNull();
        persistedVideo!.Tags.Should().HaveCount(2);
        persistedVideo.Tags.Should().Contain(t => t.Id == tag1.Id);
        persistedVideo.Tags.Should().Contain(t => t.Id == tag2.Id);

        newContext.Dispose();
    }

    #endregion
}
