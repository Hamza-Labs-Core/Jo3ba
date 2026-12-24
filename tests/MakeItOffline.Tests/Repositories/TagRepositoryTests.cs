using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Fixtures;

namespace MakeItOffline.Tests.Repositories;

/// <summary>
/// Unit tests for TagRepository
/// Uses in-memory SQLite database for isolation
/// </summary>
public class TagRepositoryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly TagRepository _repository;

    public TagRepositoryTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection.ConnectionString)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _contextFactory = new TestDbContextFactory(options);

        _repository = new TagRepository(_contextFactory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Close();
        _connection.Dispose();
    }

    #region CRUD Operations Tests

    [Fact]
    public async Task AddAsync_ShouldCreateTag()
    {
        // Arrange
        var tag = new Tag
        {
            Name = "Tutorial",
            Color = "#FF5733"
        };

        // Act
        var result = await _repository.AddAsync(tag);

        // Assert
        Assert.NotEqual(0, result.Id);
        Assert.Equal("Tutorial", result.Name);
        Assert.Equal("#FF5733", result.Color);
        Assert.NotEqual(default, result.CreatedAt);
    }

    [Fact]
    public async Task GetByIdAsync_ShouldReturnTag()
    {
        // Arrange
        var tag = new Tag { Name = "Gaming" };
        await _repository.AddAsync(tag);

        // Act
        var result = await _repository.GetByIdAsync(tag.Id);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(tag.Id, result.Id);
        Assert.Equal("Gaming", result.Name);
    }

    [Fact]
    public async Task GetByIdAsync_NonExistent_ShouldReturnNull()
    {
        // Act
        var result = await _repository.GetByIdAsync(999);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task GetAllAsync_ShouldReturnAllTags()
    {
        // Arrange
        await _repository.AddAsync(new Tag { Name = "Tag 1" });
        await _repository.AddAsync(new Tag { Name = "Tag 2" });
        await _repository.AddAsync(new Tag { Name = "Tag 3" });

        // Act
        var results = await _repository.GetAllAsync();

        // Assert
        Assert.Equal(3, results.Count());
    }

    [Fact]
    public async Task GetAllAsync_EmptyDatabase_ShouldReturnEmpty()
    {
        // Act
        var results = await _repository.GetAllAsync();

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public async Task UpdateAsync_ShouldModifyTag()
    {
        // Arrange
        var tag = new Tag { Name = "OldName", Color = "#000000" };
        await _repository.AddAsync(tag);

        // Act
        tag.Name = "NewName";
        tag.Color = "#FFFFFF";
        var result = await _repository.UpdateAsync(tag);

        // Assert
        var updated = await _repository.GetByIdAsync(tag.Id);
        Assert.NotNull(updated);
        Assert.Equal("NewName", updated.Name);
        Assert.Equal("#FFFFFF", updated.Color);
    }

    [Fact]
    public async Task DeleteAsync_ShouldRemoveTag()
    {
        // Arrange
        var tag = new Tag { Name = "ToDelete" };
        await _repository.AddAsync(tag);
        var tagId = tag.Id;

        // Act
        await _repository.DeleteAsync(tagId);

        // Assert
        var deleted = await _repository.GetByIdAsync(tagId);
        Assert.Null(deleted);
    }

    [Fact]
    public async Task DeleteAsync_NonExistent_ShouldNotThrow()
    {
        // Act & Assert - should not throw
        await _repository.DeleteAsync(999);
    }

    #endregion

    #region Name-Based Queries Tests

    [Fact]
    public async Task GetByNameAsync_ShouldReturnTag()
    {
        // Arrange
        await _repository.AddAsync(new Tag { Name = "Music" });

        // Act
        var result = await _repository.GetByNameAsync("Music");

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Music", result.Name);
    }

    [Fact]
    public async Task GetByNameAsync_CaseInsensitive_ShouldReturnTag()
    {
        // Arrange
        await _repository.AddAsync(new Tag { Name = "Music" });

        // Act
        var result = await _repository.GetByNameAsync("MUSIC");

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Music", result.Name);
    }

    [Fact]
    public async Task GetByNameAsync_NonExistent_ShouldReturnNull()
    {
        // Act
        var result = await _repository.GetByNameAsync("NonExistent");

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task SearchByNameAsync_ShouldReturnMatchingTags()
    {
        // Arrange
        await _repository.AddAsync(new Tag { Name = "Tutorial" });
        await _repository.AddAsync(new Tag { Name = "Gaming" });
        await _repository.AddAsync(new Tag { Name = "Music Tutorial" });
        await _repository.AddAsync(new Tag { Name = "Cooking" });

        // Act
        var results = await _repository.SearchByNameAsync("tut");

        // Assert
        Assert.Equal(2, results.Count());
        Assert.Contains(results, t => t.Name == "Tutorial");
        Assert.Contains(results, t => t.Name == "Music Tutorial");
    }

    [Fact]
    public async Task SearchByNameAsync_WithLimit_ShouldRespectLimit()
    {
        // Arrange
        for (int i = 1; i <= 20; i++)
        {
            await _repository.AddAsync(new Tag { Name = $"Tag{i}" });
        }

        // Act
        var results = await _repository.SearchByNameAsync("Tag", limit: 5);

        // Assert
        Assert.Equal(5, results.Count());
    }

    [Fact]
    public async Task SearchByNameAsync_EmptyQuery_ShouldReturnAllTags()
    {
        // Arrange
        await _repository.AddAsync(new Tag { Name = "Tag1" });
        await _repository.AddAsync(new Tag { Name = "Tag2" });

        // Act
        var results = await _repository.SearchByNameAsync("");

        // Assert
        Assert.Equal(2, results.Count());
    }

    #endregion

    #region Video-Tag Relationship Tests

    [Fact]
    public async Task GetTagsForVideoAsync_ShouldReturnAssociatedTags()
    {
        // Arrange
        var video = new Video { Url = "https://example.com/video", Title = "Test Video" };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        var tag1 = await _repository.AddAsync(new Tag { Name = "Tag1" });
        var tag2 = await _repository.AddAsync(new Tag { Name = "Tag2" });
        var tag3 = await _repository.AddAsync(new Tag { Name = "Tag3" });

        await _repository.AddTagToVideoAsync(tag1.Id, video.Id);
        await _repository.AddTagToVideoAsync(tag2.Id, video.Id);

        // Act
        var results = await _repository.GetTagsForVideoAsync(video.Id);

        // Assert
        Assert.Equal(2, results.Count());
        Assert.Contains(results, t => t.Name == "Tag1");
        Assert.Contains(results, t => t.Name == "Tag2");
        Assert.DoesNotContain(results, t => t.Name == "Tag3");
    }

    [Fact]
    public async Task GetTagsForVideoAsync_NoTags_ShouldReturnEmpty()
    {
        // Arrange
        var video = new Video { Url = "https://example.com/video", Title = "Test Video" };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        // Act
        var results = await _repository.GetTagsForVideoAsync(video.Id);

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public async Task AddTagToVideoAsync_ShouldAssociateTagWithVideo()
    {
        // Arrange
        var video = new Video { Url = "https://example.com/video", Title = "Test Video" };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        var tag = await _repository.AddAsync(new Tag { Name = "TestTag" });

        // Act
        await _repository.AddTagToVideoAsync(tag.Id, video.Id);

        // Assert
        var tags = await _repository.GetTagsForVideoAsync(video.Id);
        Assert.Single(tags);
        Assert.Equal("TestTag", tags.First().Name);
    }

    [Fact]
    public async Task AddTagToVideoAsync_DuplicateAssociation_ShouldNotAddTwice()
    {
        // Arrange
        var video = new Video { Url = "https://example.com/video", Title = "Test Video" };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        var tag = await _repository.AddAsync(new Tag { Name = "TestTag" });

        // Act
        await _repository.AddTagToVideoAsync(tag.Id, video.Id);
        await _repository.AddTagToVideoAsync(tag.Id, video.Id);

        // Assert
        var tags = await _repository.GetTagsForVideoAsync(video.Id);
        Assert.Single(tags);
    }

    [Fact]
    public async Task RemoveTagFromVideoAsync_ShouldDisassociateTagFromVideo()
    {
        // Arrange
        var video = new Video { Url = "https://example.com/video", Title = "Test Video" };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        var tag = await _repository.AddAsync(new Tag { Name = "TestTag" });
        await _repository.AddTagToVideoAsync(tag.Id, video.Id);

        // Act
        await _repository.RemoveTagFromVideoAsync(tag.Id, video.Id);

        // Assert
        var tags = await _repository.GetTagsForVideoAsync(video.Id);
        Assert.Empty(tags);
    }

    [Fact]
    public async Task RemoveTagFromVideoAsync_NonExistentAssociation_ShouldNotThrow()
    {
        // Arrange
        var video = new Video { Url = "https://example.com/video", Title = "Test Video" };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        var tag = await _repository.AddAsync(new Tag { Name = "TestTag" });

        // Act & Assert - should not throw
        await _repository.RemoveTagFromVideoAsync(tag.Id, video.Id);
    }

    [Fact]
    public async Task DeleteAsync_WithAssociatedVideos_ShouldRemoveTagFromVideos()
    {
        // Arrange
        var video = new Video { Url = "https://example.com/video", Title = "Test Video" };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        var tag = await _repository.AddAsync(new Tag { Name = "TestTag" });
        await _repository.AddTagToVideoAsync(tag.Id, video.Id);

        // Act
        await _repository.DeleteAsync(tag.Id);

        // Assert
        var tags = await _repository.GetTagsForVideoAsync(video.Id);
        Assert.Empty(tags);
    }

    #endregion

    #region Statistics Tests

    [Fact]
    public async Task GetVideoCountForTagAsync_ShouldReturnCorrectCount()
    {
        // Arrange
        var tag = await _repository.AddAsync(new Tag { Name = "TestTag" });

        var video1 = new Video { Url = "https://example.com/video1", Title = "Video 1" };
        var video2 = new Video { Url = "https://example.com/video2", Title = "Video 2" };
        var video3 = new Video { Url = "https://example.com/video3", Title = "Video 3" };
        _context.Videos.AddRange(video1, video2, video3);
        await _context.SaveChangesAsync();

        await _repository.AddTagToVideoAsync(tag.Id, video1.Id);
        await _repository.AddTagToVideoAsync(tag.Id, video2.Id);

        // Act
        var count = await _repository.GetVideoCountForTagAsync(tag.Id);

        // Assert
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task GetVideoCountForTagAsync_NoVideos_ShouldReturnZero()
    {
        // Arrange
        var tag = await _repository.AddAsync(new Tag { Name = "TestTag" });

        // Act
        var count = await _repository.GetVideoCountForTagAsync(tag.Id);

        // Assert
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task GetMostUsedTagsAsync_ShouldReturnTagsByUsageCount()
    {
        // Arrange
        var tag1 = await _repository.AddAsync(new Tag { Name = "Tag1" });
        var tag2 = await _repository.AddAsync(new Tag { Name = "Tag2" });
        var tag3 = await _repository.AddAsync(new Tag { Name = "Tag3" });

        var videos = new[]
        {
            new Video { Url = "https://example.com/video1", Title = "Video 1" },
            new Video { Url = "https://example.com/video2", Title = "Video 2" },
            new Video { Url = "https://example.com/video3", Title = "Video 3" },
            new Video { Url = "https://example.com/video4", Title = "Video 4" },
            new Video { Url = "https://example.com/video5", Title = "Video 5" }
        };
        _context.Videos.AddRange(videos);
        await _context.SaveChangesAsync();

        // Tag1: 3 videos, Tag2: 2 videos, Tag3: 1 video
        await _repository.AddTagToVideoAsync(tag1.Id, videos[0].Id);
        await _repository.AddTagToVideoAsync(tag1.Id, videos[1].Id);
        await _repository.AddTagToVideoAsync(tag1.Id, videos[2].Id);

        await _repository.AddTagToVideoAsync(tag2.Id, videos[0].Id);
        await _repository.AddTagToVideoAsync(tag2.Id, videos[1].Id);

        await _repository.AddTagToVideoAsync(tag3.Id, videos[0].Id);

        // Act
        var results = await _repository.GetMostUsedTagsAsync(limit: 10);

        // Assert
        var resultList = results.ToList();
        Assert.Equal(3, resultList.Count);
        Assert.Equal("Tag1", resultList[0].Name); // Most used
        Assert.Equal("Tag2", resultList[1].Name);
        Assert.Equal("Tag3", resultList[2].Name);
    }

    [Fact]
    public async Task GetMostUsedTagsAsync_WithLimit_ShouldRespectLimit()
    {
        // Arrange
        var tag1 = await _repository.AddAsync(new Tag { Name = "Tag1" });
        var tag2 = await _repository.AddAsync(new Tag { Name = "Tag2" });
        var tag3 = await _repository.AddAsync(new Tag { Name = "Tag3" });

        var video = new Video { Url = "https://example.com/video", Title = "Video" };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        await _repository.AddTagToVideoAsync(tag1.Id, video.Id);
        await _repository.AddTagToVideoAsync(tag2.Id, video.Id);
        await _repository.AddTagToVideoAsync(tag3.Id, video.Id);

        // Act
        var results = await _repository.GetMostUsedTagsAsync(limit: 2);

        // Assert
        Assert.Equal(2, results.Count());
    }

    [Fact]
    public async Task GetMostUsedTagsAsync_NoVideos_ShouldReturnEmptyOrAllTags()
    {
        // Arrange
        await _repository.AddAsync(new Tag { Name = "Tag1" });
        await _repository.AddAsync(new Tag { Name = "Tag2" });

        // Act
        var results = await _repository.GetMostUsedTagsAsync();

        // Assert - Should return tags even with 0 count, or empty depending on implementation
        // We'll implement it to return tags with 0 count (ordered by name)
        Assert.Equal(2, results.Count());
    }

    #endregion

    #region Existence Checks Tests

    [Fact]
    public async Task ExistsAsync_ExistingTag_ShouldReturnTrue()
    {
        // Arrange
        var tag = await _repository.AddAsync(new Tag { Name = "TestTag" });

        // Act
        var exists = await _repository.ExistsAsync(tag.Id);

        // Assert
        Assert.True(exists);
    }

    [Fact]
    public async Task ExistsAsync_NonExistentTag_ShouldReturnFalse()
    {
        // Act
        var exists = await _repository.ExistsAsync(999);

        // Assert
        Assert.False(exists);
    }

    [Fact]
    public async Task NameExistsAsync_ExistingName_ShouldReturnTrue()
    {
        // Arrange
        await _repository.AddAsync(new Tag { Name = "TestTag" });

        // Act
        var exists = await _repository.NameExistsAsync("TestTag");

        // Assert
        Assert.True(exists);
    }

    [Fact]
    public async Task NameExistsAsync_CaseInsensitive_ShouldReturnTrue()
    {
        // Arrange
        await _repository.AddAsync(new Tag { Name = "TestTag" });

        // Act
        var exists = await _repository.NameExistsAsync("testtag");

        // Assert
        Assert.True(exists);
    }

    [Fact]
    public async Task NameExistsAsync_NonExistent_ShouldReturnFalse()
    {
        // Act
        var exists = await _repository.NameExistsAsync("NonExistent");

        // Assert
        Assert.False(exists);
    }

    [Fact]
    public async Task NameExistsAsync_WithExclude_ShouldExcludeSpecifiedTag()
    {
        // Arrange
        var tag = await _repository.AddAsync(new Tag { Name = "TestTag" });

        // Act
        var exists = await _repository.NameExistsAsync("TestTag", excludeTagId: tag.Id);

        // Assert
        Assert.False(exists);
    }

    [Fact]
    public async Task NameExistsAsync_WithExclude_DifferentTag_ShouldReturnTrue()
    {
        // Arrange
        var tag1 = await _repository.AddAsync(new Tag { Name = "TestTag" });
        var tag2 = await _repository.AddAsync(new Tag { Name = "OtherTag" });

        // Act
        var exists = await _repository.NameExistsAsync("TestTag", excludeTagId: tag2.Id);

        // Assert
        Assert.True(exists);
    }

    #endregion
}
