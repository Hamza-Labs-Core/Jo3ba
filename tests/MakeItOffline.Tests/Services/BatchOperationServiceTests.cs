using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Tests.Helpers;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Unit tests for BatchOperationService
/// Tests batch operations on multiple videos including delete, tag, collection, and folder operations
/// </summary>
public class BatchOperationServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly VideoRepository _videoRepository;
    private readonly TagRepository _tagRepository;
    private readonly CollectionRepository _collectionRepository;
    private readonly FolderRepository _folderRepository;
    private readonly BatchOperationService _service;
    private readonly ILoggerService _logger;

    public BatchOperationServiceTests()
    {
        // Create in-memory database
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _contextFactory = new TestDbContextFactory(options);

        _videoRepository = new VideoRepository(_contextFactory);
        _tagRepository = new TagRepository(_contextFactory);
        _collectionRepository = new CollectionRepository(_contextFactory);
        _folderRepository = new FolderRepository(_contextFactory);
        _logger = LoggerService.ForContext<BatchOperationServiceTests>();

        _service = new BatchOperationService(
            _videoRepository,
            _tagRepository,
            _collectionRepository,
            _folderRepository,
            _logger
        );
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    #region Delete Tests

    [Fact]
    public async Task DeleteVideosAsync_ShouldDeleteAllVideos_WhenValidIdsProvided()
    {
        // Arrange
        var video1 = await CreateTestVideo("Video 1");
        var video2 = await CreateTestVideo("Video 2");
        var video3 = await CreateTestVideo("Video 3");

        var videoIds = new[] { video1.Id, video2.Id, video3.Id };

        // Act
        var deletedCount = await _service.DeleteVideosAsync(videoIds);

        // Assert
        deletedCount.Should().Be(3);
        (await _videoRepository.GetByIdAsync(video1.Id)).Should().BeNull();
        (await _videoRepository.GetByIdAsync(video2.Id)).Should().BeNull();
        (await _videoRepository.GetByIdAsync(video3.Id)).Should().BeNull();
    }

    [Fact]
    public async Task DeleteVideosAsync_ShouldReturnZero_WhenEmptyListProvided()
    {
        // Arrange
        var videoIds = Array.Empty<int>();

        // Act
        var deletedCount = await _service.DeleteVideosAsync(videoIds);

        // Assert
        deletedCount.Should().Be(0);
    }

    [Fact]
    public async Task DeleteVideosAsync_ShouldReportProgress_WhenProgressProvided()
    {
        // Arrange
        var videos = new List<Video>();
        for (int i = 0; i < 5; i++)
        {
            videos.Add(await CreateTestVideo($"Video {i}"));
        }

        var progressReports = new List<MakeItOffline.Avalonia.Models.BatchOperationProgress>();
        var progress = new SynchronousProgress<MakeItOffline.Avalonia.Models.BatchOperationProgress>(p => progressReports.Add(p));

        // Act
        await _service.DeleteVideosAsync(videos.Select(v => v.Id), progress);

        // Assert
        progressReports.Should().NotBeEmpty();
        progressReports.Last().IsComplete.Should().BeTrue();
        progressReports.Last().CompletedItems.Should().Be(5);
        progressReports.Last().TotalItems.Should().Be(5);
    }

    [Fact]
    public async Task DeleteVideosAsync_ShouldHandleNonExistentIds_Gracefully()
    {
        // Arrange
        var video1 = await CreateTestVideo("Video 1");
        var videoIds = new[] { video1.Id, 9999, 10000 }; // Include non-existent IDs

        // Act
        var deletedCount = await _service.DeleteVideosAsync(videoIds);

        // Assert
        deletedCount.Should().Be(1); // Only video1 should be deleted
        (await _videoRepository.GetByIdAsync(video1.Id)).Should().BeNull();
    }

    #endregion

    #region Collection Tests

    [Fact]
    public async Task AddToCollectionAsync_ShouldAddAllVideos_WhenValidIdsProvided()
    {
        // Arrange
        var collection = await CreateTestCollection("My Collection");
        var video1 = await CreateTestVideo("Video 1");
        var video2 = await CreateTestVideo("Video 2");

        var videoIds = new[] { video1.Id, video2.Id };

        // Act
        var addedCount = await _service.AddToCollectionAsync(videoIds, collection.Id);

        // Assert
        addedCount.Should().Be(2);
        var updatedCollection = await _collectionRepository.GetByIdAsync(collection.Id);
        updatedCollection!.Videos.Should().HaveCount(2);
        updatedCollection.Videos.Should().Contain(v => v.Id == video1.Id);
        updatedCollection.Videos.Should().Contain(v => v.Id == video2.Id);
    }

    [Fact]
    public async Task AddToCollectionAsync_ShouldNotAddDuplicates_WhenVideoAlreadyInCollection()
    {
        // Arrange
        var collection = await CreateTestCollection("My Collection");
        var video = await CreateTestVideo("Video 1");

        // Add video to collection first time
        await _service.AddToCollectionAsync(new[] { video.Id }, collection.Id);

        // Act - Try to add again
        var addedCount = await _service.AddToCollectionAsync(new[] { video.Id }, collection.Id);

        // Assert
        addedCount.Should().Be(0); // Should not add duplicate
        var updatedCollection = await _collectionRepository.GetByIdAsync(collection.Id);
        updatedCollection!.Videos.Should().HaveCount(1);
    }

    [Fact]
    public async Task RemoveFromCollectionAsync_ShouldRemoveAllVideos_WhenValidIdsProvided()
    {
        // Arrange
        var collection = await CreateTestCollection("My Collection");
        var video1 = await CreateTestVideo("Video 1");
        var video2 = await CreateTestVideo("Video 2");

        await _service.AddToCollectionAsync(new[] { video1.Id, video2.Id }, collection.Id);

        // Act
        var removedCount = await _service.RemoveFromCollectionAsync(new[] { video1.Id }, collection.Id);

        // Assert
        removedCount.Should().Be(1);
        var updatedCollection = await _collectionRepository.GetByIdAsync(collection.Id);
        updatedCollection!.Videos.Should().HaveCount(1);
        updatedCollection.Videos.Should().NotContain(v => v.Id == video1.Id);
        updatedCollection.Videos.Should().Contain(v => v.Id == video2.Id);
    }

    [Fact]
    public async Task AddToCollectionAsync_ShouldReportProgress_WhenProgressProvided()
    {
        // Arrange
        var collection = await CreateTestCollection("My Collection");
        var videos = new List<Video>();
        for (int i = 0; i < 3; i++)
        {
            videos.Add(await CreateTestVideo($"Video {i}"));
        }

        var progressReports = new List<MakeItOffline.Avalonia.Models.BatchOperationProgress>();
        var progress = new SynchronousProgress<MakeItOffline.Avalonia.Models.BatchOperationProgress>(p => progressReports.Add(p));

        // Act
        await _service.AddToCollectionAsync(videos.Select(v => v.Id), collection.Id, progress);

        // Assert
        progressReports.Should().NotBeEmpty();
        progressReports.Last().IsComplete.Should().BeTrue();
    }

    #endregion

    #region Tag Tests

    [Fact]
    public async Task AddTagsAsync_ShouldAddTagsToAllVideos_WhenValidIdsProvided()
    {
        // Arrange
        var tag1 = await CreateTestTag("Tutorial");
        var tag2 = await CreateTestTag("Music");
        var video1 = await CreateTestVideo("Video 1");
        var video2 = await CreateTestVideo("Video 2");

        var videoIds = new[] { video1.Id, video2.Id };
        var tagIds = new[] { tag1.Id, tag2.Id };

        // Act
        var taggedCount = await _service.AddTagsAsync(videoIds, tagIds);

        // Assert
        taggedCount.Should().Be(2);
        var updatedVideo1 = await _videoRepository.GetByIdAsync(video1.Id);
        var updatedVideo2 = await _videoRepository.GetByIdAsync(video2.Id);

        updatedVideo1!.Tags.Should().HaveCount(2);
        updatedVideo1.Tags.Should().Contain(t => t.Id == tag1.Id);
        updatedVideo1.Tags.Should().Contain(t => t.Id == tag2.Id);

        updatedVideo2!.Tags.Should().HaveCount(2);
        updatedVideo2.Tags.Should().Contain(t => t.Id == tag1.Id);
        updatedVideo2.Tags.Should().Contain(t => t.Id == tag2.Id);
    }

    [Fact]
    public async Task RemoveTagsAsync_ShouldRemoveTagsFromAllVideos_WhenValidIdsProvided()
    {
        // Arrange
        var tag1 = await CreateTestTag("Tutorial");
        var tag2 = await CreateTestTag("Music");
        var video = await CreateTestVideo("Video 1");

        await _service.AddTagsAsync(new[] { video.Id }, new[] { tag1.Id, tag2.Id });

        // Act
        var untaggedCount = await _service.RemoveTagsAsync(new[] { video.Id }, new[] { tag1.Id });

        // Assert
        untaggedCount.Should().Be(1);
        var updatedVideo = await _videoRepository.GetByIdAsync(video.Id);
        updatedVideo!.Tags.Should().HaveCount(1);
        updatedVideo.Tags.Should().NotContain(t => t.Id == tag1.Id);
        updatedVideo.Tags.Should().Contain(t => t.Id == tag2.Id);
    }

    [Fact]
    public async Task AddTagsAsync_ShouldNotAddDuplicateTags_WhenTagAlreadyExists()
    {
        // Arrange
        var tag = await CreateTestTag("Tutorial");
        var video = await CreateTestVideo("Video 1");

        // Add tag first time
        await _service.AddTagsAsync(new[] { video.Id }, new[] { tag.Id });

        // Act - Try to add same tag again
        var taggedCount = await _service.AddTagsAsync(new[] { video.Id }, new[] { tag.Id });

        // Assert
        taggedCount.Should().Be(0); // Should not add duplicate
        var updatedVideo = await _videoRepository.GetByIdAsync(video.Id);
        updatedVideo!.Tags.Should().HaveCount(1);
    }

    #endregion

    #region Folder Tests

    [Fact]
    public async Task MoveToFolderAsync_ShouldMoveAllVideos_WhenValidIdsProvided()
    {
        // Arrange
        var folder = await CreateTestFolder("New Folder");
        var video1 = await CreateTestVideo("Video 1");
        var video2 = await CreateTestVideo("Video 2");

        var videoIds = new[] { video1.Id, video2.Id };

        // Act
        var movedCount = await _service.MoveToFolderAsync(videoIds, folder.Id);

        // Assert
        movedCount.Should().Be(2);
        var updatedVideo1 = await _videoRepository.GetByIdAsync(video1.Id);
        var updatedVideo2 = await _videoRepository.GetByIdAsync(video2.Id);

        updatedVideo1!.FolderId.Should().Be(folder.Id);
        updatedVideo2!.FolderId.Should().Be(folder.Id);
    }

    [Fact]
    public async Task MoveToFolderAsync_ShouldMoveToRoot_WhenFolderIdIsNull()
    {
        // Arrange
        var folder = await CreateTestFolder("Test Folder");
        var video = await CreateTestVideo("Video 1");

        // Move to folder first
        await _service.MoveToFolderAsync(new[] { video.Id }, folder.Id);

        // Act - Move to root (null folder)
        var movedCount = await _service.MoveToFolderAsync(new[] { video.Id }, null);

        // Assert
        movedCount.Should().Be(1);
        var updatedVideo = await _videoRepository.GetByIdAsync(video.Id);
        updatedVideo!.FolderId.Should().BeNull();
    }

    #endregion

    #region Export Tests

    [Fact]
    public async Task ExportMetadataAsync_ShouldExportAllVideos_WhenValidIdsProvided()
    {
        // Arrange
        var video1 = await CreateTestVideo("Video 1");
        var video2 = await CreateTestVideo("Video 2");
        var videoIds = new[] { video1.Id, video2.Id };

        var exportPath = Path.Combine(Path.GetTempPath(), $"test_export_{Guid.NewGuid()}");
        Directory.CreateDirectory(exportPath);

        try
        {
            // Act
            var exportedCount = await _service.ExportMetadataAsync(videoIds, exportPath);

            // Assert
            exportedCount.Should().Be(2);
            var exportedFiles = Directory.GetFiles(exportPath, "*.json");
            exportedFiles.Should().HaveCount(2);
        }
        finally
        {
            // Cleanup
            if (Directory.Exists(exportPath))
            {
                Directory.Delete(exportPath, true);
            }
        }
    }

    [Fact]
    public async Task ExportMetadataAsync_ShouldCreateDirectory_WhenPathDoesNotExist()
    {
        // Arrange
        var video = await CreateTestVideo("Video 1");
        var exportPath = Path.Combine(Path.GetTempPath(), $"test_export_{Guid.NewGuid()}", "nested");

        try
        {
            // Act
            var exportedCount = await _service.ExportMetadataAsync(new[] { video.Id }, exportPath);

            // Assert
            exportedCount.Should().Be(1);
            Directory.Exists(exportPath).Should().BeTrue();
        }
        finally
        {
            // Cleanup
            var parentPath = Path.GetDirectoryName(exportPath);
            if (parentPath != null && Directory.Exists(parentPath))
            {
                Directory.Delete(parentPath, true);
            }
        }
    }

    #endregion

    #region Favorites Tests

    [Fact]
    public async Task SetFavoritesAsync_ShouldMarkAllVideosAsFavorites_WhenTrueProvided()
    {
        // Arrange
        var video1 = await CreateTestVideo("Video 1");
        var video2 = await CreateTestVideo("Video 2");
        var videoIds = new[] { video1.Id, video2.Id };

        // Act
        var updatedCount = await _service.SetFavoritesAsync(videoIds, true);

        // Assert
        updatedCount.Should().Be(2);
        var updatedVideo1 = await _videoRepository.GetByIdAsync(video1.Id);
        var updatedVideo2 = await _videoRepository.GetByIdAsync(video2.Id);

        updatedVideo1!.IsFavorite.Should().BeTrue();
        updatedVideo1.FavoriteChangedAt.Should().NotBeNull();
        updatedVideo2!.IsFavorite.Should().BeTrue();
        updatedVideo2.FavoriteChangedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task SetFavoritesAsync_ShouldUnmarkAllVideosAsFavorites_WhenFalseProvided()
    {
        // Arrange
        var video1 = await CreateTestVideo("Video 1");
        var video2 = await CreateTestVideo("Video 2");

        // Mark as favorites first
        await _service.SetFavoritesAsync(new[] { video1.Id, video2.Id }, true);

        // Act
        var updatedCount = await _service.SetFavoritesAsync(new[] { video1.Id, video2.Id }, false);

        // Assert
        updatedCount.Should().Be(2);
        var updatedVideo1 = await _videoRepository.GetByIdAsync(video1.Id);
        var updatedVideo2 = await _videoRepository.GetByIdAsync(video2.Id);

        updatedVideo1!.IsFavorite.Should().BeFalse();
        updatedVideo2!.IsFavorite.Should().BeFalse();
    }

    #endregion

    #region Helper Methods

    private async Task<Video> CreateTestVideo(string title, DownloadStatus status = DownloadStatus.Complete)
    {
        var video = new Video
        {
            Url = $"https://example.com/video/{Guid.NewGuid()}",
            Title = title,
            Description = $"Description for {title}",
            Status = status,
            CreatedAt = DateTime.UtcNow,
            DownloadedAt = status == DownloadStatus.Complete ? DateTime.UtcNow : null,
            FilePath = status == DownloadStatus.Complete ? $"/videos/{title}.mp4" : null
        };

        return await _videoRepository.AddAsync(video);
    }

    private async Task<Tag> CreateTestTag(string name)
    {
        var tag = new Tag
        {
            Name = name,
            CreatedAt = DateTime.UtcNow
        };

        return await _tagRepository.AddAsync(tag);
    }

    private async Task<Collection> CreateTestCollection(string name)
    {
        return await _collectionRepository.CreateAsync(name);
    }

    private async Task<Folder> CreateTestFolder(string name)
    {
        var folder = new Folder
        {
            Name = name,
            CreatedAt = DateTime.UtcNow
        };

        _context.Folders.Add(folder);
        await _context.SaveChangesAsync();
        return folder;
    }

    #endregion

    #region Library folders never touch disk

    /// <summary>
    /// Library folders are virtual: adding videos to one never moves, renames or deletes a file, and never
    /// changes a path the app keeps, nor the channel's download folder.
    /// </summary>
    [Fact]
    public async Task MoveToFolder_ShouldNotChangePathsOrFiles()
    {
        var disk = Path.Combine(Path.GetTempPath(), $"library-folder-guard-{Guid.NewGuid():N}");
        Directory.CreateDirectory(disk);
        try
        {
            var files = new[] { "video.mp4", "video.webp", "video.info.json", "video.en.vtt" }
                .Select(name => Path.Combine(disk, name))
                .ToArray();
            foreach (var file in files)
            {
                await File.WriteAllTextAsync(file, $"content of {Path.GetFileName(file)}");
            }

            var channel = new Channel { Url = "https://example.com/c", Name = "Channel", DownloadFolder = disk, CreatedAt = DateTime.UtcNow };
            _context.Channels.Add(channel);
            await _context.SaveChangesAsync();
            var video = new Video
            {
                Url = "https://example.com/v",
                Title = "Guarded",
                ChannelId = channel.Id,
                FilePath = files[0],
                ThumbnailFilePath = files[1],
                InfoJsonPath = files[2],
                CreatedAt = DateTime.UtcNow
            };
            video.SubtitleFiles.Add(new SubtitleFile { LanguageCode = "en", FilePath = files[3], Format = "vtt" });
            _context.Videos.Add(video);
            await _context.SaveChangesAsync();
            var folder = await _folderRepository.AddAsync(new Folder { Name = "Library folder" });
            var before = Snapshot(disk);

            (await _service.MoveToFolderAsync([video.Id], folder.Id)).Should().Be(1);
            (await _service.MoveToFolderAsync([video.Id], null)).Should().Be(1);
            (await _service.MoveToFolderAsync([video.Id], folder.Id)).Should().Be(1);

            Snapshot(disk).Should().Equal(before, "no file is moved, renamed, changed or deleted");
            await using var check = _contextFactory.CreateDbContext();
            var stored = await check.Videos.AsNoTracking().Include(v => v.SubtitleFiles).SingleAsync(v => v.Id == video.Id);
            stored.FolderId.Should().Be(folder.Id);
            stored.FilePath.Should().Be(files[0]);
            stored.ThumbnailFilePath.Should().Be(files[1]);
            stored.InfoJsonPath.Should().Be(files[2]);
            stored.SubtitleFiles.Should().ContainSingle(s => s.FilePath == files[3]);
            (await check.Channels.AsNoTracking().SingleAsync(c => c.Id == channel.Id)).DownloadFolder.Should().Be(disk);
        }
        finally
        {
            Directory.Delete(disk, recursive: true);
        }
    }

    private static string[] Snapshot(string folder) => Directory
        .GetFiles(folder, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(f => $"{f}|{File.ReadAllText(f)}|{File.GetLastWriteTimeUtc(f):O}")
        .ToArray();

    #endregion
}
