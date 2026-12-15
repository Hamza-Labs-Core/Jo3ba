using System;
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

namespace MakeItOffline.Tests.ViewModels;

public sealed class QueueErrorsTabTests : IDisposable
{
    private readonly OperationHistoryEntry _addedOp;

    public QueueErrorsTabTests()
    {
        _addedOp = new OperationHistoryEntry
        {
            OperationType = OperationType.Check,
            Title = "Check Failed Channel",
            Status = OperationStatus.Failed,
            ErrorMessage = "HTTP 429 Too Many Requests",
            StartTime = DateTime.Now.AddMinutes(-1),
            EndTime = DateTime.Now
        };
    }

    public void Dispose()
    {
        OperationsHistoryService.Instance.Operations.Remove(_addedOp);
    }

    [Fact]
    public void ErrorEntries_AggregatesFailedDownloadsAndOperations_AndUpdatesLive()
    {
        var items = new ObservableCollection<DownloadItem>();
        var queueManager = new Mock<IDownloadQueueManager>();
        queueManager.SetupGet(m => m.QueueItems).Returns(items);
        queueManager.SetupGet(m => m.MaxConcurrentDownloads).Returns(2);
        queueManager.Setup(m => m.GetStatisticsAsync()).ReturnsAsync(new DownloadQueueStatistics());

        var batchImport = new Mock<IBatchImportService>();
        var logger = LoggerService.ForContext<QueueErrorsTabTests>();

        OperationsHistoryService.Instance.Operations.Add(_addedOp);
        var vm = new QueueViewModel(queueManager.Object, logger, batchImport.Object).WithoutTimers();

        vm.ErrorEntries.Should().Contain(e => e.Title == "Check Failed Channel" && !e.CanRetry);

        var download = new DownloadItem
        {
            Title = "Broken Video",
            Url = "https://example.com/watch?v=broken",
            Status = DownloadStatus.Queued
        };
        items.Add(download);
        vm.ErrorEntries.Should().NotContain(e => e.DownloadQueueId == download.QueueId);

        download.ErrorMessage = "Video unavailable";
        download.Status = DownloadStatus.Failed;
        vm.ErrorEntries.Should().ContainSingle(e =>
            e.DownloadQueueId == download.QueueId &&
            e.Title == "Broken Video" &&
            e.Message == "Video unavailable" &&
            e.CanRetry);

        download.Status = DownloadStatus.Queued;
        vm.ErrorEntries.Should().NotContain(e => e.DownloadQueueId == download.QueueId);
    }

    [Fact]
    public async Task RetryAndClearErrorEntries_DelegateToQueueManagerAndOperationsHistory()
    {
        var failedDownload = new DownloadItem
        {
            Title = "Retryable Video",
            Url = "https://example.com/watch?v=retry",
            Status = DownloadStatus.Failed,
            ErrorMessage = "Network reset"
        };
        var okDownload = new DownloadItem
        {
            Title = "Healthy Video",
            Url = "https://example.com/watch?v=ok",
            Status = DownloadStatus.Complete
        };
        var items = new ObservableCollection<DownloadItem> { failedDownload, okDownload };

        var queueManager = new Mock<IDownloadQueueManager>();
        queueManager.SetupGet(m => m.QueueItems).Returns(items);
        queueManager.SetupGet(m => m.MaxConcurrentDownloads).Returns(2);
        queueManager.Setup(m => m.GetStatisticsAsync()).ReturnsAsync(new DownloadQueueStatistics());
        queueManager.Setup(m => m.RemoveFromQueueAsync(failedDownload.QueueId))
            .Callback(() => items.Remove(failedDownload))
            .Returns(Task.CompletedTask);

        var batchImport = new Mock<IBatchImportService>();
        var logger = LoggerService.ForContext<QueueErrorsTabTests>();

        OperationsHistoryService.Instance.Operations.Add(_addedOp);
        var vm = new QueueViewModel(queueManager.Object, logger, batchImport.Object).WithoutTimers();

        var dlEntry = vm.ErrorEntries.Single(e => e.DownloadQueueId == failedDownload.QueueId);
        await vm.RetryErrorEntryCommand.ExecuteAsync(dlEntry);
        queueManager.Verify(m => m.RetryDownloadAsync(failedDownload.QueueId), Times.Once);

        await vm.ClearErrorsCommand.ExecuteAsync(null);
        queueManager.Verify(m => m.RemoveFromQueueAsync(failedDownload.QueueId), Times.Once);
        items.Should().ContainSingle().Which.QueueId.Should().Be(okDownload.QueueId);
        OperationsHistoryService.Instance.Operations.Should().NotContain(_addedOp);
        vm.ErrorEntries.Should().NotContain(e => e.DownloadQueueId == failedDownload.QueueId);
    }
}
