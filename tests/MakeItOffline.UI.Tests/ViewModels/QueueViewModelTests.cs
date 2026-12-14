using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Xunit;
using NSubstitute;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.UI.Tests.ViewModels;

/// <summary>
/// QueueViewModel starts a DispatcherTimer in its constructor, so even property tests need the headless UI session.
/// </summary>
public class QueueViewModelTests
{
    private readonly IDownloadQueueManager _mockQueueManager;
    private readonly ILoggerService _mockLogger;
    private readonly IBatchImportService _mockBatchImport;
    private readonly QueueViewModel _viewModel;

    public QueueViewModelTests()
    {
        _mockQueueManager = Substitute.For<IDownloadQueueManager>();
        _mockLogger = Substitute.For<ILoggerService>();
        _mockBatchImport = Substitute.For<IBatchImportService>();

        // Setup default mock behavior
        _mockQueueManager.QueueItems
            .Returns(new System.Collections.ObjectModel.ObservableCollection<DownloadItem>());
        _mockQueueManager.MaxConcurrentDownloads.Returns(3);
        _mockQueueManager.GetStatisticsAsync()
            .Returns(Task.FromResult(new DownloadQueueStatistics()));

        _viewModel = new QueueViewModel(_mockQueueManager, _mockLogger, _mockBatchImport);
    }

    #region Playlist URL Detection Tests

    [AvaloniaTheory]
    [InlineData("https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf", true)]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf", true)]
    [InlineData("https://youtube.com/playlist?list=PLtest123", true)]
    [InlineData("http://www.youtube.com/playlist?list=PLtest123", true)]
    [InlineData("https://m.youtube.com/playlist?list=PLtest123", true)]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", false)]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", false)]
    [InlineData("https://vimeo.com/123456789", false)]
    [InlineData("", false)]
    [InlineData("not-a-url", false)]
    public void IsPlaylistUrl_ShouldDetectPlaylistUrls(string? url, bool expectedIsPlaylist)
    {
        // Act
        var result = _viewModel.IsPlaylistUrl(url);

        // Assert
        Assert.Equal(expectedIsPlaylist, result);
    }

    [AvaloniaFact]
    public void IsPlaylistUrl_WithYouTubeChannel_ShouldReturnFalse()
    {
        // Arrange
        var channelUrl = "https://www.youtube.com/channel/UCtest123";

        // Act
        var result = _viewModel.IsPlaylistUrl(channelUrl);

        // Assert
        Assert.False(result);
    }

    [AvaloniaFact]
    public void IsPlaylistUrl_WithYouTubeUser_ShouldReturnFalse()
    {
        // Arrange
        var userUrl = "https://www.youtube.com/user/testuser";

        // Act
        var result = _viewModel.IsPlaylistUrl(userUrl);

        // Assert
        Assert.False(result);
    }

    [AvaloniaFact]
    public void IsPlaylistUrl_WithNull_ShouldReturnFalse()
    {
        // Act
        var result = _viewModel.IsPlaylistUrl(null);

        // Assert
        Assert.False(result);
    }

    #endregion

    #region Playlist Mode Tests

    [AvaloniaFact]
    public void IsPlaylistMode_InitialValue_ShouldBeFalse()
    {
        // Assert
        Assert.False(_viewModel.IsPlaylistMode);
    }

    [AvaloniaFact]
    public void PlaylistVideoCount_InitialValue_ShouldBeZero()
    {
        // Assert
        Assert.Equal(0, _viewModel.PlaylistVideoCount);
    }

    [AvaloniaFact]
    public void PlaylistTitle_InitialValue_ShouldBeEmpty()
    {
        // Assert
        Assert.Equal(string.Empty, _viewModel.PlaylistTitle);
    }

    [AvaloniaFact]
    public void IsPlaylistMode_CanBeSet_ShouldUpdateProperty()
    {
        // Act
        _viewModel.IsPlaylistMode = true;

        // Assert
        Assert.True(_viewModel.IsPlaylistMode);
    }

    [AvaloniaFact]
    public void PlaylistVideoCount_CanBeSet_ShouldUpdateProperty()
    {
        // Act
        _viewModel.PlaylistVideoCount = 42;

        // Assert
        Assert.Equal(42, _viewModel.PlaylistVideoCount);
    }

    [AvaloniaFact]
    public void PlaylistTitle_CanBeSet_ShouldUpdateProperty()
    {
        // Act
        _viewModel.PlaylistTitle = "Test Playlist";

        // Assert
        Assert.Equal("Test Playlist", _viewModel.PlaylistTitle);
    }

    #endregion

    #region Playlist Options Tests

    [AvaloniaFact]
    public void DownloadThumbnails_InitialValue_ShouldBeFalse()
    {
        // Assert
        Assert.False(_viewModel.DownloadThumbnails);
    }

    [AvaloniaFact]
    public void DownloadSubtitles_InitialValue_ShouldBeFalse()
    {
        // Assert
        Assert.False(_viewModel.DownloadSubtitles);
    }

    [AvaloniaFact]
    public void DownloadThumbnails_CanBeSet_ShouldUpdateProperty()
    {
        // Act
        _viewModel.DownloadThumbnails = true;

        // Assert
        Assert.True(_viewModel.DownloadThumbnails);
    }

    [AvaloniaFact]
    public void DownloadSubtitles_CanBeSet_ShouldUpdateProperty()
    {
        // Act
        _viewModel.DownloadSubtitles = true;

        // Assert
        Assert.True(_viewModel.DownloadSubtitles);
    }

    #endregion

    #region Basic ViewModel Tests

    [AvaloniaFact]
    public void Constructor_ShouldInitializeProperties()
    {
        // Assert
        Assert.NotNull(_viewModel.QueueItems);
        Assert.NotNull(_viewModel.Statistics);
        Assert.Equal(string.Empty, _viewModel.NewUrl);
        Assert.False(_viewModel.IsAddUrlDialogOpen);
    }

    [AvaloniaFact]
    public void MaxConcurrentDownloads_WhenChanged_ShouldUpdateQueueManager()
    {
        // Act
        _viewModel.MaxConcurrentDownloads = 5;

        // Assert
        _mockQueueManager.Received(1).MaxConcurrentDownloads = 5;
    }

    #endregion
}
