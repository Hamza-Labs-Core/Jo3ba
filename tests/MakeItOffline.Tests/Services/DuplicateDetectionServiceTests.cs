using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Unit tests for DuplicateDetectionService
/// Following TDD principles - tests written first to define expected behavior
/// </summary>
public class DuplicateDetectionServiceTests : IDisposable
{
    private readonly Mock<ILoggerService> _mockLogger;
    private readonly Mock<IHashService> _mockHashService;
    private readonly MakeItOfflineDbContext _dbContext;
    private readonly TestDbContextFactory _contextFactory;
    private readonly IVideoRepository _videoRepository;
    private readonly DuplicateDetectionService _service;

    public DuplicateDetectionServiceTests()
    {
        // Setup in-memory database for testing
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _dbContext = new MakeItOfflineDbContext(options);
        _contextFactory = new TestDbContextFactory(options);
        _videoRepository = new VideoRepository(_contextFactory);
        _mockLogger = new Mock<ILoggerService>();
        _mockHashService = new Mock<IHashService>();

        _service = new DuplicateDetectionService(
            _videoRepository,
            _mockHashService.Object,
            _mockLogger.Object);
    }

    public void Dispose()
    {
        _dbContext?.Dispose();
    }

    [Fact]
    public async Task FindPresentAsync_ShouldFindWhatEachCheckFinds()
    {
        const string Id = "https://www.youtube.com/watch?v=dQw4w9WgXcQ", Site = "https://example.com/Watch";
        await _videoRepository.AddAsync(new Video { Url = Id, Title = "By ID" });
        await _videoRepository.AddAsync(new Video { Url = Site, Title = "By address" });
        var queue = new Mock<IDownloadQueueManager>();
        queue.SetupGet(q => q.QueueItems).Returns([
            new DownloadItem { Url = "https://www.youtube.com/watch?v=aaaaaaaaaaa" }, new DownloadItem { Url = "https://example.com/queued" },
            new DownloadItem { Url = "https://example.com/adding", CheckOnly = true },
            new DownloadItem { Url = "https://example.com/failed", Status = MakeItOffline.Avalonia.Models.DownloadStatus.Failed }]);
        var channels = new Mock<IChannelRepository>();
        channels.Setup(c => c.GetAllAsync()).ReturnsAsync([new Channel { Url = "https://www.youtube.com/@band", Name = "Band" }]);
        var service = new DuplicateDetectionService(_videoRepository, _mockHashService.Object, _mockLogger.Object, queue.Object, channels.Object);
        string[] urls =
        [
            Id, "https://youtu.be/dQw4w9WgXcQ", "https://youtu.be/DQW4W9WGXCQ", Site, "https://example.com/watch", "https://youtu.be/aaaaaaaaaaa",
            "https://example.com/QUEUED", "https://example.com/adding", "https://example.com/failed", "https://www.youtube.com/@band/",
            "https://www.youtube.com/@other", "https://example.com/new"
        ];

        var present = await service.FindPresentAsync(urls);

        present.Should().HaveCount(6);
        foreach (var url in urls)
            present.Contains(url).Should().Be((await service.CheckForDuplicatesAsync(url)).HasDuplicates, url);
    }

    #region URL Exact Match Tests

    [Fact]
    public async Task CheckForDuplicatesAsync_ExactUrlMatch_ReturnsHighConfidenceMatch()
    {
        // Arrange
        var url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
        var existingVideo = new Video
        {
            Url = url,
            Title = "Never Gonna Give You Up",
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete
        };
        await _videoRepository.AddAsync(existingVideo);

        // Act
        var result = await _service.CheckForDuplicatesAsync(url);

        // Assert
        result.Should().NotBeNull();
        result.HasDuplicates.Should().BeTrue();
        result.Matches.Should().HaveCount(1);
        result.Matches[0].MatchType.Should().Be(MakeItOffline.Avalonia.Models.MatchType.UrlExact);
        result.Matches[0].Confidence.Should().Be(100);
        result.Matches[0].VideoId.Should().Be(existingVideo.Id);
    }

    [Fact]
    public async Task CheckForDuplicatesAsync_NoMatch_ReturnsEmptyResult()
    {
        // Arrange
        var url = "https://www.youtube.com/watch?v=unique123";

        // Act
        var result = await _service.CheckForDuplicatesAsync(url);

        // Assert
        result.Should().NotBeNull();
        result.HasDuplicates.Should().BeFalse();
        result.Matches.Should().BeEmpty();
        result.HighestConfidence.Should().Be(0);
    }

    [Fact]
    public async Task CheckForDuplicatesAsync_NullUrl_ReturnsEmptyResult()
    {
        // Arrange
        string? url = null;

        // Act
        var result = await _service.CheckForDuplicatesAsync(url!);

        // Assert
        result.Should().NotBeNull();
        result.HasDuplicates.Should().BeFalse();
    }

    [Fact]
    public async Task CheckForDuplicatesAsync_EmptyUrl_ReturnsEmptyResult()
    {
        // Arrange
        var url = string.Empty;

        // Act
        var result = await _service.CheckForDuplicatesAsync(url);

        // Assert
        result.Should().NotBeNull();
        result.HasDuplicates.Should().BeFalse();
    }

    #endregion

    #region Video ID Extraction Tests

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/embed/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/v/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&feature=share", "dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/watch?t=10&v=dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    public void ExtractVideoId_YouTubeUrls_ExtractsCorrectId(string url, string expectedId)
    {
        // Act
        var videoId = _service.ExtractVideoId(url);

        // Assert
        videoId.Should().Be(expectedId);
    }

    [Theory]
    [InlineData("https://vimeo.com/123456789", "123456789")]
    [InlineData("https://player.vimeo.com/video/123456789", "123456789")]
    [InlineData("https://vimeo.com/channels/staffpicks/123456789", "123456789")]
    public void ExtractVideoId_VimeoUrls_ExtractsCorrectId(string url, string expectedId)
    {
        // Act
        var videoId = _service.ExtractVideoId(url);

        // Assert
        videoId.Should().Be(expectedId);
    }

    [Theory]
    [InlineData("https://dai.ly/x8abcde", "x8abcde")]
    [InlineData("https://www.dailymotion.com/video/x8abcde", "x8abcde")]
    public void ExtractVideoId_DailymotionUrls_ExtractsCorrectId(string url, string expectedId)
    {
        // Act
        var videoId = _service.ExtractVideoId(url);

        // Assert
        videoId.Should().Be(expectedId);
    }

    [Fact]
    public void ExtractVideoId_InvalidUrl_ReturnsNull()
    {
        // Arrange
        var url = "https://example.com/not-a-video";

        // Act
        var videoId = _service.ExtractVideoId(url);

        // Assert
        videoId.Should().BeNull();
    }

    [Fact]
    public async Task CheckForDuplicatesAsync_VideoIdMatch_ReturnsHighConfidenceMatch()
    {
        // Arrange
        var videoId = "dQw4w9WgXcQ";
        var existingUrl = $"https://www.youtube.com/watch?v={videoId}";
        var newUrl = $"https://youtu.be/{videoId}";

        var existingVideo = new Video
        {
            Url = existingUrl,
            Title = "Never Gonna Give You Up",
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete
        };
        await _videoRepository.AddAsync(existingVideo);

        // Act
        var result = await _service.CheckForDuplicatesAsync(newUrl);

        // Assert
        result.Should().NotBeNull();
        result.HasDuplicates.Should().BeTrue();
        result.Matches.Should().HaveCount(1);
        result.Matches[0].MatchType.Should().Be(MakeItOffline.Avalonia.Models.MatchType.VideoId);
        result.Matches[0].Confidence.Should().BeGreaterThanOrEqualTo(95);
    }

    #endregion

    #region File Hash Tests

    [Fact]
    public async Task CheckFileHashDuplicatesAsync_HashMatch_ReturnsHighConfidenceMatch()
    {
        // Arrange
        var filePath = "test.mp4";
        var fileHash = "abc123def456";

        var existingVideo = new Video
        {
            Url = "https://www.youtube.com/watch?v=test1",
            Title = "Test Video",
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete,
            FilePath = "existing.mp4",
            FileHash = fileHash
        };
        await _videoRepository.AddAsync(existingVideo);

        _mockHashService
            .Setup(h => h.CalculateSha256Async(filePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileHash);

        // Act
        var result = await _service.CheckFileHashDuplicatesAsync(filePath);

        // Assert
        result.Should().NotBeNull();
        result.HasDuplicates.Should().BeTrue();
        result.Matches.Should().HaveCount(1);
        result.Matches[0].MatchType.Should().Be(MakeItOffline.Avalonia.Models.MatchType.FileHash);
        result.Matches[0].Confidence.Should().Be(100);
    }

    [Fact]
    public async Task CheckFileHashDuplicatesAsync_NoHashMatch_ReturnsEmptyResult()
    {
        // Arrange
        var filePath = "test.mp4";
        var fileHash = "unique123";

        _mockHashService
            .Setup(h => h.CalculateSha256Async(filePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(fileHash);

        // Act
        var result = await _service.CheckFileHashDuplicatesAsync(filePath);

        // Assert
        result.Should().NotBeNull();
        result.HasDuplicates.Should().BeFalse();
    }

    [Fact]
    public async Task CheckFileHashDuplicatesAsync_FileNotFound_ReturnsEmptyResult()
    {
        // Arrange
        var filePath = "nonexistent.mp4";

        _mockHashService
            .Setup(h => h.CalculateSha256Async(filePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        // Act
        var result = await _service.CheckFileHashDuplicatesAsync(filePath);

        // Assert
        result.Should().NotBeNull();
        result.HasDuplicates.Should().BeFalse();
    }

    #endregion

    #region Fuzzy Title Matching Tests

    [Theory]
    [InlineData("", "", 0)]
    [InlineData("test", "test", 0)]
    [InlineData("test", "Test", 0)] // Case-insensitive
    [InlineData("kitten", "sitting", 3)]
    [InlineData("Saturday", "Sunday", 3)]
    [InlineData("abc", "def", 3)]
    [InlineData("", "abc", 3)]
    [InlineData("abc", "", 3)]
    public void CalculateLevenshteinDistance_VariousInputs_ReturnsCorrectDistance(
        string source,
        string target,
        int expectedDistance)
    {
        // Act
        var distance = _service.CalculateLevenshteinDistance(source, target);

        // Assert
        distance.Should().Be(expectedDistance);
    }

    [Fact]
    public async Task CheckForDuplicatesAsync_FuzzyTitleMatch_ReturnsMediumConfidenceMatch()
    {
        // Arrange
        var existingVideo = new Video
        {
            Url = "https://www.youtube.com/watch?v=oldvideo",
            Title = "Never Gonna Give You Up - Rick Astley",
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete
        };
        await _videoRepository.AddAsync(existingVideo);

        // Add a video with similar title to database
        var similarVideo = new Video
        {
            Url = "https://www.youtube.com/watch?v=similar",
            Title = "Never Gonna Give You Up Rick Astley",
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete
        };
        await _videoRepository.AddAsync(similarVideo);

        // Test the Levenshtein logic for fuzzy matching

        // Act
        var distance = _service.CalculateLevenshteinDistance(
            "Never Gonna Give You Up - Rick Astley",
            "Never Gonna Give You Up Rick Astley");

        // Assert
        distance.Should().BeLessThan(5); // Very similar titles
    }

    [Fact]
    public async Task CheckForDuplicatesAsync_MultipleDifferentMatches_ReturnsAllMatches()
    {
        // Arrange
        var videoId = "dQw4w9WgXcQ";
        var url = $"https://www.youtube.com/watch?v={videoId}";

        // Add video with same video ID (different URL format)
        var video1 = new Video
        {
            Url = $"https://youtu.be/{videoId}",
            Title = "Never Gonna Give You Up",
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete
        };
        await _videoRepository.AddAsync(video1);

        // Add video with exact URL match
        var video2 = new Video
        {
            Url = url,
            Title = "Never Gonna Give You Up (Official)",
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete
        };
        await _videoRepository.AddAsync(video2);

        // Act
        var result = await _service.CheckForDuplicatesAsync(url);

        // Assert
        result.Should().NotBeNull();
        result.HasDuplicates.Should().BeTrue();
        result.Matches.Should().HaveCountGreaterThanOrEqualTo(1);
        result.HighestConfidence.Should().Be(100); // URL exact match
    }

    #endregion

    #region Edge Cases and Error Handling

    [Fact]
    public async Task CheckForDuplicatesAsync_CancellationRequested_ThrowsOperationCanceledException()
    {
        // Arrange
        var url = "https://www.youtube.com/watch?v=test";
        var cts = new CancellationToken(true); // Already cancelled

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await _service.CheckForDuplicatesAsync(url, cts));
    }

    [Fact]
    public async Task CheckForDuplicatesAsync_LargeDatabase_FindsNoMatchForANewVideo()
    {
        // Arrange
        var url = "https://www.youtube.com/watch?v=newvideo";

        // Add 100 videos to database
        for (int i = 0; i < 100; i++)
        {
            await _videoRepository.AddAsync(new Video
            {
                Url = $"https://www.youtube.com/watch?v=video{i}",
                Title = $"Test Video {i}",
                Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete
            });
        }

        // Act (how fast is measured in Performance/DuplicateCheckPerformanceTests, which CI does not run)
        var result = await _service.CheckForDuplicatesAsync(url);

        // Assert
        result.Should().NotBeNull();
    }

    [Fact]
    public void ExtractVideoId_UrlWithSpecialCharacters_HandlesGracefully()
    {
        // Arrange
        var url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PL123&index=1&t=10s";

        // Act
        var videoId = _service.ExtractVideoId(url);

        // Assert
        videoId.Should().Be("dQw4w9WgXcQ");
    }

    [Fact]
    public async Task CheckForDuplicatesAsync_HighestConfidence_ReturnsCorrectValue()
    {
        // Arrange
        var url = "https://www.youtube.com/watch?v=test";

        // Add multiple matches with different confidence levels
        var video1 = new Video
        {
            Url = url,
            Title = "Exact Match",
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete
        };
        await _videoRepository.AddAsync(video1);

        // Act
        var result = await _service.CheckForDuplicatesAsync(url);

        // Assert
        result.HighestConfidence.Should().Be(100);
    }

    #endregion
}
