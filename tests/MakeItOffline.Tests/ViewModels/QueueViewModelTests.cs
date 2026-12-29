using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;
using MatchType = MakeItOffline.Avalonia.Models.MatchType;

namespace MakeItOffline.Tests.ViewModels;

// SystemShell.LastOpened is shared: these classes take turns
[Collection("SystemShell")]
public class QueueViewModelTests
{
    private readonly Mock<IDownloadQueueManager> _mockQueueManager;
    private readonly Mock<ILoggerService> _mockLogger;
    private readonly Mock<IBatchImportService> _mockBatchImportService;
    private readonly ObservableCollection<DownloadItem> _items;
    private readonly QueueViewModel _viewModel;

    public QueueViewModelTests()
    {
        _items = new ObservableCollection<DownloadItem>();
        _mockQueueManager = new Mock<IDownloadQueueManager>();
        _mockQueueManager.SetupGet(q => q.QueueItems).Returns(_items);
        _mockQueueManager.SetupProperty(q => q.MaxConcurrentDownloads, 3);
        _mockQueueManager.Setup(q => q.GetStatisticsAsync()).ReturnsAsync(new DownloadQueueStatistics
        {
            TotalItems = 2,
            QueuedItems = 1,
            ActiveItems = 1,
            CompletedItems = 1,
            FailedItems = 1,
            PausedItems = 1,
            TotalSpeed = 1024
        });

        _mockLogger = new Mock<ILoggerService>();
        _mockBatchImportService = new Mock<IBatchImportService>();

        _viewModel = new QueueViewModel(
            _mockQueueManager.Object,
            _mockLogger.Object,
            _mockBatchImportService.Object).WithoutTimers();
    }

    [Fact]
    public async Task ClassicDownload_UsesOnlyQueueFileForPlaybackAndOpenFolder()
    {
        var file = System.IO.Path.GetTempFileName();
        var item = new DownloadItem { Url = "https://example.org/one", SkipLibrary = true, FilePath = file, Status = DownloadStatus.Complete };
        try
        {
            item.CanShowInLibrary.Should().BeFalse();
            var video = await _viewModel.GetDownloadedVideoAsync(item);
            video!.Id.Should().Be(0);
            video.FilePath.Should().Be(file);
        }
        finally
        {
            System.IO.File.Delete(file);
        }
        (await _viewModel.GetDownloadedVideoAsync(item)).Should().BeNull();
    }

    [Fact]
    [EnglishNumbers]
    public void TotalSpeed_ShouldBeTheSumOfTheSpeedsShownOnTheDownloads()
    {
        var first = new DownloadItem { Url = "a", Status = DownloadStatus.Downloading };
        var second = new DownloadItem { Url = "b", Status = DownloadStatus.Downloading };
        var loading = new DownloadItem { Url = "c", Status = DownloadStatus.Downloading };
        _items.Add(first);
        _items.Add(second);
        _items.Add(loading);

        first.DownloadSpeedBytesPerSecond = 3 * 1024 * 1024;
        second.DownloadSpeedBytesPerSecond = 1.5 * 1024 * 1024;

        _viewModel.FormattedTotalSpeed.Should().Be("4.5 MB/s", "a download still loading adds nothing, it does not lower an average");

        second.Status = DownloadStatus.Paused;
        _viewModel.FormattedTotalSpeed.Should().Be("3 MB/s");
    }

    [Fact]
    public void Constructor_ShouldBindQueueItemsAndMaxConcurrentDownloads()
    {
        _viewModel.QueueItems.Should().BeSameAs(_items);
        _viewModel.MaxConcurrentDownloads.Should().Be(3);
    }

    [Fact]
    public async Task StartQueueCommand_ShouldDelegateToQueueManager()
    {
        await _viewModel.StartQueueCommand.ExecuteAsync(null);
        _mockQueueManager.Verify(q => q.StartQueueAsync(), Times.Once);
    }

    [Fact]
    public async Task StopQueueCommand_ShouldDelegateToQueueManager()
    {
        await _viewModel.StopQueueCommand.ExecuteAsync(null);
        _mockQueueManager.Verify(q => q.StopQueueAsync(), Times.Once);
    }

    [Fact]
    public async Task PauseAllCommand_ShouldDelegateToQueueManager()
    {
        await _viewModel.PauseAllCommand.ExecuteAsync(null);
        _mockQueueManager.Verify(q => q.PauseAllAsync(), Times.Once);
    }

    [Fact]
    public async Task ResumeAllCommand_ShouldDelegateToQueueManager()
    {
        await _viewModel.ResumeAllCommand.ExecuteAsync(null);
        _mockQueueManager.Verify(q => q.ResumeAllAsync(), Times.Once);
    }

    [Fact]
    public async Task ClearCompletedCommand_ShouldDelegateToQueueManager()
    {
        await _viewModel.ClearCompletedCommand.ExecuteAsync(null);
        _mockQueueManager.Verify(q => q.ClearCompletedAsync(), Times.Once);
    }

    [Fact]
    public async Task ClearAllCommand_ShouldDelegateToQueueManager()
    {
        await _viewModel.ClearAllCommand.ExecuteAsync(null);
        _mockQueueManager.Verify(q => q.ClearAllAsync(), Times.Once);
    }

    [Fact]
    public async Task RetryAllFailedCommand_ShouldDelegateToQueueManager()
    {
        await _viewModel.RetryAllFailedCommand.ExecuteAsync(null);
        _mockQueueManager.Verify(q => q.RetryAllFailedAsync(), Times.Once);
    }

    [Fact]
    public async Task RemoveCommand_ShouldRemoveSpecificItemByQueueId()
    {
        var id = Guid.NewGuid();
        await _viewModel.RemoveCommand.ExecuteAsync(id);
        _mockQueueManager.Verify(q => q.RemoveFromQueueAsync(id), Times.Once);
    }

    [Fact]
    public async Task ItemControlCommands_ShouldDelegateWithQueueId()
    {
        var id = Guid.NewGuid();

        await _viewModel.PauseCommand.ExecuteAsync(id);
        await _viewModel.ResumeCommand.ExecuteAsync(id);
        await _viewModel.CancelCommand.ExecuteAsync(id);
        await _viewModel.RetryCommand.ExecuteAsync(id);
        await _viewModel.MoveUpCommand.ExecuteAsync(id);
        await _viewModel.MoveDownCommand.ExecuteAsync(id);

        _mockQueueManager.Verify(q => q.PauseDownloadAsync(id), Times.Once);
        _mockQueueManager.Verify(q => q.ResumeDownloadAsync(id), Times.Once);
        _mockQueueManager.Verify(q => q.CancelDownloadAsync(id), Times.Once);
        _mockQueueManager.Verify(q => q.RetryDownloadAsync(id), Times.Once);
        _mockQueueManager.Verify(q => q.MoveUpAsync(id), Times.Once);
        _mockQueueManager.Verify(q => q.MoveDownAsync(id), Times.Once);
    }

    [Fact]
    public async Task MoveToTopAndBottom_WithSelectedItem_ShouldDelegate()
    {
        var item = new DownloadItem { Url = "https://example.com/1" };
        _viewModel.SelectedItem = item;

        await _viewModel.MoveToTopCommand.ExecuteAsync(null);
        await _viewModel.MoveToBottomCommand.ExecuteAsync(null);

        _mockQueueManager.Verify(q => q.MoveToTopAsync(item.QueueId), Times.Once);
        _mockQueueManager.Verify(q => q.MoveToBottomAsync(item.QueueId), Times.Once);
    }

    [Fact]
    public async Task MoveToTopAndBottom_WithoutSelectedItem_ShouldNoOp()
    {
        _viewModel.SelectedItem = null;

        await _viewModel.MoveToTopCommand.ExecuteAsync(null);
        await _viewModel.MoveToBottomCommand.ExecuteAsync(null);

        _mockQueueManager.Verify(q => q.MoveToTopAsync(It.IsAny<Guid>()), Times.Never);
        _mockQueueManager.Verify(q => q.MoveToBottomAsync(It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public async Task PriorityCommands_WithSelectedItem_ShouldSetPriorities()
    {
        var item = new DownloadItem { Url = "https://example.com/1" };
        _viewModel.SelectedItem = item;

        await _viewModel.SetPriorityHighCommand.ExecuteAsync(null);
        await _viewModel.SetPriorityNormalCommand.ExecuteAsync(null);
        await _viewModel.SetPriorityLowCommand.ExecuteAsync(null);

        _mockQueueManager.Verify(q => q.SetPriorityAsync(item.QueueId, DownloadPriority.High), Times.Once);
        _mockQueueManager.Verify(q => q.SetPriorityAsync(item.QueueId, DownloadPriority.Normal), Times.Once);
        _mockQueueManager.Verify(q => q.SetPriorityAsync(item.QueueId, DownloadPriority.Low), Times.Once);
    }

    [Fact]
    public async Task AddUrlFlow_ShowAddAndClose_ShouldAddUrlAndCloseDialog()
    {
        _viewModel.ShowAddUrlDialogCommand.Execute(null);
        _viewModel.IsAddUrlDialogOpen.Should().BeTrue();

        _viewModel.NewUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
        await _viewModel.AddUrlCommand.ExecuteAsync(null);

        _mockQueueManager.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ", DownloadPriority.Normal), Times.Once);
        _viewModel.IsAddUrlDialogOpen.Should().BeFalse();
        _viewModel.NewUrl.Should().BeEmpty();
    }

    private static QueueViewModel CreateWithProfiles(
        Mock<IDownloadQueueManager> queueManager,
        IPlaylistInfoService? playlists = null)
    {
        var repository = new Mock<MakeItOffline.Avalonia.Data.Repositories.IProfileRepository>();
        repository.Setup(r => r.GetAllAsync()).ReturnsAsync(new[]
        {
            new MakeItOffline.Avalonia.Models.Data.DownloadProfile { Id = 5, Name = "Audio Only (MP3)", AudioOnly = true, IsBuiltIn = true },
            new MakeItOffline.Avalonia.Models.Data.DownloadProfile { Id = 6, Name = "720p", VideoQuality = "720", IsBuiltIn = true }
        });
        return new QueueViewModel(queueManager.Object, new Mock<ILoggerService>().Object, new Mock<IBatchImportService>().Object,
            playlists, profilesService: new ProfilesService(repository.Object)).WithoutTimers();
    }

    [Fact]
    public async Task AddUrl_WithAProfile_ShouldQueueWithThatProfile()
    {
        var viewModel = CreateWithProfiles(_mockQueueManager);
        viewModel.ShowAddUrlDialogCommand.Execute(null);
        await viewModel.ProfileChoicesLoaded;

        viewModel.AvailableProfiles.Select(p => p.Name).Should().Equal(ProfileChoice.UseSettings.Name, "Audio Only (MP3)", "720p");
        viewModel.SelectedProfile.Should().Be(ProfileChoice.UseSettings);

        viewModel.SelectedProfile = viewModel.AvailableProfiles.Single(p => p.Name == "Audio Only (MP3)");
        viewModel.NewUrl = "https://www.youtube.com/watch?v=mp3video01";
        await viewModel.AddUrlCommand.ExecuteAsync(null);

        _mockQueueManager.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=mp3video01", DownloadPriority.Normal, null, 5), Times.Once);

        // Opened again, the dialog starts from settings
        viewModel.ShowAddUrlDialogCommand.Execute(null);
        await viewModel.ProfileChoicesLoaded;
        viewModel.SelectedProfile.Should().Be(ProfileChoice.UseSettings);
    }

    [Fact]
    public async Task DownloadPlaylist_WithAProfile_ShouldQueueEveryVideoWithThatProfile()
    {
        var playlists = new Mock<IPlaylistInfoService>();
        playlists.Setup(p => p.GetPlaylistVideosAsync(It.IsAny<string>(), It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync(new List<PlaylistVideoEntry>
        {
            new() { Url = "https://www.youtube.com/watch?v=list0000001", Title = "One" },
            new() { Url = "https://www.youtube.com/watch?v=list0000002", Title = "Two" }
        });
        var viewModel = CreateWithProfiles(_mockQueueManager, playlists.Object);
        viewModel.ShowAddUrlDialogCommand.Execute(null);
        await viewModel.ProfileChoicesLoaded;
        viewModel.SelectedProfile = viewModel.AvailableProfiles.Single(p => p.Name == "720p");
        viewModel.NewUrl = "https://www.youtube.com/playlist?list=profiles";

        await viewModel.DownloadPlaylistCommand.ExecuteAsync(null);

        _mockQueueManager.Verify(q => q.AddToQueueAsync(It.Is<string>(u => u.Contains("list000000")), DownloadPriority.Normal, null, 6), Times.Exactly(2));
    }

    /// <summary>Add URL with a playlist of ten videos, a list yt-dlp returns as the profile's options ask for it.</summary>
    private async Task<(QueueViewModel ViewModel, MakeItOffline.Tests.Helpers.FakeYtDlpRunner Runner, List<string> Queued)> PlaylistWithProfileAsync(
        MakeItOffline.Avalonia.Models.Data.DownloadProfile profile, int listed, params string[] downloaded)
    {
        var runner = new MakeItOffline.Tests.Helpers.FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new YoutubeDLSharp.RunResult<YoutubeDLSharp.Metadata.VideoData>(true, [],
                new YoutubeDLSharp.Metadata.VideoData
                {
                    Title = "Talks",
                    Entries = Enumerable.Range(1, listed).Select(i => new YoutubeDLSharp.Metadata.VideoData { ID = $"list{i:0000000}", Title = $"Talk {i}" }).ToArray()
                }))
        };
        var repository = new Mock<MakeItOffline.Avalonia.Data.Repositories.IProfileRepository>();
        repository.Setup(r => r.GetAllAsync()).ReturnsAsync([profile]);
        repository.Setup(r => r.GetByIdAsync(profile.Id)).ReturnsAsync(profile);
        var library = new Mock<MakeItOffline.Avalonia.Data.Repositories.IVideoRepository>();
        library.Setup(l => l.IsDownloadedByVideoIdAsync(It.IsIn(downloaded))).ReturnsAsync(true);
        var queued = new List<string>();
        _mockQueueManager.Setup(q => q.AddToQueueAsync(It.IsAny<string>(), DownloadPriority.Normal, null, profile.Id))
            .Callback((string url, DownloadPriority _, string? _, int? _) => queued.Add(url[^2..].TrimStart('0')));
        var viewModel = new QueueViewModel(_mockQueueManager.Object, new Mock<ILoggerService>().Object, new Mock<IBatchImportService>().Object,
            new PlaylistInfoService(runner, new Mock<ILoggerService>().Object, null), profilesService: new ProfilesService(repository.Object)).WithoutTimers();
        viewModel.Videos = library.Object;
        viewModel.ShowAddUrlDialogCommand.Execute(null);
        await viewModel.ProfileChoicesLoaded;
        viewModel.SelectedProfile = viewModel.AvailableProfiles.Single(p => p.Id == profile.Id);
        viewModel.NewUrl = "https://www.youtube.com/playlist?list=PLprofile";
        await viewModel.AddUrlCommand.ExecuteAsync(null);
        await viewModel.PlaylistNoteShown;
        return (viewModel, runner, queued);
    }

    [Fact]
    public async Task DownloadPlaylist_ShouldAskForTheProfilesRangeAndOrder()
    {
        var (viewModel, runner, queued) = await PlaylistWithProfileAsync(new()
        {
            Id = 9,
            Name = "Some",
            PlaylistStart = 2,
            PlaylistEnd = 4,
            PlaylistOrder = PlaylistOrder.Reverse
        }, listed: 5);
        viewModel.PlaylistNote.Should().Be("Only what the profile Some takes is added: items 2 to 4, Reversed (oldest first)");

        await viewModel.DownloadPlaylistCommand.ExecuteAsync(null);

        var options = runner.FetchCalls[^1].Options!.ToString();
        options.Should().Contain("--playlist-start 2").And.Contain("--playlist-end 4").And.Contain("--playlist-reverse").And.Contain("--flat-playlist");
        queued.Should().Equal(["1", "2", "3"], "three items were asked for, whatever comes back");
        viewModel.IsAddUrlDialogOpen.Should().BeFalse();
    }

    [Fact]
    public async Task DownloadPlaylist_ShouldAskForTheProfilesItemList()
    {
        var (viewModel, runner, queued) = await PlaylistWithProfileAsync(new() { Id = 9, Name = "Some", PlaylistItems = "1,3,5-7" }, listed: 5);

        await viewModel.DownloadPlaylistCommand.ExecuteAsync(null);

        runner.FetchCalls[^1].Options!.ToString().Should().Contain("--playlist-items").And.Contain("1,3,5-7");
        queued.Should().HaveCount(5);
    }

    [Fact]
    public async Task DownloadPlaylist_ShouldTakeAtMostTheProfilesNumberOfNewVideos()
    {
        var (viewModel, _, queued) = await PlaylistWithProfileAsync(new() { Id = 9, Name = "Some", MaxNewDownloads = 2 }, listed: 5, "list0000001", "list0000003");
        viewModel.PlaylistNote.Should().Be("Only what the profile Some takes is added: at most 2 videos not downloaded yet");

        await viewModel.DownloadPlaylistCommand.ExecuteAsync(null);

        queued.Should().Equal("2", "4");
    }

    [Fact]
    public async Task DownloadPlaylist_WhenTheProfileLeavesNothing_ShouldSaySo()
    {
        var (viewModel, _, queued) = await PlaylistWithProfileAsync(new() { Id = 9, Name = "Some", MaxNewDownloads = 2 }, listed: 1, "list0000001");

        await viewModel.DownloadPlaylistCommand.ExecuteAsync(null);

        queued.Should().BeEmpty();
        viewModel.IsAddUrlDialogOpen.Should().BeTrue();
        viewModel.PlaylistNote.Should().StartWith("Nothing to add");

        viewModel.SelectedProfile = ProfileChoice.UseSettings;
        await viewModel.PlaylistNoteShown;
        viewModel.PlaylistNote.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DownloadPlaylist_WhenItCannotBeRead_ShouldSaySo(bool withRange, bool throws)
    {
        var (viewModel, runner, queued) = await PlaylistWithProfileAsync(new() { Id = 9, Name = "Some", PlaylistItems = withRange ? "1-3" : null }, listed: 2);
        runner.FetchHandler = (_, _, _) => throws
            ? throw new System.IO.IOException("no yt-dlp")
            : Task.FromResult(new YoutubeDLSharp.RunResult<YoutubeDLSharp.Metadata.VideoData>(false, ["ERROR: no connection"], null!));

        await viewModel.DownloadPlaylistCommand.ExecuteAsync(null);

        queued.Should().BeEmpty();
        viewModel.IsAddUrlDialogOpen.Should().BeTrue();
        viewModel.PlaylistNote.Should().StartWith("The playlist could not be read");
    }

    [Fact]
    public async Task AddUrlCommand_WhenEmpty_ShouldNotCallQueueManager()
    {
        _viewModel.NewUrl = "   ";
        await _viewModel.AddUrlCommand.ExecuteAsync(null);
        _mockQueueManager.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>()), Times.Never);
    }

    [Fact]
    public async Task AddMultipleUrlsFlow_ShouldParseLinesAndCallBatchAdd()
    {
        _viewModel.ShowAddMultipleDialogCommand.Execute(null);
        _viewModel.IsAddMultipleDialogOpen.Should().BeTrue();

        _viewModel.MultipleUrls = "https://example.com/a\n\nhttps://example.com/b\r\n  https://example.com/c  ";
        await _viewModel.AddMultipleCommand.ExecuteAsync(null);

        _mockQueueManager.Verify(q => q.AddBatchToQueueAsync(
            It.Is<IEnumerable<string>>(urls => new List<string>(urls).Count == 3),
            DownloadPriority.Normal), Times.Once);
        _viewModel.IsAddMultipleDialogOpen.Should().BeFalse();
    }

    [Fact]
    public async Task ClearAllCommand_WhenQueueManagerThrows_ShouldLogErrorAndNotThrow()
    {
        _mockQueueManager.Setup(q => q.ClearAllAsync()).ThrowsAsync(new InvalidOperationException("boom"));

        var act = async () => await _viewModel.ClearAllCommand.ExecuteAsync(null);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public void ShowClearAllConfirmDialogCommand_WhenQueueEmpty_ShouldStayClosed()
    {
        _items.Clear();

        _viewModel.ShowClearAllConfirmDialogCommand.Execute(null);

        _viewModel.IsClearAllConfirmDialogOpen.Should().BeFalse();
    }

    [Fact]
    public async Task ClearAllConfirmFlow_ShowCancelAndConfirm_ShouldToggleDialogAndClear()
    {
        _items.Add(new DownloadItem { Url = "https://example.com/1" });

        _viewModel.ShowClearAllConfirmDialogCommand.Execute(null);
        _viewModel.IsClearAllConfirmDialogOpen.Should().BeTrue();

        _viewModel.CloseClearAllConfirmDialogCommand.Execute(null);
        _viewModel.IsClearAllConfirmDialogOpen.Should().BeFalse();

        _viewModel.ShowClearAllConfirmDialogCommand.Execute(null);
        _viewModel.IsClearAllConfirmDialogOpen.Should().BeTrue();

        await _viewModel.ClearAllCommand.ExecuteAsync(null);
        _viewModel.IsClearAllConfirmDialogOpen.Should().BeFalse();
        _mockQueueManager.Verify(q => q.ClearAllAsync(), Times.Once);
    }

    [Fact]
    public void SelectedTabIndex_ShouldScopeDownloadsTabVisibility()
    {
        _viewModel.SelectedTabIndex = 0;
        _viewModel.IsDownloadsTabSelected.Should().BeTrue();

        _viewModel.SelectedTabIndex = 1;
        _viewModel.IsDownloadsTabSelected.Should().BeFalse();

        _viewModel.SelectedTabIndex = 2;
        _viewModel.IsDownloadsTabSelected.Should().BeFalse();
    }

    [Fact]
    public void WrapTerminalOutput_ShouldDefaultToWrap() => _viewModel.WrapTerminalOutput.Should().BeTrue();

    [Fact]
    public void QueueActionAvailability_ShouldTrackQueueItemStatusesImmediately()
    {
        var emptyMock = new Mock<IDownloadQueueManager>();
        var items = new ObservableCollection<DownloadItem>();
        emptyMock.SetupGet(q => q.QueueItems).Returns(items);
        emptyMock.SetupProperty(q => q.MaxConcurrentDownloads, 3);
        emptyMock.Setup(q => q.GetStatisticsAsync()).ReturnsAsync(new DownloadQueueStatistics());

        var vm = new QueueViewModel(emptyMock.Object, _mockLogger.Object, _mockBatchImportService.Object).WithoutTimers();

        vm.HasQueueItems.Should().BeFalse();
        vm.HasActiveDownloads.Should().BeFalse();
        vm.HasPausedDownloads.Should().BeFalse();
        vm.HasCompletedDownloads.Should().BeFalse();
        vm.HasFailedDownloads.Should().BeFalse();

        var item = new DownloadItem { Url = "https://example.com/1", Status = DownloadStatus.Downloading };
        items.Add(item);
        vm.HasQueueItems.Should().BeTrue();
        vm.HasActiveDownloads.Should().BeTrue();

        item.Status = DownloadStatus.Paused;
        vm.HasActiveDownloads.Should().BeFalse();
        vm.HasPausedDownloads.Should().BeTrue();

        item.Status = DownloadStatus.Failed;
        vm.HasPausedDownloads.Should().BeFalse();
        vm.HasFailedDownloads.Should().BeTrue();

        item.Status = DownloadStatus.Complete;
        vm.HasFailedDownloads.Should().BeFalse();
        vm.HasCompletedDownloads.Should().BeTrue();

        items.Clear();
        vm.HasQueueItems.Should().BeFalse();
        vm.HasCompletedDownloads.Should().BeFalse();
    }

    [Fact]
    public async Task AddUrl_OfALivestreamTheLibraryKnows_ShouldAskAboutTheLivestream_NotWarnOfADuplicate()
    {
        const string url = "https://www.youtube.com/watch?v=livenow0001";
        var vm = WithDuplicates(new DuplicateCheckResult
        {
            CheckedUrl = url,
            Matches = [new DuplicateMatch { VideoTitle = "Live now", VideoUrl = url, MatchType = MatchType.UrlExact, Confidence = 100 }]
        });
        var videos = new Mock<MakeItOffline.Avalonia.Data.Repositories.IVideoRepository>();
        videos.Setup(v => v.GetByUrlAsync(url)).ReturnsAsync(new MakeItOffline.Avalonia.Models.Data.Video
        {
            Url = url,
            Title = "Live now",
            LiveStatus = MakeItOffline.Avalonia.Models.Data.VideoLiveStatus.Live
        });
        vm.Videos = videos.Object;
        vm.NewUrl = url;

        await vm.AddUrlCommand.ExecuteAsync(null);

        vm.IsLivestreamWarningVisible.Should().BeTrue("a waiting stream asks whether to record it");
        vm.HasDuplicateWarning.Should().BeFalse();
        _mockQueueManager.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>()), Times.Never);
    }

    private QueueViewModel WithDuplicates(DuplicateCheckResult result)
    {
        var duplicates = new Mock<IDuplicateDetectionService>();
        duplicates.Setup(d => d.CheckForDuplicatesAsync(It.IsAny<string>(), It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync(result);
        return new QueueViewModel(_mockQueueManager.Object, _mockLogger.Object, _mockBatchImportService.Object, duplicateDetectionService: duplicates.Object).WithoutTimers();
    }

    private static DuplicateCheckResult Duplicate(string folderFile) => new()
    {
        CheckedUrl = "https://youtu.be/known000001",
        Matches = [new DuplicateMatch { VideoTitle = "Known", VideoUrl = "u", MatchType = MatchType.VideoId, Confidence = 95, FilePath = folderFile }]
    };

    [Fact]
    public async Task AddUrl_ADuplicate_ShouldWarnAndQueueNothing()
    {
        var viewModel = WithDuplicates(Duplicate(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Known.mp4")));
        viewModel.ShowAddUrlDialogCommand.Execute(null);
        viewModel.NewUrl = "https://youtu.be/known000001";

        await viewModel.AddUrlCommand.ExecuteAsync(null);

        viewModel.HasDuplicateWarning.Should().BeTrue();
        viewModel.ShowAddButton.Should().BeFalse();
        viewModel.DuplicateWarningMessage.Should().Contain("'Known' is already in your library");
        _mockQueueManager.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>()), Times.Never);
        _mockQueueManager.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>()), Times.Never);
        _mockQueueManager.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>()), Times.Never);
    }

    [Fact]
    public async Task LibraryFormats_DuplicateConfirmationKeepsOnlyTheCurrentDownloadsChoices()
    {
        var vm = WithDuplicates(Duplicate("C:/x/Known.mp4"));
        var choices = new DownloadChoices(FormatSelector: "137+bestaudio/137", SubtitleLanguages: "fr", AutoSubtitles: true);
        const string url = "https://youtu.be/known000001";
        (await vm.WarnIfDuplicateAsync(url, VpnRoutes.Direct, null, choices, "chosen")).Should().BeTrue();
        await vm.DownloadAnywayCommand.ExecuteAsync(null);
        _mockQueueManager.Verify(q => q.AddToQueueAsync(url, DownloadPriority.Normal, VpnRoutes.Direct, null,
            null, false, "chosen", choices), Times.Once);

        await vm.WarnIfDuplicateAsync(url, VpnRoutes.Direct, null, choices, "chosen");
        vm.NewUrl = "https://youtu.be/other000001";
        vm.HasDuplicateWarning.Should().BeFalse();
        await vm.AddUrlCommand.ExecuteAsync(null);
        await vm.DownloadAnywayCommand.ExecuteAsync(null);
        _mockQueueManager.Verify(q => q.AddToQueueAsync("https://youtu.be/other000001", DownloadPriority.Normal, VpnRoutes.Direct), Times.Once);
    }

    [Fact]
    public async Task DownloadAnyway_WhenItIsWaitingInTheQueue_ShouldSaySoAndStayOpen()
    {
        const string url = "https://youtu.be/known000001";
        _mockQueueManager.Setup(q => q.QueueItems).Returns([new DownloadItem { Url = url, Status = DownloadStatus.Paused }]);
        var viewModel = WithDuplicates(Duplicate("C:/x/Known.mp4"));
        viewModel.ShowAddUrlDialogCommand.Execute(null);
        viewModel.NewUrl = url;
        await viewModel.AddUrlCommand.ExecuteAsync(null);

        await viewModel.DownloadAnywayCommand.ExecuteAsync(null);

        viewModel.IsAddUrlDialogOpen.Should().BeTrue();
        viewModel.DuplicateWarningMessage.Should().Be("This video is already in the queue. Resume or retry it there.");
        _mockQueueManager.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>()), Times.Never);
    }

    [Fact]
    public async Task DownloadAnyway_ShouldQueueIt()
    {
        var viewModel = WithDuplicates(Duplicate("C:/x/Known.mp4"));
        viewModel.ShowAddUrlDialogCommand.Execute(null);
        viewModel.NewUrl = "https://youtu.be/known000001";
        await viewModel.AddUrlCommand.ExecuteAsync(null);

        await viewModel.DownloadAnywayCommand.ExecuteAsync(null);

        _mockQueueManager.Invocations.Should().Contain(i => i.Method.Name == "AddToQueueAsync" && (string)i.Arguments[0] == "https://youtu.be/known000001");
        viewModel.HasDuplicateWarning.Should().BeFalse();
        viewModel.IsAddUrlDialogOpen.Should().BeFalse();
    }

    [Fact]
    public async Task Skip_ShouldClearTheWarningAndCloseTheDialog()
    {
        var viewModel = WithDuplicates(Duplicate("C:/x/Known.mp4"));
        viewModel.ShowAddUrlDialogCommand.Execute(null);
        viewModel.NewUrl = "https://youtu.be/known000001";
        await viewModel.AddUrlCommand.ExecuteAsync(null);

        viewModel.SkipDuplicateCommand.Execute(null);

        viewModel.HasDuplicateWarning.Should().BeFalse();
        viewModel.IsAddUrlDialogOpen.Should().BeFalse();
        _mockQueueManager.Invocations.Should().NotContain(i => i.Method.Name == "AddToQueueAsync");
    }

    [Fact]
    public async Task OpenFolder_ShouldOpenTheFolderOfTheMatch()
    {
        var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Known.mp4");
        var viewModel = WithDuplicates(Duplicate(file));
        viewModel.ShowAddUrlDialogCommand.Execute(null);
        viewModel.NewUrl = "https://youtu.be/known000001";
        await viewModel.AddUrlCommand.ExecuteAsync(null);
        var suppressed = SystemShell.IsSuppressed;
        SystemShell.IsSuppressed = true;
        try
        {
            viewModel.OpenDuplicateFolderCommand.Execute(null);

            SystemShell.LastOpened.Should().Be(System.IO.Path.GetDirectoryName(file));
        }
        finally
        {
            SystemShell.IsSuppressed = suppressed;
        }
    }

    [Fact]
    public async Task ChangingTheUrl_ShouldClearTheWarning()
    {
        var viewModel = WithDuplicates(Duplicate("C:/x/Known.mp4"));
        viewModel.ShowAddUrlDialogCommand.Execute(null);
        viewModel.NewUrl = "https://youtu.be/known000001";
        await viewModel.AddUrlCommand.ExecuteAsync(null);

        viewModel.NewUrl = "https://youtu.be/other000001";

        viewModel.HasDuplicateWarning.Should().BeFalse();
    }

    [Fact]
    public async Task AddDownload_OnAPlaylistPage_ShouldShowThePlaylist_ButTakeAVideoOfOneAsAVideo()
    {
        var playlists = new Mock<IPlaylistInfoService>();
        playlists.Setup(p => p.GetPlaylistInfoAsync(It.IsAny<string>(), It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync(new PlaylistInfo { Title = "Talks", VideoCount = 12 });
        var viewModel = CreateWithProfiles(_mockQueueManager, playlists.Object);

        (await viewModel.AskAboutPlaylistOrLivestreamAsync("https://www.youtube.com/watch?v=abcdefghijk&list=PL1", null, null)).Should().BeFalse();
        viewModel.IsAddUrlDialogOpen.Should().BeFalse();

        (await viewModel.AskAboutPlaylistOrLivestreamAsync("https://www.youtube.com/playlist?list=PL1", null, 6)).Should().BeTrue();
        viewModel.IsAddUrlDialogOpen.Should().BeTrue();
        viewModel.IsPlaylistMode.Should().BeTrue();
        viewModel.PlaylistTitle.Should().Be("Talks");
        viewModel.SelectedProfile!.Id.Should().Be(6);
    }

    [Fact]
    public async Task AddUrl_OnAChannelsPage_ShouldAskToSubscribe_AndQueueNothing()
    {
        var viewModel = CreateWithProfiles(_mockQueueManager);
        string? asked = null;
        viewModel.SubscribeRequested += (url, _, _) =>
        {
            asked = url;
            return Task.CompletedTask;
        };
        viewModel.ShowAddUrlDialogCommand.Execute(null);
        viewModel.NewUrl = "https://www.youtube.com/@someone";

        await viewModel.AddUrlCommand.ExecuteAsync(null);

        asked.Should().Be("https://www.youtube.com/@someone");
        viewModel.IsAddUrlDialogOpen.Should().BeFalse();
        _mockQueueManager.Invocations.Should().NotContain(i => i.Method.Name.StartsWith("AddToQueue"));
    }

    [Fact]
    public async Task AddDownload_OnALivestream_ShouldOfferToRecordIt()
    {
        var videos = new Mock<MakeItOffline.Avalonia.Data.Repositories.IVideoRepository>();
        videos.Setup(v => v.GetByUrlAsync("https://youtu.be/live")).ReturnsAsync(new MakeItOffline.Avalonia.Models.Data.Video
        {
            Url = "https://youtu.be/live",
            Title = "Live",
            LiveStatus = MakeItOffline.Avalonia.Models.Data.VideoLiveStatus.Live
        });
        var viewModel = CreateWithProfiles(_mockQueueManager);
        viewModel.Videos = videos.Object;

        (await viewModel.AskAboutPlaylistOrLivestreamAsync("https://youtu.be/live", null, null)).Should().BeTrue();

        viewModel.IsAddUrlDialogOpen.Should().BeTrue();
        viewModel.IsLivestreamWarningVisible.Should().BeTrue();
    }
}
