using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;
using QueueDownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;
using Folder = MakeItOffline.Avalonia.Models.Data.Folder;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>Add multiple URLs like Tartube's Classic Mode: outside the library, into a folder, with kept URLs.</summary>
[Collection(TerminalServiceCollection.Name)]
public sealed class QueueAddMultipleTests
{
    private const string One = "https://example.com/1", Two = "https://example.com/2";
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly AppSettings _settings = new() { DownloadFolder = Path.GetTempPath() };
    private readonly Mock<IDuplicateDetectionService> _duplicates = new();
    private readonly Mock<IBatchImportService> _files = new();
    private readonly QueueViewModel _viewModel;
    private int _saves;

    public QueueAddMultipleTests()
    {
        _queue.SetupGet(q => q.QueueItems).Returns(new ObservableCollection<DownloadItem>());
        _queue.SetupProperty(q => q.MaxConcurrentDownloads, 3);
        _queue.Setup(q => q.GetStatisticsAsync()).ReturnsAsync(new DownloadQueueStatistics());
        _duplicates.Setup(d => d.CheckForDuplicatesAsync(It.IsAny<string>(), It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync((string url, System.Threading.CancellationToken _) => new DuplicateCheckResult { CheckedUrl = url });
        _duplicates.Setup(d => d.FindPresentAsync(It.IsAny<IReadOnlyCollection<string>>())).ReturnsAsync([]);
        _viewModel = Create();
    }

    private QueueViewModel Create()
    {
        var viewModel = new QueueViewModel(_queue.Object, new Mock<ILoggerService>().Object, _files.Object,
            duplicateDetectionService: _duplicates.Object, settings: _settings).WithoutTimers();
        viewModel.PendingSaveDelay = TimeSpan.Zero;
        viewModel.ReadLibraryFolders = () => Task.FromResult<IReadOnlyCollection<Folder>>(
            [new Folder { Id = 1, Name = "Music" }, new Folder { Id = 2, Name = "Jazz", ParentFolderId = 1 }]);
        viewModel.SaveSettings = _ =>
        {
            _saves++;
            return Task.CompletedTask;
        };
        return viewModel;
    }

    private void VerifyOutside(string url, string? folder, Times times) => _queue.Verify(q =>
        q.AddToQueueAsync(url, QueueDownloadPriority.Normal, It.IsAny<string?>(), null, null, true, folder), times);

    private void VerifyInFolder(string url, DownloadChoices choices, Times times) => _queue.Verify(q =>
        q.AddToQueueAsync(url, QueueDownloadPriority.Normal, It.IsAny<string?>(), null, null, false, null, choices), times);

    [Theory]
    [InlineData(true, 2)]
    [InlineData(true, null)]
    [InlineData(false, 2)]
    public async Task ALibraryFolder_OrOnlyAdding_ShouldQueueEachUrlWithThem(bool addOnly, int? folder)
    {
        _viewModel.OpenAddMultiple([One, Two], skipLibrary: false);
        _viewModel.MultipleAddOnly.Should().BeFalse();
        _viewModel.MultipleFolder!.Id.Should().BeNull();
        _viewModel.MultipleFolderChoices.Select(c => c.Path).Should().Equal(Loc.T("Subscriptions.NoLibraryFolder"), "Music", "Music / Jazz");
        _viewModel.MultipleAddOnly = addOnly;
        _viewModel.MultipleFolder = _viewModel.MultipleFolderChoices.Single(c => c.Id == folder);

        await _viewModel.AddMultipleCommand.ExecuteAsync(null);

        var choices = new DownloadChoices(CheckOnly: addOnly) { LibraryFolderId = folder };
        VerifyInFolder(One, choices, Times.Once());
        VerifyInFolder(Two, choices, Times.Once());
        _viewModel.IsAddMultipleDialogOpen.Should().BeFalse();
        _viewModel.OpenAddMultiple([One], skipLibrary: false);
        _viewModel.MultipleAddOnly.Should().BeFalse();
        _viewModel.MultipleFolder!.Id.Should().BeNull("each list chooses its own folder");
    }

    [Fact]
    public async Task OnlyAdding_ShouldLeaveOutWhatIsAlreadyThere_AndSayHowMany()
    {
        _duplicates.Setup(d => d.FindPresentAsync(It.IsAny<IReadOnlyCollection<string>>())).ReturnsAsync([One]);
        _viewModel.OpenAddMultiple([One, Two], skipLibrary: false);
        _viewModel.MultipleAddOnly = true;

        await _viewModel.AddMultipleCommand.ExecuteAsync(null);

        var choices = new DownloadChoices(CheckOnly: true);
        VerifyInFolder(One, choices, Times.Never());
        VerifyInFolder(Two, choices, Times.Once());
        _viewModel.IsAddMultipleDialogOpen.Should().BeTrue();
        _viewModel.MultipleUrls.Should().Be(One);
        _viewModel.AddMultipleError.Should().Be(Loc.F("Queue.AlreadyThereStay", 1));
    }

    [Fact]
    public async Task OnlyAdding_ShouldLookTheWholeListUpAtOnce()
    {
        var videos = new Mock<IVideoRepository>();
        videos.Setup(v => v.GetUrlsAsync()).ReturnsAsync(["https://youtu.be/aaaaaaaaaaa", One, "https://example.com/Case"]);
        var viewModel = new QueueViewModel(_queue.Object, new Mock<ILoggerService>().Object, _files.Object,
            duplicateDetectionService: new DuplicateDetectionService(videos.Object, Mock.Of<IHashService>(), Mock.Of<ILoggerService>(), _queue.Object),
            settings: _settings).WithoutTimers();
        viewModel.ReadLibraryFolders = () => Task.FromResult<IReadOnlyCollection<Folder>>([]);
        const string SameVideo = "https://www.youtube.com/watch?v=aaaaaaaaaaa", OtherCase = "https://example.com/case";
        viewModel.OpenAddMultiple([SameVideo, One, Two, OtherCase, .. Enumerable.Range(10, 40).Select(i => $"https://example.com/{i}")], skipLibrary: false);
        viewModel.MultipleAddOnly = true;

        await viewModel.AddMultipleCommand.ExecuteAsync(null);

        viewModel.MultipleUrls.Split(Environment.NewLine).Should().Equal(SameVideo, One);
        VerifyInFolder(Two, new DownloadChoices(CheckOnly: true), Times.Once());
        VerifyInFolder(OtherCase, new DownloadChoices(CheckOnly: true), Times.Once());
        videos.Verify(v => v.GetUrlsAsync(), Times.Once);
        videos.Verify(v => v.FindByVideoIdAsync(It.IsAny<string>()), Times.Never);
        videos.Verify(v => v.GetByUrlAsync(It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData(One + " " + Two, new[] { One, Two }, new string[0])]
    [InlineData("Watch this: " + One + "\r\n" + One, new[] { One }, new string[0])]
    [InlineData("www.youtube.com/watch?v=abc\nytsearch5:cats and dogs", new[] { "https://www.youtube.com/watch?v=abc", "ytsearch5:cats and dogs" }, new string[0])]
    [InlineData("just text\nftp://example.com/a\n" + Two, new[] { Two }, new[] { "just text", "ftp://example.com/a" })]
    public void ReadAddresses_ShouldFindEveryAddress(string text, string[] urls, string[] others)
    {
        var read = QueueViewModel.ReadAddresses(text);

        read.Urls.Should().Equal(urls);
        read.Others.Should().Equal(others);
    }

    [Fact]
    public async Task LinesWithoutAnAddress_ShouldStayWhileTheRestIsAdded()
    {
        _viewModel.OpenAddMultiple([], skipLibrary: false);
        _viewModel.MultipleUrls = One + "\nnot a link";

        await _viewModel.AddMultipleCommand.ExecuteAsync(null);

        _queue.Verify(q => q.AddBatchToQueueAsync(It.Is<IEnumerable<string>>(u => u.Single() == One), QueueDownloadPriority.Normal), Times.Once);
        _viewModel.IsAddMultipleDialogOpen.Should().BeTrue();
        _viewModel.MultipleUrls.Should().Be("not a link");
        _viewModel.AddMultipleError.Should().Be(Loc.F("Queue.NotAddressesStay", 1));

        await _viewModel.AddMultipleCommand.ExecuteAsync(null);
        _queue.Verify(q => q.AddBatchToQueueAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<QueueDownloadPriority>()), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddressesInTheQueue_ShouldStayWhileTheRestIsAdded(bool outside)
    {
        _queue.SetupGet(q => q.QueueItems).Returns([new DownloadItem { Url = One, Status = DownloadStatus.Queued },
            new DownloadItem { Url = Two, Status = DownloadStatus.Queued, CheckOnly = true }]);
        _viewModel.OpenAddMultiple([], skipLibrary: outside);
        _viewModel.MultipleUrls = One + "\n" + Two;

        await _viewModel.AddMultipleCommand.ExecuteAsync(null);

        if (outside)
        {
            VerifyOutside(Two, _settings.DownloadFolder, Times.Once());
            VerifyOutside(One, _settings.DownloadFolder, Times.Never());
        }
        else
        {
            _queue.Verify(q => q.AddBatchToQueueAsync(It.Is<IEnumerable<string>>(u => u.Single() == Two), QueueDownloadPriority.Normal), Times.Once);
        }

        _viewModel.IsAddMultipleDialogOpen.Should().BeTrue();
        _viewModel.MultipleUrls.Should().Be(One);
        _viewModel.AddMultipleError.Should().Be(Loc.F("Queue.AlreadyThereStay", 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADownloadProfile_ShouldGoWithEveryUrl(bool outside)
    {
        _viewModel.OpenAddMultiple([One, Two], skipLibrary: outside);
        await _viewModel.ProfileChoicesLoaded;
        _viewModel.SelectedProfile!.Id.Should().BeNull();
        _viewModel.MultipleSaveFolder = string.Empty;
        _viewModel.SelectedProfile = new ProfileChoice(7, "Music");

        await _viewModel.AddMultipleCommand.ExecuteAsync(null);

        foreach (var url in new[] { One, Two })
        {
            if (outside)
                _queue.Verify(q => q.AddToQueueAsync(url, QueueDownloadPriority.Normal, It.IsAny<string?>(), 7, null, true, null), Times.Once);
            else
                _queue.Verify(q => q.AddToQueueAsync(url, QueueDownloadPriority.Normal, It.IsAny<string?>(), 7), Times.Once);
        }
    }

    [Fact]
    public async Task ImportFile_ShouldOpenTheDialogWithItsUrls()
    {
        _files.Setup(f => f.ParseUrlFileAsync("list.txt")).ReturnsAsync([One, Two]);

        await _viewModel.ImportUrlFileAsync("list.txt");

        _viewModel.IsAddMultipleDialogOpen.Should().BeTrue();
        _viewModel.MultipleUrls.Should().Be(One + Environment.NewLine + Two);
        _queue.Verify(q => q.AddBatchToQueueAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<QueueDownloadPriority>()), Times.Never());
    }

    [Fact]
    public async Task OutsideTheLibrary_ShouldQueueEachUrlIntoTheFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "outside");
        _viewModel.OpenAddMultiple([One, Two], skipLibrary: true);
        _viewModel.MultipleSkipLibrary.Should().BeTrue();
        _viewModel.MultipleSaveFolder = folder;

        await _viewModel.AddMultipleCommand.ExecuteAsync(null);

        VerifyOutside(One, folder, Times.Once());
        VerifyOutside(Two, folder, Times.Once());
        _viewModel.IsAddMultipleDialogOpen.Should().BeFalse();
        _viewModel.MultipleUrls.Should().BeEmpty();
    }

    [Fact]
    public async Task ARelativeFolder_ShouldBeRefused()
    {
        _viewModel.OpenAddMultiple([One], skipLibrary: true);
        _viewModel.MultipleSaveFolder = "videos";

        await _viewModel.AddMultipleCommand.ExecuteAsync(null);

        _viewModel.AddMultipleError.Should().Be(Loc.T("Queue.FullFolderPath"));
        _viewModel.MultipleUrls.Should().Be(One);
        VerifyOutside(One, "videos", Times.Never());
    }

    [Fact]
    public async Task WhenOneFails_OnlyTheRestShouldStayInTheDialog()
    {
        _viewModel.OpenAddMultiple([One, Two], skipLibrary: true);
        _queue.Setup(q => q.AddToQueueAsync(Two, It.IsAny<QueueDownloadPriority>(), It.IsAny<string?>(), null, null, true, It.IsAny<string?>()))
            .ThrowsAsync(new InvalidOperationException("no route"));

        await _viewModel.AddMultipleCommand.ExecuteAsync(null);

        _viewModel.IsAddMultipleDialogOpen.Should().BeTrue();
        _viewModel.MultipleUrls.Should().Be(Two);
        _viewModel.AddMultipleError.Should().Contain("no route");
    }

    [Fact]
    public async Task RememberedUrls_ShouldComeBackAfterARestart_AndGoOnceAdded()
    {
        _viewModel.OpenAddMultiple([], skipLibrary: false);
        _viewModel.RememberPendingUrls = true;
        _viewModel.MultipleUrls = One;
        _viewModel.CloseAddMultipleDialogCommand.Execute(null);
        _settings.Download.PendingUrls.Should().Be(One);
        _saves.Should().BePositive();

        var restarted = Create();
        restarted.OpenAddMultiple([Two, One], skipLibrary: false);
        restarted.MultipleUrls.Split(Environment.NewLine).Should().Equal(One, Two);
        restarted.MultipleSkipLibrary = true;
        await restarted.AddMultipleCommand.ExecuteAsync(null);

        _settings.Download.PendingUrls.Should().BeNull();
    }

    [Fact]
    public void WithoutRemembering_ClosingShouldForgetTheUrls_AndTurningItOffShouldDeleteThem()
    {
        _viewModel.OpenAddMultiple([One], skipLibrary: false);
        _viewModel.CloseAddMultipleDialogCommand.Execute(null);
        _settings.Download.PendingUrls.Should().BeNull();
        _viewModel.OpenAddMultiple([], skipLibrary: false);
        _viewModel.MultipleUrls.Should().BeEmpty();

        _viewModel.RememberPendingUrls = true;
        _viewModel.MultipleUrls = Two;
        _viewModel.RememberPendingUrls = false;
        _settings.Download.PendingUrls.Should().BeNull();
    }

    [Fact]
    public void DownloadOutside_ShouldOpenTheDialogWithTheAddress_AndKeepWhatWasTyped()
    {
        _viewModel.OpenAddMultiple([One], skipLibrary: false);

        _viewModel.DownloadOutsideCommand.Execute(new DownloadItem { Url = Two });

        _viewModel.MultipleSkipLibrary.Should().BeTrue();
        _viewModel.MultipleUrls.Split(Environment.NewLine).Should().Equal(One, Two);
        SettingsPortabilityService.ThisComputerOnly.Should().Contain("Download.PendingUrls");
    }
}
