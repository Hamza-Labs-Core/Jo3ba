using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Moq;
using Xunit;

using DownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Quitting Jo3ba when the downloads are done (Tartube's "shut down Tartube when downloads finish" and its scheduled
/// downloads' shut down option). Only the app quits.
/// </summary>
public sealed class QuitWhenDoneTests
{
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly Mock<INotificationService> _notifications = new();
    private readonly ObservableCollection<DownloadItem> _items = [];
    private readonly AppSettings _settings = new();
    private TaskCompletionSource _wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _quits;

    public QuitWhenDoneTests()
    {
        _queue.SetupGet(q => q.QueueItems).Returns(_items);
    }

    private QuitWhenDone Create() => new(_queue.Object, _settings, _notifications.Object, () => Interlocked.Increment(ref _quits),
        async (_, token) =>
        {
            using var cancel = token.Register(() => _wait.TrySetCanceled(token));
            await _wait.Task;
        }, TimeSpan.FromSeconds(30));

    private static DownloadItem Item(DownloadStatus status) => new() { Url = $"https://example.com/{Guid.NewGuid()}", Status = status };

    private void EndDownload(DownloadStatus status = DownloadStatus.Complete) =>
        _queue.Raise(q => q.DownloadEnded += null, _queue.Object, Item(status));

    [Fact]
    public async Task WithTheSettingOn_QuitsAfterTheLastDownload_AndSaysSoFirst()
    {
        _settings.QuitWhenDownloadsFinish = true;
        _items.Add(Item(DownloadStatus.Complete));
        _items.Add(Item(DownloadStatus.Failed));
        using var quitter = Create();

        EndDownload();

        quitter.IsCountingDown.Should().BeTrue();
        _quits.Should().Be(0, "it waits before quitting");
        _notifications.Verify(n => n.Show(It.Is<AppNotification>(a => a.Title == "Jo3ba is about to quit" && a.HasAction)), Times.Once);

        _wait.SetResult();
        await WaitForAsync(() => _quits == 1);
        quitter.IsCountingDown.Should().BeFalse();
    }

    [Fact]
    public void WithTheSettingOff_DoesNotQuit()
    {
        using var quitter = Create();

        EndDownload();

        quitter.IsCountingDown.Should().BeFalse();
        _quits.Should().Be(0);
        _notifications.Verify(n => n.Show(It.IsAny<AppNotification>()), Times.Never);
    }

    [Theory]
    [InlineData(DownloadStatus.Queued)]
    [InlineData(DownloadStatus.Downloading)]
    public void WhileSomethingIsQueuedOrDownloading_DoesNotStart(DownloadStatus status)
    {
        _settings.QuitWhenDownloadsFinish = true;
        _items.Add(Item(status));
        using var quitter = Create();

        EndDownload();

        quitter.IsCountingDown.Should().BeFalse();
    }

    [Fact]
    public void PausedDownloads_DoNotKeepJo3baOpen() =>
        QuitWhenDone.IsIdle([Item(DownloadStatus.Paused), Item(DownloadStatus.Cancelled)]).Should().BeTrue();

    [Fact]
    public async Task ADownloadQueuedDuringTheWait_KeepsJo3baOpen()
    {
        _settings.QuitWhenDownloadsFinish = true;
        using var quitter = Create();
        EndDownload();

        _items.Add(Item(DownloadStatus.Queued));
        _wait.SetResult();

        await WaitForAsync(() => !quitter.IsCountingDown);
        _quits.Should().Be(0);
    }

    [Fact]
    public async Task StayOpen_StopsTheWait()
    {
        _settings.QuitWhenDownloadsFinish = true;
        using var quitter = Create();
        EndDownload();

        quitter.StayOpen();

        await WaitForAsync(() => !quitter.IsCountingDown);
        _quits.Should().Be(0);
    }

    [Fact]
    public async Task TurningTheSettingOffDuringTheWait_KeepsJo3baOpen()
    {
        _settings.QuitWhenDownloadsFinish = true;
        using var quitter = Create();
        EndDownload();

        _settings.QuitWhenDownloadsFinish = false;
        _wait.SetResult();

        await WaitForAsync(() => !quitter.IsCountingDown);
        _quits.Should().Be(0);
    }

    [Fact]
    public async Task AFinishedScheduleThatQuits_QuitsOnceTheQueueIsEmpty()
    {
        _items.Add(Item(DownloadStatus.Downloading));
        using var quitter = Create();

        await quitter.ScheduleFinishedAsync("Nightly");

        quitter.WaitingSchedules.Should().Equal("Nightly");
        quitter.IsCountingDown.Should().BeFalse("its download is still running");

        _items[0].Status = DownloadStatus.Complete;
        EndDownload();
        quitter.IsCountingDown.Should().BeTrue();
        _wait.SetResult();
        await WaitForAsync(() => _quits == 1);
    }

    [Fact]
    public async Task SchedulerRun_OfAScheduleThatQuits_QuitsJo3ba()
    {
        _wait.SetResult();
        using var quitter = Create();
        var repository = new Mock<IScheduledDownloadRepository>();
        var schedule = new ScheduledDownload
        {
            Id = 7,
            Name = "Nightly",
            TargetKind = ScheduleTargetKind.Url,
            Url = "https://www.youtube.com/watch?v=x",
            ScheduleType = ScheduleType.Daily,
            NextRunTime = DateTime.UtcNow,
            IsEnabled = true,
            QuitWhenFinished = true
        };
        repository.Setup(r => r.GetByIdAsync(7)).ReturnsAsync(schedule);
        repository.Setup(r => r.UpdateAsync(It.IsAny<ScheduledDownload>())).ReturnsAsync((ScheduledDownload s) => s);
        using var scheduler = new SchedulerService(repository.Object, _queue.Object, Mock.Of<IChannelCheckRunner>(), () => false,
            quitWhenDone: quitter);

        await scheduler.ExecuteScheduleAsync(7);

        await WaitForAsync(() => _quits == 1);
    }

    [Fact]
    public async Task SchedulerRun_OfAScheduleThatDoesNotQuit_LeavesJo3baOpen()
    {
        _wait.SetResult();
        using var quitter = Create();
        var repository = new Mock<IScheduledDownloadRepository>();
        repository.Setup(r => r.GetByIdAsync(8)).ReturnsAsync(new ScheduledDownload
        {
            Id = 8,
            Name = "Daily",
            TargetKind = ScheduleTargetKind.Url,
            Url = "https://www.youtube.com/watch?v=y",
            ScheduleType = ScheduleType.Daily,
            NextRunTime = DateTime.UtcNow,
            IsEnabled = true
        });
        repository.Setup(r => r.UpdateAsync(It.IsAny<ScheduledDownload>())).ReturnsAsync((ScheduledDownload s) => s);
        using var scheduler = new SchedulerService(repository.Object, _queue.Object, Mock.Of<IChannelCheckRunner>(), () => false,
            quitWhenDone: quitter);

        await scheduler.ExecuteScheduleAsync(8);

        quitter.WaitingSchedules.Should().BeEmpty();
        _quits.Should().Be(0);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(10);
        condition().Should().BeTrue();
    }
}
