using System;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using Xunit;

namespace MakeItOffline.Tests.Models;

public class DownloadItemTests
{
    [Fact]
    public void Constructor_ShouldInitializeWithDefaults()
    {
        // Act
        var item = new DownloadItem();

        // Assert
        item.Id.Should().NotBeNullOrEmpty();
        item.Url.Should().BeEmpty();
        item.Title.Should().Be("Loading...");
        item.ThumbnailUrl.Should().BeEmpty();
        item.Status.Should().Be(DownloadStatus.Queued);
        item.Progress.Should().Be(0.0);
        item.ProgressInfo.Should().Be("Queued");
        item.DownloadedBytes.Should().Be(0);
        item.TotalBytes.Should().Be(0);
        item.DownloadSpeed.Should().Be(0.0);
        item.ErrorMessage.Should().BeEmpty();
        item.AddedDate.Should().BeCloseTo(DateTime.Now, TimeSpan.FromSeconds(5));
        item.CompletedDate.Should().BeNull();
    }

    [Fact]
    public void Id_ShouldBeUnique()
    {
        // Act
        var item1 = new DownloadItem();
        var item2 = new DownloadItem();

        // Assert
        item1.Id.Should().NotBe(item2.Id);
    }

    [Fact]
    public void Properties_ShouldBeSettable()
    {
        // Arrange
        var item = new DownloadItem();

        // Act
        item.Url = "https://example.com/video";
        item.Title = "Test Video";
        item.Status = DownloadStatus.Downloading;
        item.Progress = 50.5;
        item.TotalBytes = 1000000;
        item.DownloadedBytes = 500000;
        item.DownloadSpeed = 10000;

        // Assert
        item.Url.Should().Be("https://example.com/video");
        item.Title.Should().Be("Test Video");
        item.Status.Should().Be(DownloadStatus.Downloading);
        item.Progress.Should().Be(50.5);
        item.TotalBytes.Should().Be(1000000);
        item.DownloadedBytes.Should().Be(500000);
        item.DownloadSpeed.Should().Be(10000);
    }

    [Fact]
    [EnglishNumbers]
    public void ProgressText_WhenDownloading_ShouldShowProgressAndSpeed()
    {
        // Arrange
        var item = new DownloadItem
        {
            Status = DownloadStatus.Downloading,
            Progress = 75.5,
            DownloadedBytes = 7500000, // 7.5 MB
            TotalBytes = 10000000,      // 10 MB
            DownloadSpeedBytesPerSecond = 500000 // 500 KB/s
        };

        // Act
        var progressText = item.ProgressText;

        // Assert
        progressText.Should().Contain("75.5%");
        progressText.Should().Contain("MB");
    }

    [Fact]
    public void ProgressText_WhenComplete_ShouldShowTotalSize()
    {
        // Arrange
        var item = new DownloadItem
        {
            Status = DownloadStatus.Complete,
            TotalBytes = 10000000 // 10 MB
        };

        // Act
        var progressText = item.ProgressText;

        // Assert
        progressText.Should().Contain("Complete");
        progressText.Should().Contain("MB");
    }

    [Fact]
    public void ProgressText_WhenFailed_ShouldShowErrorMessage()
    {
        // Arrange
        var item = new DownloadItem
        {
            Status = DownloadStatus.Failed,
            ErrorMessage = "Network error"
        };

        // Act
        var progressText = item.ProgressText;

        // Assert
        progressText.Should().Contain("Failed");
        progressText.Should().Contain("Network error");
    }

    [Fact]
    public void ProgressText_WhenCancelled_ShouldShowCancelled()
    {
        // Arrange
        var item = new DownloadItem
        {
            Status = DownloadStatus.Cancelled
        };

        // Act
        var progressText = item.ProgressText;

        // Assert
        progressText.Should().Be("Cancelled");
    }

    [Fact]
    public void ProgressText_WhenQueued_ShouldShowProgressInfo()
    {
        // Arrange
        var item = new DownloadItem
        {
            Status = DownloadStatus.Queued,
            ProgressInfo = "Waiting in queue..."
        };

        // Act
        var progressText = item.ProgressText;

        // Assert
        progressText.Should().Be("Waiting in queue...");
    }

    [Fact]
    public void ProgressText_WhenPaused_ShouldShowProgressInfo()
    {
        // Arrange
        var item = new DownloadItem
        {
            Status = DownloadStatus.Paused,
            ProgressInfo = "Paused at 50%"
        };

        // Act
        var progressText = item.ProgressText;

        // Assert
        progressText.Should().Be("Paused at 50%");
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(1048576, "1 MB")]
    [InlineData(1073741824, "1 GB")]
    [InlineData(1099511627776, "1 TB")]
    public void FormatBytes_ShouldFormatCorrectly(long bytes, string expected)
    {
        // Arrange
        var item = new DownloadItem
        {
            Status = DownloadStatus.Complete,
            TotalBytes = bytes
        };

        // Act
        var progressText = item.ProgressText;

        // Assert
        progressText.Should().Contain(expected);
    }

    [Fact]
    public void CompletedDate_ShouldBeNullByDefault()
    {
        // Arrange & Act
        var item = new DownloadItem();

        // Assert
        item.CompletedDate.Should().BeNull();
    }

    [Fact]
    public void CompletedDate_ShouldBeSettable()
    {
        // Arrange
        var item = new DownloadItem();
        var completedDate = DateTime.Now;

        // Act
        item.CompletedDate = completedDate;

        // Assert
        item.CompletedDate.Should().BeCloseTo(completedDate, TimeSpan.FromMilliseconds(10));
    }
}
