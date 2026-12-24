using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Unit tests for StorageService
/// Tests storage analysis, duplicate detection, and cleanup operations
/// </summary>
public class StorageServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly VideoRepository _videoRepository;
    private readonly ILoggerService _logger;
    private readonly string _testDownloadFolder;
    private readonly AppSettings _testSettings;
    private readonly StorageService _service;

    public StorageServiceTests()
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
        _logger = LoggerService.ForContext<StorageServiceTests>();

        // Create test download folder
        _testDownloadFolder = Path.Combine(Path.GetTempPath(), "MakeItOffline_StorageTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_testDownloadFolder);

        _testSettings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder
        };

        _service = new StorageService(_videoRepository, _testSettings, _logger);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();

        // Clean up test folder
        if (Directory.Exists(_testDownloadFolder))
        {
            try
            {
                Directory.Delete(_testDownloadFolder, true);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
    }

    #region Helper Methods

    private async Task<Video> CreateTestVideoWithFile(string title, string fileName, long fileSizeBytes)
    {
        var filePath = Path.Combine(_testDownloadFolder, fileName);

        // Create actual file
        await CreateTestFileAsync(filePath, fileSizeBytes);

        var video = new Video
        {
            Url = $"https://example.com/video/{Guid.NewGuid()}",
            Title = title,
            FilePath = filePath,
            FileSizeBytes = fileSizeBytes,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete,
            DownloadedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };

        return await _videoRepository.AddAsync(video);
    }

    private async Task<Video> CreateTestVideoWithFileAndHash(string title, string fileName, long fileSizeBytes, string fileHash)
    {
        var video = await CreateTestVideoWithFile(title, fileName, fileSizeBytes);
        video.FileHash = fileHash;
        return await _videoRepository.UpdateAsync(video);
    }

    private async Task CreateTestFileAsync(string path, long sizeBytes)
    {
        // Ensure directory exists
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Create file with specified size
        await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.SetLength(sizeBytes);
    }

    private string CreateOrphanedFile(string fileName, long sizeBytes)
    {
        var filePath = Path.Combine(_testDownloadFolder, fileName);
        CreateTestFileAsync(filePath, sizeBytes).Wait();
        return filePath;
    }

    #endregion

    #region GetStorageStatisticsAsync Tests

    [Fact]
    public async Task GetStorageStatisticsAsync_ShouldReturnBasicStatistics_WhenNoVideos()
    {
        // Act
        var stats = await _service.GetStorageStatisticsAsync();

        // Assert
        stats.Should().NotBeNull();
        stats.VideoCount.Should().Be(0);
        stats.TotalVideoSizeBytes.Should().Be(0);
        stats.TotalSpaceBytes.Should().BeGreaterThan(0); // Drive should have some space
        stats.FreeSpaceBytes.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task GetStorageStatisticsAsync_ShouldCountVideos_WhenVideosExist()
    {
        // Arrange
        await CreateTestVideoWithFile("Video 1", "video1.mp4", 1024 * 1024); // 1 MB
        await CreateTestVideoWithFile("Video 2", "video2.mp4", 2 * 1024 * 1024); // 2 MB
        await CreateTestVideoWithFile("Video 3", "video3.mp4", 3 * 1024 * 1024); // 3 MB

        // Act
        var stats = await _service.GetStorageStatisticsAsync();

        // Assert
        stats.VideoCount.Should().Be(3);
        stats.TotalVideoSizeBytes.Should().Be(6 * 1024 * 1024); // 6 MB total
        stats.AverageVideoSizeBytes.Should().Be(2 * 1024 * 1024); // 2 MB average
    }

    [Fact]
    public async Task GetStorageStatisticsAsync_ShouldDetectOrphanedFiles()
    {
        // Arrange
        await CreateTestVideoWithFile("Video 1", "video1.mp4", 1024 * 1024);
        CreateOrphanedFile("orphaned.mp4", 500 * 1024); // 500 KB orphaned file

        // Act
        var stats = await _service.GetStorageStatisticsAsync();

        // Assert
        stats.OrphanedFileCount.Should().Be(1);
        stats.OrphanedFileSizeBytes.Should().Be(500 * 1024);
    }

    [Fact]
    public async Task GetStorageStatisticsAsync_ShouldDetectMissingFiles()
    {
        // Arrange
        var video = await CreateTestVideoWithFile("Video 1", "video1.mp4", 1024 * 1024);

        // Delete the file but keep database entry
        if (File.Exists(video.FilePath!))
        {
            File.Delete(video.FilePath);
        }

        // Act
        var stats = await _service.GetStorageStatisticsAsync();

        // Assert
        stats.MissingFileCount.Should().Be(1);
    }

    [Fact]
    public async Task GetStorageStatisticsAsync_FormattedMethods_ShouldReturnProperFormat()
    {
        // Arrange
        await CreateTestVideoWithFile("Video 1", "video1.mp4", 1024 * 1024 * 1024); // 1 GB

        // Act
        var stats = await _service.GetStorageStatisticsAsync();

        // Assert
        stats.GetFormattedTotalVideoSize().Should().Contain("GB");
        stats.GetFormattedAverageVideoSize().Should().Contain("GB");
        stats.GetFormattedUsedSpacePercentage().Should().Contain("%");
        stats.GetFormattedFreeSpacePercentage().Should().Contain("%");
    }

    #endregion

    #region GetVideoSizesByFolderAsync Tests

    [Fact]
    public async Task GetVideoSizesByFolderAsync_ShouldReturnEmpty_WhenNoVideos()
    {
        // Act
        var result = await _service.GetVideoSizesByFolderAsync();

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetVideoSizesByFolderAsync_ShouldGroupByFolder()
    {
        // Arrange
        var folder1 = Path.Combine(_testDownloadFolder, "Folder1");
        var folder2 = Path.Combine(_testDownloadFolder, "Folder2");
        Directory.CreateDirectory(folder1);
        Directory.CreateDirectory(folder2);

        var video1Path = Path.Combine(folder1, "video1.mp4");
        var video2Path = Path.Combine(folder1, "video2.mp4");
        var video3Path = Path.Combine(folder2, "video3.mp4");

        await CreateTestFileAsync(video1Path, 1 * 1024 * 1024); // 1 MB
        await CreateTestFileAsync(video2Path, 2 * 1024 * 1024); // 2 MB
        await CreateTestFileAsync(video3Path, 3 * 1024 * 1024); // 3 MB

        await _videoRepository.AddAsync(new Video
        {
            Url = "https://example.com/1",
            Title = "Video 1",
            FilePath = video1Path,
            FileSizeBytes = 1 * 1024 * 1024,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });

        await _videoRepository.AddAsync(new Video
        {
            Url = "https://example.com/2",
            Title = "Video 2",
            FilePath = video2Path,
            FileSizeBytes = 2 * 1024 * 1024,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });

        await _videoRepository.AddAsync(new Video
        {
            Url = "https://example.com/3",
            Title = "Video 3",
            FilePath = video3Path,
            FileSizeBytes = 3 * 1024 * 1024,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var result = await _service.GetVideoSizesByFolderAsync();

        // Assert
        result.Should().HaveCount(2);
        result[folder1].Should().Be(3 * 1024 * 1024); // 3 MB total in folder1
        result[folder2].Should().Be(3 * 1024 * 1024); // 3 MB in folder2
    }

    [Fact]
    public async Task GetVideoSizesByFolderAsync_ShouldHandleNullFilePath()
    {
        // Arrange
        await _videoRepository.AddAsync(new Video
        {
            Url = "https://example.com/1",
            Title = "Video without file",
            FilePath = null,
            FileSizeBytes = null,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var result = await _service.GetVideoSizesByFolderAsync();

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty(); // No file path, so no folder entry
    }

    #endregion

    #region GetLargestVideosAsync Tests

    [Fact]
    public async Task GetLargestVideosAsync_ShouldReturnEmpty_WhenNoVideos()
    {
        // Act
        var result = await _service.GetLargestVideosAsync(10);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetLargestVideosAsync_ShouldReturnTopN_SortedBySize()
    {
        // Arrange
        await CreateTestVideoWithFile("Small", "small.mp4", 1 * 1024 * 1024); // 1 MB
        await CreateTestVideoWithFile("Medium", "medium.mp4", 5 * 1024 * 1024); // 5 MB
        await CreateTestVideoWithFile("Large", "large.mp4", 10 * 1024 * 1024); // 10 MB
        await CreateTestVideoWithFile("Huge", "huge.mp4", 20 * 1024 * 1024); // 20 MB

        // Act
        var result = await _service.GetLargestVideosAsync(2);

        // Assert
        result.Should().HaveCount(2);
        result[0].Title.Should().Be("Huge");
        result[0].FileSizeBytes.Should().Be(20 * 1024 * 1024);
        result[1].Title.Should().Be("Large");
        result[1].FileSizeBytes.Should().Be(10 * 1024 * 1024);
    }

    [Fact]
    public async Task GetLargestVideosAsync_ShouldReturnAllVideos_WhenCountExceedsTotal()
    {
        // Arrange
        await CreateTestVideoWithFile("Video 1", "video1.mp4", 1 * 1024 * 1024);
        await CreateTestVideoWithFile("Video 2", "video2.mp4", 2 * 1024 * 1024);

        // Act
        var result = await _service.GetLargestVideosAsync(100);

        // Assert
        result.Should().HaveCount(2);
    }

    [Fact]
    public async Task GetLargestVideosAsync_ShouldExcludeNullFileSizes()
    {
        // Arrange
        await CreateTestVideoWithFile("Valid", "valid.mp4", 5 * 1024 * 1024);

        await _videoRepository.AddAsync(new Video
        {
            Url = "https://example.com/null",
            Title = "Null Size",
            FilePath = null,
            FileSizeBytes = null,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var result = await _service.GetLargestVideosAsync(10);

        // Assert
        result.Should().HaveCount(1);
        result[0].Title.Should().Be("Valid");
    }

    #endregion

    #region GetOldestVideosAsync Tests

    [Fact]
    public async Task GetOldestVideosAsync_ShouldReturnEmpty_WhenNoVideos()
    {
        // Act
        var result = await _service.GetOldestVideosAsync(10);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetOldestVideosAsync_ShouldReturnTopN_SortedByDate()
    {
        // Arrange
        var video1 = await CreateTestVideoWithFile("Oldest", "oldest.mp4", 1024);
        video1.DownloadedAt = DateTime.UtcNow.AddDays(-30);
        await _videoRepository.UpdateAsync(video1);

        var video2 = await CreateTestVideoWithFile("Old", "old.mp4", 1024);
        video2.DownloadedAt = DateTime.UtcNow.AddDays(-15);
        await _videoRepository.UpdateAsync(video2);

        var video3 = await CreateTestVideoWithFile("Recent", "recent.mp4", 1024);
        video3.DownloadedAt = DateTime.UtcNow.AddDays(-1);
        await _videoRepository.UpdateAsync(video3);

        // Act
        var result = await _service.GetOldestVideosAsync(2);

        // Assert
        result.Should().HaveCount(2);
        result[0].Title.Should().Be("Oldest");
        result[1].Title.Should().Be("Old");
    }

    [Fact]
    public async Task GetOldestVideosAsync_ShouldExcludeNullDownloadDates()
    {
        // Arrange
        await CreateTestVideoWithFile("Downloaded", "downloaded.mp4", 1024);

        await _videoRepository.AddAsync(new Video
        {
            Url = "https://example.com/null",
            Title = "Not Downloaded",
            FilePath = null,
            DownloadedAt = null,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var result = await _service.GetOldestVideosAsync(10);

        // Assert
        result.Should().HaveCount(1);
        result[0].Title.Should().Be("Downloaded");
    }

    #endregion

    #region GetDuplicatesByHashAsync Tests

    [Fact]
    public async Task GetDuplicatesByHashAsync_ShouldReturnEmpty_WhenNoDuplicates()
    {
        // Arrange
        await CreateTestVideoWithFileAndHash("Video 1", "video1.mp4", 1024, "hash1");
        await CreateTestVideoWithFileAndHash("Video 2", "video2.mp4", 1024, "hash2");
        await CreateTestVideoWithFileAndHash("Video 3", "video3.mp4", 1024, "hash3");

        // Act
        var result = await _service.GetDuplicatesByHashAsync();

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetDuplicatesByHashAsync_ShouldFindDuplicates_WhenSameHash()
    {
        // Arrange
        await CreateTestVideoWithFileAndHash("Video 1", "video1.mp4", 1024, "duplicate_hash");
        await CreateTestVideoWithFileAndHash("Video 2", "video2.mp4", 1024, "duplicate_hash");
        await CreateTestVideoWithFileAndHash("Video 3", "video3.mp4", 1024, "unique_hash");

        // Act
        var result = await _service.GetDuplicatesByHashAsync();

        // Assert
        result.Should().HaveCount(1);
        result[0].Should().HaveCount(2);
        result[0].Should().Contain(v => v.Title == "Video 1");
        result[0].Should().Contain(v => v.Title == "Video 2");
    }

    [Fact]
    public async Task GetDuplicatesByHashAsync_ShouldFindMultipleGroups()
    {
        // Arrange
        await CreateTestVideoWithFileAndHash("Video 1", "video1.mp4", 1024, "hash_a");
        await CreateTestVideoWithFileAndHash("Video 2", "video2.mp4", 1024, "hash_a");
        await CreateTestVideoWithFileAndHash("Video 3", "video3.mp4", 1024, "hash_b");
        await CreateTestVideoWithFileAndHash("Video 4", "video4.mp4", 1024, "hash_b");
        await CreateTestVideoWithFileAndHash("Video 5", "video5.mp4", 1024, "hash_c");

        // Act
        var result = await _service.GetDuplicatesByHashAsync();

        // Assert
        result.Should().HaveCount(2); // Two duplicate groups (hash_a and hash_b)
        result.Should().Contain(group => group.Count == 2);
    }

    [Fact]
    public async Task GetDuplicatesByHashAsync_ShouldIgnoreNullHashes()
    {
        // Arrange
        await CreateTestVideoWithFile("Video 1", "video1.mp4", 1024); // No hash
        await CreateTestVideoWithFile("Video 2", "video2.mp4", 1024); // No hash
        await CreateTestVideoWithFileAndHash("Video 3", "video3.mp4", 1024, "hash1");

        // Act
        var result = await _service.GetDuplicatesByHashAsync();

        // Assert
        result.Should().BeEmpty(); // Null hashes should not be considered duplicates
    }

    #endregion

    #region CleanupOrphanedFilesAsync Tests

    [Fact]
    public async Task CleanupOrphanedFilesAsync_ShouldReturnZero_WhenNoOrphanedFiles()
    {
        // Arrange
        await CreateTestVideoWithFile("Video 1", "video1.mp4", 1024);

        // Act
        var deletedCount = await _service.CleanupOrphanedFilesAsync();

        // Assert
        deletedCount.Should().Be(0);
    }

    [Fact]
    public async Task CleanupOrphanedFilesAsync_ShouldDeleteOrphanedFiles()
    {
        // Arrange
        await CreateTestVideoWithFile("Video 1", "video1.mp4", 1024);
        var orphanedPath = CreateOrphanedFile("orphaned.mp4", 2048);

        // Act
        var deletedCount = await _service.CleanupOrphanedFilesAsync();

        // Assert
        deletedCount.Should().Be(1);
        File.Exists(orphanedPath).Should().BeFalse();
    }

    [Fact]
    public async Task CleanupOrphanedFilesAsync_ShouldKeepTheFileOfAVideoMarkedAsNotDownloaded()
    {
        var video = await CreateTestVideoWithFile("Video 1", "video1.mp4", 1024);
        var path = video.FilePath!;
        video.FilePath = null;
        video.UnlinkedFilePath = path;
        await _videoRepository.UpdateAsync(video);

        (await _service.CleanupOrphanedFilesAsync()).Should().Be(0);

        File.Exists(path).Should().BeTrue();
    }

    [Fact]
    public async Task CleanupOrphanedFilesAsync_ShouldNotDeleteTrackedFiles()
    {
        // Arrange
        var video = await CreateTestVideoWithFile("Video 1", "video1.mp4", 1024);
        CreateOrphanedFile("orphaned.mp4", 2048);

        // Act
        await _service.CleanupOrphanedFilesAsync();

        // Assert
        File.Exists(video.FilePath!).Should().BeTrue();
    }

    #endregion

    #region CleanupMissingVideosAsync Tests

    [Fact]
    public async Task CleanupMissingVideosAsync_ShouldReturnZero_WhenAllFilesExist()
    {
        // Arrange
        await CreateTestVideoWithFile("Video 1", "video1.mp4", 1024);

        // Act
        var cleanedCount = await _service.CleanupMissingVideosAsync();

        // Assert
        cleanedCount.Should().Be(0);
    }

    [Fact]
    public async Task CleanupMissingVideosAsync_ShouldRemoveEntries_WhenFileMissing()
    {
        // Arrange
        var video = await CreateTestVideoWithFile("Video 1", "video1.mp4", 1024);

        // Delete the file
        if (File.Exists(video.FilePath!))
        {
            File.Delete(video.FilePath);
        }

        // Act
        var cleanedCount = await _service.CleanupMissingVideosAsync();

        // Assert
        cleanedCount.Should().Be(1);
        var deletedVideo = await _videoRepository.GetByIdAsync(video.Id);
        deletedVideo.Should().BeNull();
    }

    [Fact]
    public async Task CleanupMissingVideosAsync_ShouldIgnoreNullFilePaths()
    {
        // Arrange
        await _videoRepository.AddAsync(new Video
        {
            Url = "https://example.com/1",
            Title = "Queued Video",
            FilePath = null,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var cleanedCount = await _service.CleanupMissingVideosAsync();

        // Assert
        cleanedCount.Should().Be(0);
    }

    #endregion

    #region CalculateFolderSizeAsync Tests

    [Fact]
    public async Task CalculateFolderSizeAsync_ShouldReturnZero_WhenFolderEmpty()
    {
        // Arrange
        var emptyFolder = Path.Combine(_testDownloadFolder, "EmptyFolder");
        Directory.CreateDirectory(emptyFolder);

        // Act
        var size = await _service.CalculateFolderSizeAsync(emptyFolder);

        // Assert
        size.Should().Be(0);
    }

    [Fact]
    public async Task CalculateFolderSizeAsync_ShouldCalculateTotalSize()
    {
        // Arrange
        var folder = Path.Combine(_testDownloadFolder, "TestFolder");
        Directory.CreateDirectory(folder);

        await CreateTestFileAsync(Path.Combine(folder, "file1.mp4"), 1024);
        await CreateTestFileAsync(Path.Combine(folder, "file2.mp4"), 2048);
        await CreateTestFileAsync(Path.Combine(folder, "file3.mp4"), 4096);

        // Act
        var size = await _service.CalculateFolderSizeAsync(folder);

        // Assert
        size.Should().Be(1024 + 2048 + 4096);
    }

    [Fact]
    public async Task CalculateFolderSizeAsync_ShouldIncludeSubfolders()
    {
        // Arrange
        var folder = Path.Combine(_testDownloadFolder, "ParentFolder");
        var subfolder = Path.Combine(folder, "SubFolder");
        Directory.CreateDirectory(subfolder);

        await CreateTestFileAsync(Path.Combine(folder, "parent.mp4"), 1024);
        await CreateTestFileAsync(Path.Combine(subfolder, "child.mp4"), 2048);

        // Act
        var size = await _service.CalculateFolderSizeAsync(folder);

        // Assert
        size.Should().Be(1024 + 2048);
    }

    [Fact]
    public async Task CalculateFolderSizeAsync_ShouldThrow_WhenFolderDoesNotExist()
    {
        // Arrange
        var nonExistentFolder = Path.Combine(_testDownloadFolder, "NonExistent");

        // Act & Assert
        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            async () => await _service.CalculateFolderSizeAsync(nonExistentFolder)
        );
    }

    #endregion
}
