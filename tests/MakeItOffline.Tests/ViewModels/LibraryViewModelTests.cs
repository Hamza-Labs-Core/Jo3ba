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
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// Tests for LibraryViewModel - Video Library Browser with performance requirements
/// Must support 100k+ videos with virtualization and paged loading
/// </summary>
public class LibraryViewModelTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly IVideoRepository _repository;
    private LibraryViewModel? _defaultViewModel;

    /// <summary>
    /// Made on first use: a view model loads in the background, and one made for every test would read the shared
    /// in-memory connection while the test seeds it (a SQLite connection is not safe to use from two threads).
    /// </summary>
    private LibraryViewModel _viewModel => _defaultViewModel ??= new LibraryViewModel(_repository, _contextFactory);

    public LibraryViewModelTests()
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
        _repository = new VideoRepository(_contextFactory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    #region Initialization Tests

    [Fact]
    public async Task Constructor_ShouldInitializeWithEmptyVideos()
    {
        // Arrange & Act (constructor already called)
        await TestWait.ForIdleAsync(_viewModel);

        // Assert
        _viewModel.Videos.Should().NotBeNull();
        _viewModel.TotalCount.Should().Be(0);
        _viewModel.LoadedCount.Should().Be(0);
        _viewModel.CanGoNext.Should().BeFalse();
    }

    [Fact]
    public async Task Constructor_ShouldLoadFirstPage()
    {
        // Arrange - Add test videos
        for (int i = 0; i < 100; i++)
        {
            await _repository.AddAsync(new Video
            {
                Url = $"https://example.com/video{i}",
                Title = $"Video {i}",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow.AddHours(-i)
            });
        }

        // Act - Create new view model to trigger initialization
        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        viewModel.Videos.Should().HaveCount(25); // Default page size is 25
        viewModel.TotalCount.Should().Be(100);
        viewModel.LoadedCount.Should().Be(25);
        viewModel.CanGoNext.Should().BeTrue();
    }

    #endregion

    #region Paged Loading Tests

    [Fact]
    public async Task GoToNextPageAsync_ShouldLoadNextPage()
    {
        // Arrange - Add 100 videos
        for (int i = 0; i < 100; i++)
        {
            await _repository.AddAsync(new Video
            {
                Url = $"https://example.com/video{i}",
                Title = $"Video {i}",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow.AddHours(-i)
            });
        }

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Act - Go to second page
        await viewModel.GoToNextPageCommand.ExecuteAsync(null);
        await TestWait.ForIdleAsync(viewModel);

        // Assert - With 100 videos and 25 per page, page 2 shows items 26-50 (25 items)
        viewModel.Videos.Should().HaveCount(25);
        viewModel.CurrentPage.Should().Be(2);
        viewModel.TotalPages.Should().Be(4); // 100 videos / 25 per page = 4 pages
        viewModel.CanGoNext.Should().BeTrue(); // Pages 3 and 4 remaining
    }

    [Fact]
    public async Task GoToNextPageAsync_WhenOnLastPage_ShouldNotNavigate()
    {
        // Arrange - Add exactly 25 videos (one page with default page size)
        for (int i = 0; i < 25; i++)
        {
            await _repository.AddAsync(new Video
            {
                Url = $"https://example.com/video{i}",
                Title = $"Video {i}",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow
            });
        }

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Act - Try to go to next page when already on last page
        viewModel.CurrentPage.Should().Be(1);
        viewModel.CanGoNext.Should().BeFalse();

        // Assert
        viewModel.Videos.Should().HaveCount(25);
        viewModel.TotalPages.Should().Be(1);
    }

    [Fact]
    public async Task GoToLastPageAsync_ShouldNavigateToLastPage()
    {
        // Arrange - 150 videos / 25 per page = 6 pages
        for (int i = 0; i < 150; i++)
        {
            await _repository.AddAsync(new Video
            {
                Url = $"https://example.com/video{i}",
                Title = $"Video {i}",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow
            });
        }

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Act - Navigate to last page
        await viewModel.GoToLastPageCommand.ExecuteAsync(null);
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        viewModel.CurrentPage.Should().Be(6);
        viewModel.TotalCount.Should().Be(150);
        viewModel.TotalPages.Should().Be(6);
        viewModel.CanGoNext.Should().BeFalse();
        viewModel.CanGoPrevious.Should().BeTrue();
    }

    #endregion

    #region Search Tests

    [Fact]
    public async Task SearchAsync_WithQuery_ShouldFilterVideos()
    {
        // Arrange
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/tutorial1",
            Title = "C# Tutorial",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/tutorial2",
            Title = "Python Tutorial",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/other",
            Title = "Random Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Act
        viewModel.SearchQuery = "Tutorial";
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        viewModel.Videos.Should().HaveCount(2);
        viewModel.Videos.Should().AllSatisfy(v => v.Title.Should().Contain("Tutorial"));
    }

    [Fact]
    public async Task SearchAsync_WithEmptyQuery_ShouldShowAllVideos()
    {
        // Arrange
        for (int i = 0; i < 10; i++)
        {
            await _repository.AddAsync(new Video
            {
                Url = $"https://example.com/video{i}",
                Title = $"Video {i}",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow
            });
        }

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // First search
        viewModel.SearchQuery = "Video";
        await TestWait.ForIdleAsync(viewModel);

        // Act - Clear search
        viewModel.SearchQuery = "";
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        viewModel.Videos.Should().HaveCount(10);
        viewModel.TotalCount.Should().Be(10);
    }

    [Fact]
    public async Task SearchAsync_ShouldUpdateTotalCount()
    {
        // Arrange
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/match1",
            Title = "Matching Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/other",
            Title = "Other Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Act
        viewModel.SearchQuery = "Matching";
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        viewModel.TotalCount.Should().Be(1);
        viewModel.LoadedCount.Should().Be(1);
    }

    #endregion

    #region Sort Tests

    [Fact]
    public async Task SelectedSort_WhenChanged_ShouldReorderVideos()
    {
        foreach (var title in new[] { "AAA", "CCC", "BBB" })
        {
            await _repository.AddAsync(new Video
            {
                Url = $"https://example.com/{title}",
                Title = title,
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow
            });
        }

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        viewModel.SelectedSort = VideoSortBy.Title;
        await TestWait.ForIdleAsync(viewModel);

        viewModel.Videos.Select(v => v.Title).Should().Equal("CCC", "BBB", "AAA");
    }

    [Fact]
    public async Task ChangeSortAsync_ShouldReorderVideos()
    {
        // Arrange
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/a",
            Title = "AAA",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/c",
            Title = "CCC",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/b",
            Title = "BBB",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Act
        await viewModel.ChangeSortCommand.ExecuteAsync(VideoSortBy.Title);
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        viewModel.Videos[0].Title.Should().Be("CCC"); // Descending by default
        viewModel.Videos[1].Title.Should().Be("BBB");
        viewModel.Videos[2].Title.Should().Be("AAA");
    }

    [Fact]
    public async Task ChangeSortAsync_SameSort_ShouldToggleDirection()
    {
        // Arrange
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/a",
            Title = "AAA",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/b",
            Title = "BBB",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Act - Sort by title descending
        await viewModel.ChangeSortCommand.ExecuteAsync(VideoSortBy.Title);
        await TestWait.ForIdleAsync(viewModel);
        var firstOrder = viewModel.Videos[0].Title;

        // Act - Toggle to ascending
        await viewModel.ChangeSortCommand.ExecuteAsync(VideoSortBy.Title);
        await TestWait.ForIdleAsync(viewModel);
        var secondOrder = viewModel.Videos[0].Title;

        // Assert
        firstOrder.Should().Be("BBB");
        secondOrder.Should().Be("AAA");
    }

    #endregion

    #region Status Filter Tests

    [Fact]
    public async Task ApplyFilterAsync_WithStatus_ShouldFilterVideos()
    {
        // Arrange
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/complete",
            Title = "Complete Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/failed",
            Title = "Failed Video",
            Status = DownloadStatus.Failed,
            CreatedAt = DateTime.UtcNow
        });

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Act
        viewModel.StatusFilter = DownloadStatus.Complete;
        await viewModel.ApplyFilterCommand.ExecuteAsync(null);
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        viewModel.Videos.Should().HaveCount(1);
        viewModel.Videos[0].Status.Should().Be(DownloadStatus.Complete);
    }

    #endregion

    #region Video Action Tests

    [Fact]
    public async Task DeleteVideoAsync_ShouldRemoveFromList()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/delete",
            Title = "To Delete",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(video);

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Act
        await viewModel.DeleteVideoCommand.ExecuteAsync(video);
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        viewModel.Videos.Should().NotContain(video);
        viewModel.TotalCount.Should().Be(0);
    }

    [Fact]
    public void OpenVideoFile_WithValidPath_ShouldNotThrow()
    {
        // Arrange
        var videoPath = OperatingSystem.IsWindows()
            ? "C:\\Videos\\test.mp4"
            : "/home/videos/test.mp4";

        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            FilePath = videoPath,
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };

        // Act
        Action act = () => _viewModel.OpenVideoFileCommand.Execute(video);

        // Assert - Should not throw (file doesn't exist but command handles it)
        act.Should().NotThrow();
    }

    [Fact]
    public void OpenVideoFolder_WithValidPath_ShouldNotThrow()
    {
        // Arrange
        var videoPath = OperatingSystem.IsWindows()
            ? "C:\\Videos\\test.mp4"
            : "/home/videos/test.mp4";

        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            FilePath = videoPath,
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };

        // Act
        Action act = () => _viewModel.OpenVideoFolderCommand.Execute(video);

        // Assert
        act.Should().NotThrow();
    }

    [Fact]
    public async Task ReDownloadVideoAsync_ShouldLeaveTheVideoAsItIsUntilTheDownloadStarts()
    {
        // Arrange
        var videoPath = OperatingSystem.IsWindows()
            ? "C:\\Videos\\failed.mp4"
            : "/home/videos/failed.mp4";

        var video = new Video
        {
            Url = "https://example.com/redownload",
            Title = "To Redownload",
            Status = DownloadStatus.Failed,
            FilePath = videoPath,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(video);

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);
        var testVideo = viewModel.Videos[0];

        // Act
        await viewModel.ReDownloadVideoCommand.ExecuteAsync(testVideo);
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        var updated = await _repository.GetByIdAsync(testVideo.Id);
        updated!.Status.Should().Be(DownloadStatus.Failed);
        updated.FilePath.Should().Be(videoPath);
    }

    #endregion

    #region Refresh Tests

    [Fact]
    public async Task RefreshAsync_ShouldReloadData()
    {
        // Arrange
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/initial",
            Title = "Initial Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);
        var initialCount = viewModel.Videos.Count;

        // Add more videos directly to repository
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/new",
            Title = "New Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        await viewModel.RefreshCommand.ExecuteAsync(null);
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        viewModel.Videos.Count.Should().BeGreaterThan(initialCount);
        viewModel.TotalCount.Should().Be(2);
    }

    #endregion

    #region Large Library Tests

    // How fast these load is measured in Performance/LibraryViewModelTimingTests, which CI does not run: a time limit
    // here failed whenever the test machine was busy.

    [Fact]
    public async Task PagedLoading_With1000Videos_ShouldLoadOnlyTheFirstPage()
    {
        // Arrange - Add 1000 videos
        var videos = new List<Video>();
        for (int i = 0; i < 1000; i++)
        {
            videos.Add(new Video
            {
                Url = $"https://example.com/video{i}",
                Title = $"Video {i}",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow.AddHours(-i)
            });
        }
        _context.Videos.AddRange(videos);
        await _context.SaveChangesAsync();

        // Act
        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        viewModel.Videos.Should().HaveCount(25); // Only first page loaded (default page size is 25)
        viewModel.TotalCount.Should().Be(1000);
    }

    [Fact]
    public async Task Search_WithLargeDataset_ShouldCountEveryMatch()
    {
        // Arrange - Add 500 videos
        for (int i = 0; i < 500; i++)
        {
            await _repository.AddAsync(new Video
            {
                Url = $"https://example.com/video{i}",
                Title = i % 10 == 0 ? $"Tutorial {i}" : $"Video {i}",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow
            });
        }

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Act
        viewModel.SearchQuery = "Tutorial";
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        viewModel.TotalCount.Should().Be(50);
        viewModel.Videos.Should().HaveCountLessThanOrEqualTo(50); // Results should match query
        viewModel.Videos.Should().OnlyContain(v => v.Title.StartsWith("Tutorial"));
    }

    #endregion

    #region Favorites Tests

    [Fact]
    public async Task ToggleFavoriteCommand_WhenNotFavorite_ShouldSetToFavorite()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/favorite",
            Title = "Video to Favorite",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = false,
            FavoriteChangedAt = null
        };
        await _repository.AddAsync(video);

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);
        var testVideo = viewModel.Videos[0];

        // Act
        await viewModel.ToggleFavoriteCommand.ExecuteAsync(testVideo);
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        var result = await _repository.GetByIdAsync(testVideo.Id);
        result.Should().NotBeNull();
        result!.IsFavorite.Should().BeTrue();
        result.FavoriteChangedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task ToggleFavoriteCommand_WhenFavorite_ShouldUnsetFavorite()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/unfavorite",
            Title = "Video to Unfavorite",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = true,
            FavoriteChangedAt = DateTime.UtcNow.AddHours(-1)
        };
        await _repository.AddAsync(video);

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);
        var testVideo = viewModel.Videos[0];

        // Act
        await viewModel.ToggleFavoriteCommand.ExecuteAsync(testVideo);
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        var result = await _repository.GetByIdAsync(testVideo.Id);
        result.Should().NotBeNull();
        result!.IsFavorite.Should().BeFalse();
    }

    [Fact]
    public async Task ToggleFavoriteCommand_ShouldUpdateVideoInList()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/update",
            Title = "Video to Update",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = false,
            FavoriteChangedAt = null
        };
        await _repository.AddAsync(video);

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);
        var testVideo = viewModel.Videos[0];
        var initialFavoriteState = testVideo.IsFavorite;

        // Act
        await viewModel.ToggleFavoriteCommand.ExecuteAsync(testVideo);
        await TestWait.ForIdleAsync(viewModel);

        // Assert - The video in the collection is replaced, so check the collection item
        var updatedVideo = viewModel.Videos[0];
        updatedVideo.IsFavorite.Should().Be(!initialFavoriteState);
    }

    [Fact]
    public async Task ApplyFilterAsync_WithFavorites_ShouldShowOnlyFavorites()
    {
        // Arrange
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/fav1",
            Title = "Favorite 1",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = true,
            FavoriteChangedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/notfav",
            Title = "Not Favorite",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = false,
            FavoriteChangedAt = null
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/fav2",
            Title = "Favorite 2",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = true,
            FavoriteChangedAt = DateTime.UtcNow
        });

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Act - We'll need to add a Favorites filter value
        viewModel.IsFavoritesFilter = true;
        await viewModel.ApplyFilterCommand.ExecuteAsync(null);
        await TestWait.ForIdleAsync(viewModel);

        // Assert
        viewModel.Videos.Should().HaveCount(2);
        viewModel.Videos.Should().OnlyContain(v => v.IsFavorite);
    }

    #endregion

    #region Row Delete Tests

    private async Task<(LibraryViewModel ViewModel, Video Video)> CreateWithOneVideoAsync()
    {
        var video = await _repository.AddAsync(new Video
        {
            Url = "https://example.com/row",
            Title = "Row",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);
        return (viewModel, viewModel.Videos.Single(v => v.Id == video.Id));
    }

    [Fact]
    public async Task DeleteVideoCommand_WhenRowIsNotSelected_ShouldStillBeEnabledForThatRow()
    {
        var (viewModel, video) = await CreateWithOneVideoAsync();

        viewModel.SelectedVideo.Should().BeNull();
        viewModel.DeleteVideoCommand.CanExecute(video).Should().BeTrue();
        viewModel.DeleteVideoCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task RequestDeleteVideo_ShouldOnlyAskForConfirmation()
    {
        var (viewModel, video) = await CreateWithOneVideoAsync();

        viewModel.RequestDeleteVideoCommand.Execute(video);
        await viewModel.DeleteFilesPlanTask;

        viewModel.IsDeleteConfirmOpen.Should().BeTrue();
        viewModel.VideoPendingDelete.Should().Be(video);
        (await _repository.GetByIdAsync(video.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task CancelDeleteVideo_ShouldKeepTheVideo()
    {
        var (viewModel, video) = await CreateWithOneVideoAsync();
        viewModel.RequestDeleteVideoCommand.Execute(video);
        await viewModel.DeleteFilesPlanTask;

        viewModel.CancelDeleteVideoCommand.Execute(null);

        viewModel.IsDeleteConfirmOpen.Should().BeFalse();
        (await _repository.GetByIdAsync(video.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task ConfirmDeleteVideo_ShouldRemoveTheVideo()
    {
        var (viewModel, video) = await CreateWithOneVideoAsync();
        viewModel.RequestDeleteVideoCommand.Execute(video);
        await viewModel.DeleteFilesPlanTask;

        await viewModel.ConfirmDeleteVideoCommand.ExecuteAsync(null);

        viewModel.IsDeleteConfirmOpen.Should().BeFalse();
        viewModel.Videos.Should().BeEmpty();
        (await _repository.GetByIdAsync(video.Id)).Should().BeNull();
    }

    #endregion

    #region Combined Filter Tests

    [Fact]
    public async Task Filters_ShouldWorkTogether()
    {
        var channel = new Channel { Url = "https://example.com/c", Name = "Channel", CreatedAt = DateTime.UtcNow };
        await using (var context = _contextFactory.CreateDbContext())
        {
            context.Channels.Add(channel);
            await context.SaveChangesAsync();
        }

        async Task AddAsync(string title, bool favorite, bool inChannel, bool downloaded) => await _repository.AddAsync(new Video
        {
            Url = $"https://example.com/{title}",
            Title = title,
            IsFavorite = favorite,
            ChannelId = inChannel ? channel.Id : null,
            FilePath = downloaded ? $"/videos/{title}.mp4" : null,
            Status = downloaded ? DownloadStatus.Complete : DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });

        await AddAsync("apple one", favorite: true, inChannel: true, downloaded: true);
        await AddAsync("apple two", favorite: true, inChannel: false, downloaded: true);
        await AddAsync("apple three", favorite: false, inChannel: true, downloaded: true);
        await AddAsync("banana", favorite: true, inChannel: true, downloaded: false);

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        async Task<string[]> ShownAsync()
        {
            await viewModel.ApplyFilterCommand.ExecuteAsync(null);
            await TestWait.ForIdleAsync(viewModel);
            return viewModel.Videos.Select(v => v.Title).Order().ToArray();
        }

        viewModel.IsFavoritesFilter = true;
        viewModel.SearchQuery = "apple";
        (await ShownAsync()).Should().Equal("apple one", "apple two");

        viewModel.SelectedChannel = channel;
        (await ShownAsync()).Should().Equal("apple one");
        viewModel.TotalCount.Should().Be(1);

        viewModel.IsFavoritesFilter = false;
        viewModel.IsDownloadedFilter = true;
        (await ShownAsync()).Should().Equal("apple one", "apple three");

        viewModel.SearchQuery = string.Empty;
        viewModel.IsDownloadedFilter = false;
        viewModel.StatusFilter = DownloadStatus.Queued;
        (await ShownAsync()).Should().Equal("banana");

        // "View videos" of the channel that is chosen already shows all its videos
        viewModel.IsFavoritesFilter = true;
        viewModel.SearchQuery = "nothing has this name";
        await viewModel.SetChannelFilterAsync(channel.Id);
        await TestWait.ForIdleAsync(viewModel);
        viewModel.Videos.Select(v => v.Title).Order().Should().Equal("apple one", "apple three", "banana");
        viewModel.StatusFilter.Should().BeNull();
    }

    [Fact]
    public async Task PlaylistFilter_ShouldShowItsVideosInItsOrder()
    {
        var playlist = new Playlist { Url = "https://example.com/p", Name = "Playlist", CreatedAt = DateTime.UtcNow };
        var channel = new Channel { Url = "https://example.com/c", Name = "Channel", CreatedAt = DateTime.UtcNow };
        await using (var context = _contextFactory.CreateDbContext())
        {
            context.AddRange(playlist, channel);
            await context.SaveChangesAsync();

            foreach (var (title, position) in new[] { ("first", 1), ("third", 3), ("second", 2) })
            {
                var video = new Video { Url = $"https://example.com/{title}", Title = title, ChannelId = channel.Id, CreatedAt = DateTime.UtcNow };
                context.Videos.Add(video);
                await context.SaveChangesAsync();
                context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video, Position = position });
            }

            context.Videos.Add(new Video { Url = "https://example.com/other", Title = "other", CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);
        viewModel.SearchQuery = "other";
        viewModel.IsFavoritesFilter = true;
        await viewModel.SetPlaylistFilterAsync(playlist.Id);
        await TestWait.ForIdleAsync(viewModel);

        viewModel.Videos.Select(v => v.Title).Should().Equal("first", "second", "third");
        viewModel.TotalCount.Should().Be(3);
    }

    #endregion
}
