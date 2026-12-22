using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;
using QueueDownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>Add multiple URLs like Tartube's Classic Mode: outside the library, into a folder, with kept URLs.</summary>
[Collection(TerminalServiceCollection.Name)]
public sealed class QueueAddMultipleTests
{
    private const string One = "https://example.com/1", Two = "https://example.com/2";
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly AppSettings _settings = new() { DownloadFolder = Path.GetTempPath() };
    private readonly QueueViewModel _viewModel;
    private int _saves;

    public QueueAddMultipleTests()
    {
        _queue.SetupGet(q => q.QueueItems).Returns(new ObservableCollection<DownloadItem>());
        _queue.SetupProperty(q => q.MaxConcurrentDownloads, 3);
        _queue.Setup(q => q.GetStatisticsAsync()).ReturnsAsync(new DownloadQueueStatistics());
        _viewModel = Create();
    }

    private QueueViewModel Create()
    {
        var viewModel = new QueueViewModel(_queue.Object, new Mock<ILoggerService>().Object, new Mock<IBatchImportService>().Object, settings: _settings).WithoutTimers();
        viewModel.PendingSaveDelay = TimeSpan.Zero;
        viewModel.SaveSettings = _ =>
        {
            _saves++;
            return Task.CompletedTask;
        };
        return viewModel;
    }

    private void VerifyOutside(string url, string? folder, Times times) => _queue.Verify(q =>
        q.AddToQueueAsync(url, QueueDownloadPriority.Normal, It.IsAny<string?>(), null, null, true, folder), times);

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
