using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// Unit tests for LibraryViewModel batch operations
/// Tests selection mode, batch commands, and multi-video operations
/// </summary>
public class LibraryViewModelBatchTests : IDisposable, IAsyncLifetime
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly VideoRepository _videoRepository;
    private readonly TagRepository _tagRepository;
    private readonly CollectionRepository _collectionRepository;
    private readonly FolderRepository _folderRepository;
    private readonly BatchOperationService _batchOperationService;
    private readonly LibraryViewModel _viewModel;

    public LibraryViewModelBatchTests()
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

        _videoRepository = new VideoRepository(_contextFactory);
        _tagRepository = new TagRepository(_contextFactory);
        _collectionRepository = new CollectionRepository(_contextFactory);
        _folderRepository = new FolderRepository(_contextFactory);

        var logger = LoggerService.ForContext<LibraryViewModelBatchTests>();
        _batchOperationService = new BatchOperationService(
            _videoRepository,
            _tagRepository,
            _collectionRepository,
            _folderRepository,
            logger
        );

        _viewModel = new LibraryViewModel(_videoRepository, _contextFactory, _batchOperationService);
    }

    /// <summary>
    /// The view model loads in the background on the test's only connection: a test seeding it at the same time would
    /// use that connection from two threads, which SQLite does not allow.
    /// </summary>
    public Task InitializeAsync() => TestWait.ForIdleAsync(_viewModel);

    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    #region Selection Mode Tests

    [Fact]
    public void ToggleSelectionMode_ShouldToggleIsSelectionMode()
    {
        // Arrange
        var initialMode = _viewModel.IsSelectionMode;

        // Act
        _viewModel.ToggleSelectionModeCommand.Execute(null);

        // Assert
        _viewModel.IsSelectionMode.Should().Be(!initialMode);
    }

    [Fact]
    public void ToggleSelectionMode_ShouldClearSelection_WhenExitingSelectionMode()
    {
        // Arrange
        var video = CreateTestVideo("Test Video");
        _viewModel.SelectedVideos.Add(video);
        _viewModel.IsSelectionMode = true;

        // Act
        _viewModel.ToggleSelectionModeCommand.Execute(null);

        // Assert
        _viewModel.IsSelectionMode.Should().BeFalse();
        _viewModel.SelectedVideos.Should().BeEmpty();
    }

    [Fact]
    public void SelectAll_ShouldSelectAllVideos()
    {
        // Arrange
        _viewModel.Videos.Add(CreateTestVideo("Video 1"));
        _viewModel.Videos.Add(CreateTestVideo("Video 2"));
        _viewModel.Videos.Add(CreateTestVideo("Video 3"));

        // Act
        _viewModel.SelectAllCommand.Execute(null);

        // Assert
        _viewModel.SelectedVideos.Should().HaveCount(3);
        _viewModel.SelectedCount.Should().Be(3);
    }

    [Fact]
    public void SelectedIds_ShouldFollowTheSelection_AlsoWhenThePageWasReadAgain()
    {
        Video Seen(int id) => new() { Id = id, Url = $"https://example.com/{id}", Title = $"Video {id}" };
        _viewModel.Videos.Add(Seen(1));
        _viewModel.Videos.Add(Seen(2));
        var told = 0;
        _viewModel.PropertyChanged += (_, e) => told += e.PropertyName == nameof(LibraryViewModel.SelectedIds) ? 1 : 0;

        _viewModel.SelectAllCommand.Execute(null);
        _viewModel.SelectedIds.Should().BeEquivalentTo([1, 2]);
        told.Should().Be(1);

        _viewModel.ToggleVideoSelectionCommand.Execute(Seen(2));
        _viewModel.SelectedIds.Should().BeEquivalentTo([1]);
        _viewModel.SelectedVideos.Should().ContainSingle();

        _viewModel.ClearSelectionCommand.Execute(null);
        _viewModel.SelectedIds.Should().BeEmpty();
    }

    [Fact]
    public void ClearSelection_ShouldClearAllSelectedVideos()
    {
        // Arrange
        _viewModel.Videos.Add(CreateTestVideo("Video 1"));
        _viewModel.Videos.Add(CreateTestVideo("Video 2"));
        _viewModel.SelectAllCommand.Execute(null);

        // Act
        _viewModel.ClearSelectionCommand.Execute(null);

        // Assert
        _viewModel.SelectedVideos.Should().BeEmpty();
        _viewModel.SelectedCount.Should().Be(0);
    }

    [Fact]
    public void ToggleVideoSelection_ShouldAddVideo_WhenNotSelected()
    {
        // Arrange
        var video = CreateTestVideo("Test Video");

        // Act
        _viewModel.ToggleVideoSelectionCommand.Execute(video);

        // Assert
        _viewModel.SelectedVideos.Should().Contain(video);
        _viewModel.SelectedCount.Should().Be(1);
    }

    [Fact]
    public void ToggleVideoSelection_ShouldRemoveVideo_WhenAlreadySelected()
    {
        // Arrange
        var video = CreateTestVideo("Test Video");
        _viewModel.SelectedVideos.Add(video);

        // Act
        _viewModel.ToggleVideoSelectionCommand.Execute(video);

        // Assert
        _viewModel.SelectedVideos.Should().NotContain(video);
        _viewModel.SelectedCount.Should().Be(0);
    }

    [Fact]
    public void SelectedCount_ShouldUpdateAutomatically_WhenCollectionChanges()
    {
        // Arrange & Act
        _viewModel.SelectedVideos.Add(CreateTestVideo("Video 1"));
        _viewModel.SelectedVideos.Add(CreateTestVideo("Video 2"));

        // Assert
        _viewModel.SelectedCount.Should().Be(2);

        // Act - Remove one
        _viewModel.SelectedVideos.RemoveAt(0);

        // Assert
        _viewModel.SelectedCount.Should().Be(1);
    }

    #endregion

    #region Batch Delete Tests

    [Fact]
    public async Task DeleteSelected_ShouldDeleteAllSelectedVideos()
    {
        // Arrange
        var video1 = await _videoRepository.AddAsync(CreateTestVideo("Video 1"));
        var video2 = await _videoRepository.AddAsync(CreateTestVideo("Video 2"));
        var video3 = await _videoRepository.AddAsync(CreateTestVideo("Video 3"));

        _viewModel.Videos.Add(video1);
        _viewModel.Videos.Add(video2);
        _viewModel.Videos.Add(video3);

        _viewModel.SelectedVideos.Add(video1);
        _viewModel.SelectedVideos.Add(video2);

        var initialTotalCount = _viewModel.TotalCount;

        // Act: Remove… asks first, then removes on confirm
        await _viewModel.DeleteSelectedCommand.ExecuteAsync(null);
        await _viewModel.DeleteFilesPlanTask;
        _viewModel.IsDeleteConfirmOpen.Should().BeTrue();
        _viewModel.DeleteConfirmTitle.Should().Be("Remove 2 videos from the library?");
        _viewModel.Videos.Should().HaveCount(3, "nothing is removed before the answer");
        await _viewModel.ConfirmDeleteVideoCommand.ExecuteAsync(null);

        // Assert
        _viewModel.IsDeleteConfirmOpen.Should().BeFalse();
        _viewModel.Videos.Should().HaveCount(1);
        _viewModel.Videos.Should().NotContain(video1);
        _viewModel.Videos.Should().NotContain(video2);
        _viewModel.Videos.Should().Contain(video3);
        _viewModel.SelectedVideos.Should().BeEmpty();
    }

    [Fact]
    public async Task RemoveAndDeleteFiles_ShouldDeleteTheSelectedVideosFiles()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MakeItOfflineTests", $"vm-remove-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(folder);
        try
        {
            string Make(string name, int size)
            {
                var path = System.IO.Path.Combine(folder, name);
                System.IO.File.WriteAllBytes(path, new byte[size]);
                return path;
            }

            var first = CreateTestVideo("First");
            first.FilePath = Make("First.mp4", 2048);
            Make("First.info.json", 1024);
            var second = CreateTestVideo("Second");
            second.IsTemporary = true;
            second.FilePath = Make("Second.mp4", 1024);
            var kept = Make("Other.mp4", 10);
            first = await _videoRepository.AddAsync(first);
            second = await _videoRepository.AddAsync(second);
            _viewModel.Videos.Add(first);
            _viewModel.Videos.Add(second);
            _viewModel.SelectedVideos.Add(first);
            _viewModel.SelectedVideos.Add(second);
            var trash = new MakeItOffline.Tests.Services.FakeTrash();
            _viewModel.VideoRemover = new LibraryVideoRemover(
                _contextFactory, trash, LoggerService.ForContext<LibraryViewModelBatchTests>(), () => folder);

            await _viewModel.DeleteSelectedCommand.ExecuteAsync(null);
            await _viewModel.DeleteFilesPlanTask;

            _viewModel.DeleteConfirmSubject.Should().Be("First, Second");
            _viewModel.CanDeletePendingFiles.Should().BeTrue();
            _viewModel.DeleteFilesSummary.Should().StartWith("3 files on disk, 4.0 KB.");
            await _viewModel.ConfirmDeleteVideoAndFilesCommand.ExecuteAsync(null);

            _viewModel.Videos.Should().BeEmpty();
            (await _videoRepository.GetByIdAsync(first.Id)).Should().BeNull();
            trash.Trashed.Should().HaveCount(3);
            System.IO.File.Exists(kept).Should().BeTrue();
            _viewModel.ActionResult.Should().Contain("Removed 2 videos and 3 files")
                .And.EndWith(". Checks won’t download what you deleted again.");
            // A temporary video goes without a trace
            (await _videoRepository.GetDeletedKeysAsync()).Should().Equal(SubscriptionEntries.KeyOf(first.Url));
        }
        finally
        {
            System.IO.Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task RemoveQuestion_ForAVideoWithoutFiles_ShouldOnlyOfferRemovingFromTheLibrary()
    {
        var video = await _videoRepository.AddAsync(CreateTestVideo("No file"));
        _viewModel.Videos.Add(video);

        await _viewModel.RequestDeleteVideoCommand.ExecuteAsync(video);
        await _viewModel.DeleteFilesPlanTask;

        _viewModel.VideoPendingDelete.Should().Be(video);
        _viewModel.DeleteConfirmTitle.Should().Be("Remove from library?");
        _viewModel.DeleteFilesSummary.Should().Be("This video has no file on disk.");
        _viewModel.ConfirmDeleteVideoAndFilesCommand.CanExecute(null).Should().BeFalse();
        _viewModel.CancelDeleteVideoCommand.Execute(null);
        _viewModel.IsDeleteConfirmOpen.Should().BeFalse();
        (await _videoRepository.GetByIdAsync(video.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task DeleteKey_ShouldAskAboutTheTickedVideosInSelectMode_OrElseTheSelectedVideo()
    {
        var first = await _videoRepository.AddAsync(CreateTestVideo("First"));
        var second = await _videoRepository.AddAsync(CreateTestVideo("Second"));
        _viewModel.Videos.Add(first);
        _viewModel.Videos.Add(second);

        _viewModel.SelectedVideo = first;
        await _viewModel.RemoveWithDeleteKeyCommand.ExecuteAsync(null);
        await _viewModel.DeleteFilesPlanTask;
        _viewModel.VideoPendingDelete.Should().Be(first);
        _viewModel.CancelDeleteVideoCommand.Execute(null);

        _viewModel.IsSelectionMode = true;
        _viewModel.SelectedVideos.Add(first);
        _viewModel.SelectedVideos.Add(second);
        await _viewModel.RemoveWithDeleteKeyCommand.ExecuteAsync(null);
        await _viewModel.DeleteFilesPlanTask;
        _viewModel.VideosPendingDelete.Should().HaveCount(2);
        _viewModel.CancelDeleteVideoCommand.Execute(null);
    }

    [Fact]
    public void DeleteSelectedCommand_CanExecute_ShouldBeFalse_WhenNoSelection()
    {
        // Arrange
        _viewModel.SelectedVideos.Clear();

        // Act & Assert
        _viewModel.DeleteSelectedCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void DeleteSelectedCommand_CanExecute_ShouldBeTrue_WhenHasSelection()
    {
        // Arrange
        _viewModel.SelectedVideos.Add(CreateTestVideo("Video 1"));

        // Act & Assert
        _viewModel.DeleteSelectedCommand.CanExecute(null).Should().BeTrue();
    }

    #endregion

    #region Batch Re-Download Tests

    [Fact]
    public async Task ReDownloadSelected_WithoutAQueue_ShouldLeaveTheVideosAsTheyAre()
    {
        // Arrange
        var video1 = await _videoRepository.AddAsync(CreateTestVideo("Video 1", DownloadStatus.Complete));
        var video2 = await _videoRepository.AddAsync(CreateTestVideo("Video 2", DownloadStatus.Failed));

        _viewModel.SelectedVideos.Add(video1);
        _viewModel.SelectedVideos.Add(video2);

        // Act
        await _viewModel.ReDownloadSelectedCommand.ExecuteAsync(null);

        // Assert
        var updatedVideo1 = await _videoRepository.GetByIdAsync(video1.Id);
        var updatedVideo2 = await _videoRepository.GetByIdAsync(video2.Id);

        updatedVideo1!.Status.Should().Be(DownloadStatus.Complete);
        updatedVideo1.FilePath.Should().Be(video1.FilePath);
        updatedVideo2!.Status.Should().Be(DownloadStatus.Failed);
        _viewModel.SelectedVideos.Should().HaveCount(2, "nothing was queued");
    }

    #endregion

    #region Batch Collection Tests

    [Fact]
    public async Task AddToCollection_ShouldAddAllSelectedVideosToCollection()
    {
        // Arrange
        var collection = await _collectionRepository.CreateAsync("My Collection");

        var video1 = await _videoRepository.AddAsync(CreateTestVideo("Video 1"));
        var video2 = await _videoRepository.AddAsync(CreateTestVideo("Video 2"));

        _viewModel.SelectedVideos.Add(video1);
        _viewModel.SelectedVideos.Add(video2);

        // Act
        await _viewModel.AddToCollectionCommand.ExecuteAsync(collection.Id);

        // Assert
        var updatedCollection = await _collectionRepository.GetByIdAsync(collection.Id);
        updatedCollection!.Videos.Should().HaveCount(2);
        _viewModel.SelectedVideos.Should().BeEmpty();
    }

    #endregion

    #region Batch Tag Tests

    [Fact]
    public async Task AddTags_ShouldAddTagsToAllSelectedVideos()
    {
        // Arrange
        var tag1 = await _tagRepository.AddAsync(new Tag
        {
            Name = "Tutorial",
            CreatedAt = DateTime.UtcNow
        });

        var tag2 = await _tagRepository.AddAsync(new Tag
        {
            Name = "Music",
            CreatedAt = DateTime.UtcNow
        });

        var video1 = await _videoRepository.AddAsync(CreateTestVideo("Video 1"));
        var video2 = await _videoRepository.AddAsync(CreateTestVideo("Video 2"));

        _viewModel.SelectedVideos.Add(video1);
        _viewModel.SelectedVideos.Add(video2);

        // Act
        await _viewModel.AddTagsCommand.ExecuteAsync(new[] { tag1.Id, tag2.Id });

        // Assert
        var updatedVideo1 = await _videoRepository.GetByIdAsync(video1.Id);
        var updatedVideo2 = await _videoRepository.GetByIdAsync(video2.Id);

        updatedVideo1!.Tags.Should().HaveCount(2);
        updatedVideo2!.Tags.Should().HaveCount(2);
        _viewModel.SelectedVideos.Should().BeEmpty();
    }

    #endregion

    #region Batch Folder Tests

    [Fact]
    public async Task MoveToFolder_ShouldMoveAllSelectedVideosToFolder()
    {
        // Arrange
        var folder = new Folder
        {
            Name = "New Folder",
            CreatedAt = DateTime.UtcNow
        };
        _context.Folders.Add(folder);
        await _context.SaveChangesAsync();

        var video1 = await _videoRepository.AddAsync(CreateTestVideo("Video 1"));
        var video2 = await _videoRepository.AddAsync(CreateTestVideo("Video 2"));

        _viewModel.SelectedVideos.Add(video1);
        _viewModel.SelectedVideos.Add(video2);

        // Act
        await _viewModel.MoveToFolderCommand.ExecuteAsync(folder.Id);

        // Assert
        var updatedVideo1 = await _videoRepository.GetByIdAsync(video1.Id);
        var updatedVideo2 = await _videoRepository.GetByIdAsync(video2.Id);

        updatedVideo1!.FolderId.Should().Be(folder.Id);
        updatedVideo2!.FolderId.Should().Be(folder.Id);
        _viewModel.SelectedVideos.Should().BeEmpty();
    }

    #endregion

    #region Batch Operation Progress Tests

    [Fact]
    public async Task DeleteSelected_ShouldShowProgress_DuringOperation()
    {
        // Arrange
        var video1 = await _videoRepository.AddAsync(CreateTestVideo("Video 1"));
        var video2 = await _videoRepository.AddAsync(CreateTestVideo("Video 2"));

        _viewModel.SelectedVideos.Add(video1);
        _viewModel.SelectedVideos.Add(video2);

        // Act
        var task = _viewModel.DeleteSelectedCommand.ExecuteAsync(null);

        await TestWait.ForAsync(task);

        // After completion, progress should be reset
        _viewModel.IsPerformingBatchOperation.Should().BeFalse();
        _viewModel.BatchOperationStatus.Should().BeNull();
        _viewModel.BatchOperationProgress.Should().Be(0);
    }

    [Fact]
    public void BatchOperationCommands_CanExecute_ShouldBeFalse_WhenOperationInProgress()
    {
        // Arrange
        _viewModel.SelectedVideos.Add(CreateTestVideo("Video 1"));
        _viewModel.IsPerformingBatchOperation = true;

        // Act & Assert
        _viewModel.DeleteSelectedCommand.CanExecute(null).Should().BeFalse();
        _viewModel.ReDownloadSelectedCommand.CanExecute(null).Should().BeFalse();
        _viewModel.AddToCollectionCommand.CanExecute(1).Should().BeFalse();
    }

    #endregion

    #region Helper Methods

    private Video CreateTestVideo(string title, DownloadStatus status = DownloadStatus.Complete)
    {
        return new Video
        {
            Url = $"https://example.com/video/{Guid.NewGuid()}",
            Title = title,
            Description = $"Description for {title}",
            Status = status,
            CreatedAt = DateTime.UtcNow,
            DownloadedAt = status == DownloadStatus.Complete ? DateTime.UtcNow : null,
            FilePath = status == DownloadStatus.Complete ? $"/videos/{title}.mp4" : null
        };
    }

    #endregion
}
