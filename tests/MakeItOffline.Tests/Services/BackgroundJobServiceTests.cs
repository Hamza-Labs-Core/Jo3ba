using System.Collections.ObjectModel;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class BackgroundJobServiceTests
{
    private readonly ObservableCollection<DownloadItem> _items = new();
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly BackgroundJobService _service = new();

    public BackgroundJobServiceTests()
    {
        _queue.SetupGet(q => q.QueueItems).Returns(_items);
        _service.TrackDownloads(_queue.Object, action => action());
    }

    private DownloadItem AddRunning()
    {
        var item = new DownloadItem { Url = "https://example.com/v", Title = "Video", Status = DownloadStatus.Queued };
        _items.Add(item);
        item.Status = DownloadStatus.Downloading;
        return item;
    }

    [Fact]
    public void QueuedDownload_ShouldNotBeAJobYet()
    {
        _items.Add(new DownloadItem { Url = "https://example.com/v", Title = "Video", Status = DownloadStatus.Queued });

        _service.StatusBarViewModel.ActiveJobs.Should().BeEmpty();
    }

    [Fact]
    public void RunningDownload_ShouldBeShownWithItsProgress()
    {
        var item = AddRunning();
        item.Progress = 40;

        var job = _service.StatusBarViewModel.ActiveJobs.Should().ContainSingle().Subject;
        job.Title.Should().Be("Video");
        job.Progress.Should().Be(40);
        job.Status.Should().Be(BackgroundJobStatus.Running);
        _service.StatusBarViewModel.StatusSummary.Should().NotBe("Ready");
    }

    [Fact]
    [EnglishNumbers]
    public void TotalSpeed_ShouldBeTheSumOfTheSpeedsOfTheDownloads()
    {
        var first = AddRunning();
        var second = AddRunning();

        first.DownloadSpeedBytesPerSecond = 3 * 1024 * 1024;
        second.DownloadSpeedBytesPerSecond = 1.5 * 1024 * 1024;
        second.EstimatedTimeRemaining = System.TimeSpan.FromSeconds(30);

        var bar = _service.StatusBarViewModel;
        bar.ActiveJobs.Select(j => j.FormattedSpeed).Should().BeEquivalentTo(first.FormattedSpeed, second.FormattedSpeed);
        bar.ActiveJobs.Should().Contain(j => j.EstimatedTimeRemaining == System.TimeSpan.FromSeconds(30));
        bar.FormattedTotalSpeed.Should().Be("4.5 MB/s");

        second.Status = DownloadStatus.Paused;
        bar.FormattedTotalSpeed.Should().Be("3 MB/s");
    }

    [Theory]
    [InlineData(DownloadStatus.Complete, BackgroundJobStatus.Complete)]
    [InlineData(DownloadStatus.Failed, BackgroundJobStatus.Failed)]
    [InlineData(DownloadStatus.Cancelled, BackgroundJobStatus.Cancelled)]
    [InlineData(DownloadStatus.Paused, BackgroundJobStatus.Cancelled)]
    public void EndedDownload_ShouldEndTheJob(DownloadStatus status, BackgroundJobStatus expected)
    {
        var item = AddRunning();
        var job = _service.StatusBarViewModel.ActiveJobs.Single();

        item.Status = status;

        job.Status.Should().Be(expected);
        _queue.Verify(q => q.CancelDownloadAsync(It.IsAny<System.Guid>()), Times.Never);
    }

    [Fact]
    public void StatusBarButtons_ShouldControlTheDownload()
    {
        var item = AddRunning();

        _service.StatusBarViewModel.PauseAllCommand.Execute(null);
        _queue.Verify(q => q.PauseDownloadAsync(item.QueueId), Times.Once);

        _service.StatusBarViewModel.CancelAllCommand.Execute(null);
        _queue.Verify(q => q.CancelDownloadAsync(item.QueueId), Times.Once);
    }
}
