using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;
using QueueDownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;
using QueueDownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;

namespace MakeItOffline.Tests.ViewModels;

[Collection(TerminalServiceCollection.Name)]
public class QueueContextMenuTests
{
    private readonly Mock<IDownloadQueueManager> _queueManager = new();
    private readonly Mock<ILoggerService> _logger = new();
    private readonly Mock<IBatchImportService> _batchImport = new();
    private readonly ObservableCollection<DownloadItem> _items = new();
    private readonly QueueViewModel _viewModel;

    public QueueContextMenuTests()
    {
        _queueManager.SetupGet(q => q.QueueItems).Returns(_items);
        _queueManager.SetupProperty(q => q.MaxConcurrentDownloads, 3);
        _queueManager.Setup(q => q.GetStatisticsAsync()).ReturnsAsync(new DownloadQueueStatistics());

        _viewModel = new QueueViewModel(_queueManager.Object, _logger.Object, _batchImport.Object).WithoutTimers();
    }

    [Theory]
    [InlineData(QueueDownloadStatus.Failed, true, false)]
    [InlineData(QueueDownloadStatus.Paused, false, true)]
    [InlineData(QueueDownloadStatus.Queued, false, false)]
    public async Task DownloadAndWatch_PutsTheDownloadFirst_StartsItAgain_AndGivesItsFile(QueueDownloadStatus status, bool retried, bool resumed)
    {
        var file = System.IO.Path.GetTempFileName();
        try
        {
            var item = new DownloadItem { Url = "https://example.com/watch", Status = status, SkipLibrary = true };
            _items.Add(item);
            _queueManager.Setup(q => q.RetryDownloadAsync(item.QueueId)).Callback(() => item.Status = QueueDownloadStatus.Queued).Returns(Task.CompletedTask);
            _queueManager.Setup(q => q.ResumeDownloadAsync(item.QueueId)).Callback(() => item.Status = QueueDownloadStatus.Queued).Returns(Task.CompletedTask);

            var watch = _viewModel.DownloadAndWatchAsync(item);
            watch.IsCompleted.Should().BeFalse();
            item.FilePath = file;
            item.Status = QueueDownloadStatus.Complete;
            _queueManager.Raise(q => q.DownloadEnded += null, _queueManager.Object, item);

            (await watch.WaitAsync(TimeSpan.FromSeconds(10)))!.FilePath.Should().Be(file);
            _queueManager.Verify(q => q.SetPriorityAsync(item.QueueId, QueueDownloadPriority.High), Times.Once);
            _queueManager.Verify(q => q.RetryDownloadAsync(item.QueueId), retried ? Times.Once : Times.Never);
            _queueManager.Verify(q => q.ResumeDownloadAsync(item.QueueId), resumed ? Times.Once : Times.Never);
        }
        finally
        {
            System.IO.File.Delete(file);
        }
    }

    [Theory]
    [InlineData(QueueDownloadStatus.Complete, true)]
    [InlineData(QueueDownloadStatus.Queued, false)]
    public async Task RemoveVideo_OfAnUnfinishedOrClassicDownload_DoesNothing(QueueDownloadStatus status, bool skipLibrary)
    {
        var item = new DownloadItem { Url = "https://example.com/watch", Title = "Talk", Status = status, SkipLibrary = skipLibrary };
        var asked = false;
        _viewModel.RemoveVideoRequested += _ => asked = true;

        await _viewModel.RemoveVideoCommand.ExecuteAsync(item);

        item.CanShowInLibrary.Should().BeFalse("the menu does not show it then");
        asked.Should().BeFalse();
        item.ErrorMessage.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task Convert_AsksForTheDialogWithTheDownloadedFile()
    {
        var file = System.IO.Path.GetTempFileName();
        try
        {
            Video? asked = null;
            _viewModel.ConvertRequested += video => asked = video;

            await _viewModel.ConvertCommand.ExecuteAsync(new DownloadItem
            {
                Url = "https://example.com/watch",
                Title = "Done",
                Status = QueueDownloadStatus.Complete,
                SkipLibrary = true,
                FilePath = file
            });

            asked!.FilePath.Should().Be(file);
            asked.Title.Should().Be("Done");
        }
        finally
        {
            System.IO.File.Delete(file);
        }
    }

    [Fact]
    public void DownloadItem_ContextMenuCapabilities_ShouldReflectStatusAndFilePath()
    {
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc", Status = QueueDownloadStatus.Queued };

        item.CanPause.Should().BeFalse();
        item.CanResume.Should().BeFalse();
        item.CanRetry.Should().BeFalse();
        item.CanCancel.Should().BeTrue();
        item.CanOpenOutputFolder.Should().BeFalse();

        item.Status = QueueDownloadStatus.Downloading;
        item.CanPause.Should().BeTrue();
        item.CanCancel.Should().BeTrue();

        item.Status = QueueDownloadStatus.Paused;
        item.CanResume.Should().BeTrue();
        item.CanCancel.Should().BeTrue();

        item.Status = QueueDownloadStatus.Failed;
        item.CanRetry.Should().BeTrue();
        item.CanCancel.Should().BeFalse();

        item.Status = QueueDownloadStatus.Cancelled;
        item.CanRetry.Should().BeTrue();
        item.CanCancel.Should().BeFalse();

        item.Status = QueueDownloadStatus.Complete;
        item.CanOpenOutputFolder.Should().BeTrue();
        item.CanCancel.Should().BeFalse();
    }

    [Fact]
    public async Task CopyUrlCommand_ShouldCopyItemUrl()
    {
        string? copied = null;
        _viewModel.CopyTextAsync = text =>
        {
            copied = text;
            return Task.FromResult(true);
        };

        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=copyme" };

        await _viewModel.CopyUrlCommand.ExecuteAsync(item);

        copied.Should().Be("https://www.youtube.com/watch?v=copyme");
    }

    [Fact]
    public async Task CopyUrlCommand_WhenNullOrEmpty_ShouldDoNothing()
    {
        var called = false;
        _viewModel.CopyTextAsync = _ =>
        {
            called = true;
            return Task.FromResult(true);
        };

        await _viewModel.CopyUrlCommand.ExecuteAsync(null);
        await _viewModel.CopyUrlCommand.ExecuteAsync(new DownloadItem { Url = "   " });

        called.Should().BeFalse();
    }

    [Fact]
    public async Task PriorityAndReorderContextMenuCommands_ShouldDelegateToQueueManager()
    {
        var id = Guid.NewGuid();

        await _viewModel.SetPriorityHighCommand.ExecuteAsync(id);
        await _viewModel.SetPriorityNormalCommand.ExecuteAsync(id);
        await _viewModel.SetPriorityLowCommand.ExecuteAsync(id);
        await _viewModel.MoveToTopCommand.ExecuteAsync(id);
        await _viewModel.MoveUpCommand.ExecuteAsync(id);
        await _viewModel.MoveDownCommand.ExecuteAsync(id);
        await _viewModel.MoveToBottomCommand.ExecuteAsync(id);

        _queueManager.Verify(q => q.SetPriorityAsync(id, QueueDownloadPriority.High), Times.Once);
        _queueManager.Verify(q => q.SetPriorityAsync(id, QueueDownloadPriority.Normal), Times.Once);
        _queueManager.Verify(q => q.SetPriorityAsync(id, QueueDownloadPriority.Low), Times.Once);
        _queueManager.Verify(q => q.MoveToTopAsync(id), Times.Once);
        _queueManager.Verify(q => q.MoveUpAsync(id), Times.Once);
        _queueManager.Verify(q => q.MoveDownAsync(id), Times.Once);
        _queueManager.Verify(q => q.MoveToBottomAsync(id), Times.Once);
    }

    [Fact]
    public async Task OpenOperationTerminalCommand_ShouldSwitchToTerminalTabAndShowTheOperationsOutput()
    {
        var entry = new OperationHistoryEntry
        {
            OperationType = OperationType.Check,
            Title = "Check Sample Channel",
            Status = OperationStatus.Completed
        };
        entry.AppendOutput("[12:00:00] Checking Sample Channel...");

        _viewModel.SelectedTabIndex = 1; // Operations tab

        var existingCount = TerminalService.Instance.Terminals.Count;
        try
        {
            await _viewModel.OpenOperationTerminalCommand.ExecuteAsync(entry);

            _viewModel.SelectedTabIndex.Should().Be(QueueViewModel.TerminalTabIndex);
            _viewModel.TerminalState.SelectedTerminal.Should().NotBeNull();
            _viewModel.TerminalState.SelectedTerminal!.Output.Should().Contain("Checking Sample Channel...");
        }
        finally
        {
            while (TerminalService.Instance.Terminals.Count > existingCount)
                TerminalService.Instance.Terminals.RemoveAt(TerminalService.Instance.Terminals.Count - 1);
        }
    }

    [Fact]
    public async Task CopyOperationCommand_ShouldCopyFormattedOperationOutput()
    {
        string? copied = null;
        _viewModel.CopyTextAsync = text =>
        {
            copied = text;
            return Task.FromResult(true);
        };

        var entry = new OperationHistoryEntry
        {
            OperationType = OperationType.Check,
            Title = "Check Alpha",
            Description = "Found 2 videos",
            Status = OperationStatus.Completed
        };
        entry.AppendOutput("line 1");

        await _viewModel.CopyOperationCommand.ExecuteAsync(entry);

        copied.Should().NotBeNull();
        copied.Should().Contain("Check Alpha").And.Contain("Found 2 videos").And.Contain("line 1");
    }

    [Fact]
    public async Task DownloadFoundVideosCommand_ShouldQueueVideosWhenHasFoundVideos()
    {
        var entry = new OperationHistoryEntry
        {
            OperationType = OperationType.Check,
            Title = "Check Beta"
        };
        entry.AddFoundVideos([
            new Video { Id = 1, Url = "https://www.youtube.com/watch?v=v1", Title = "V1" },
            new Video { Id = 2, Url = "https://www.youtube.com/watch?v=v2", Title = "V2" }
        ]);

        entry.HasFoundVideos.Should().BeTrue();
        await _viewModel.DownloadFoundVideosCommand.ExecuteAsync(entry);

        _queueManager.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=v1", QueueDownloadPriority.Normal), Times.Once);
        _queueManager.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=v2", QueueDownloadPriority.Normal), Times.Once);
    }
}
