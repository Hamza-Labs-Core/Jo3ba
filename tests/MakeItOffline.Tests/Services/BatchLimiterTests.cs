using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;
using Channel = MakeItOffline.Avalonia.Models.Data.Channel;
using Video = MakeItOffline.Avalonia.Models.Data.Video;

namespace MakeItOffline.Tests.Services;

/// <summary>Stop a batch of downloads after N videos, N MB or N minutes (issue plan 02, story 6).</summary>
public sealed class BatchLimiterTests : IAsyncLifetime
{
    private static readonly DateTime Start = new(2026, 12, 1, 2, 0, 0, DateTimeKind.Utc);
    private DownloadQueueManager _queue = null!;
    private AppSettings _settings = null!;

    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var factory = new TestDbContextFactory(options);
        var logger = new TestLoggerService();
        _settings = new AppSettings { MaxConcurrentDownloads = 3, DownloadFolder = "/tmp/batch-tests", DelayBetweenDownloadsMs = 100 };
        var downloads = new DownloadService(_settings, new VideoRepository(factory), logger);
        _queue = new DownloadQueueManager(new DownloadQueueRepository(factory), downloads, logger, new DownloadThrottleService(_settings, logger), _settings);
        await TestWait.ForAsync(_queue.QueueLoaded);
        // Nothing starts: the tests set the items' states themselves
        await _queue.PauseAllAsync();
    }

    public async Task DisposeAsync() => await _queue.StopQueueAsync();

    private static DownloadItem Item(DownloadStatus status, long fileSize = 0, long downloaded = 0) =>
        new() { Url = Guid.NewGuid().ToString(), Status = status, FileSizeBytes = fileSize, DownloadedBytes = downloaded };

    [Fact]
    public async Task SubscriptionPendingBatch_PreservesEachRouteAndProfileUnderOneLimit()
    {
        PendingDownload[] items =
        [
            new("https://example.com/channel", "West", 5),
            new("https://example.com/playlist", "East", 7)
        ];
        var batch = await _queue.AddBatchToQueueAsync(items, new BatchLimits(MaxVideos: 1));

        batch.Queued.Should().Be(2);
        _queue.QueueItems.Should().OnlyContain(item => item.BatchId == batch.Id);
        _queue.QueueItems.Select(item => new PendingDownload(item.Url, item.VpnRoute, item.ProfileId))
            .Should().BeEquivalentTo(items);
    }

    [Fact]
    public async Task Batch_ShouldKeepTheCustomDownloadOfEachVideo()
    {
        await _queue.AddBatchToQueueAsync(
            [new PendingDownload("https://example.com/custom", null, null) { Choices = new DownloadChoices(CustomDownloadId: "mine") }],
            new BatchLimits(MaxVideos: 1));

        _queue.QueueItems.Should().ContainSingle().Which.CustomDownloadId.Should().Be("mine");
    }

    [Fact]
    public void Reached_ByCount()
    {
        var limits = new BatchLimits(MaxVideos: 2);
        List<DownloadItem> items = [Item(DownloadStatus.Complete), Item(DownloadStatus.Downloading), Item(DownloadStatus.Queued)];

        BatchLimiter.Reached(limits, items, Start, Start).Should().BeNull();
        items[1].Status = DownloadStatus.Complete;
        BatchLimiter.Reached(limits, items, Start, Start).Should().Be("2 videos");
    }

    [Fact]
    public void MayStart_ShouldCountRunningDownloadsSoNoneHasToBeCancelled()
    {
        var limits = new BatchLimits(MaxVideos: 2);
        BatchLimiter.MayStart(limits, [Item(DownloadStatus.Complete), Item(DownloadStatus.Queued)]).Should().BeTrue();
        BatchLimiter.MayStart(limits, [Item(DownloadStatus.Complete), Item(DownloadStatus.Downloading), Item(DownloadStatus.Queued)]).Should().BeFalse();
        BatchLimiter.MayStart(BatchLimits.None, [Item(DownloadStatus.Downloading), Item(DownloadStatus.Downloading)]).Should().BeTrue();
    }

    [Fact]
    public void Reached_ByBytes_ShouldIncludeWhatRunningDownloadsReported()
    {
        var limits = new BatchLimits(MaxBytes: BatchLimits.ToBytes(10, "MB"));
        const long mb = 1024 * 1024;
        List<DownloadItem> items = [Item(DownloadStatus.Complete, fileSize: 6 * mb), Item(DownloadStatus.Downloading, downloaded: 3 * mb)];

        BatchLimiter.Reached(limits, items, Start, Start).Should().BeNull();
        items[1].DownloadedBytes = 4 * mb;
        BatchLimiter.Reached(limits, items, Start, Start).Should().Be("10 MB");
        BatchLimiter.Bytes([Item(DownloadStatus.Failed, fileSize: 99 * mb), Item(DownloadStatus.Queued, downloaded: 5)]).Should().Be(0);
    }

    [Fact]
    public void Reached_ByTime()
    {
        var limits = new BatchLimits(MaxMinutes: 30);
        BatchLimiter.Reached(limits, [Item(DownloadStatus.Queued)], Start, Start.AddMinutes(29)).Should().BeNull();
        BatchLimiter.Reached(limits, [Item(DownloadStatus.Queued)], Start, Start.AddMinutes(30)).Should().Be("30 minutes");
    }

    [Fact]
    public void Zero_ShouldBeOff()
    {
        var limits = BatchLimits.FromSettings(new AppSettings());
        limits.IsOff.Should().BeTrue();
        BatchLimiter.Reached(limits, Enumerable.Range(0, 500).Select(_ => Item(DownloadStatus.Complete, fileSize: long.MaxValue / 1000)).ToList(), Start, Start.AddDays(9))
            .Should().BeNull();
    }

    [Fact]
    public void Limits_FromSettings_AndAScheduleOverride()
    {
        var settings = new AppSettings { BatchStopAfterVideos = 20, BatchStopAfterSize = 2, BatchStopSizeUnit = "GB", BatchStopAfterMinutes = 0 };
        var limits = BatchLimits.FromSettings(settings);
        limits.Should().Be(new BatchLimits(20, 2L * 1024 * 1024 * 1024, 0));
        limits.Describe().Should().Be("20 videos, 2 GB");

        limits.With(2, null, null).Should().Be(new BatchLimits(2, 2L * 1024 * 1024 * 1024, 0), "empty falls back to the default");
        limits.With(null, 500, 30).Describe().Should().Be("20 videos, 500 MB, 30 minutes");
        limits.With(0, 0, 0).IsOff.Should().BeTrue();
    }

    [Fact]
    public void ReservedWorker_ShouldCountAgainstBothLimitsBeforeItsTerminalIsReady()
    {
        var reserved = Item(DownloadStatus.Queued);
        var waiting = Item(DownloadStatus.Queued);
        DownloadItem[] items = [Item(DownloadStatus.Complete), reserved, waiting];
        bool IsReserved(DownloadItem item) => item == reserved;

        BatchLimiter.MayStart(new BatchLimits(MaxVideos: 2), items, IsReserved).Should().BeFalse();
        BatchLimiter.MayStart(new BatchLimits(MaxAtOnce: 1), items, IsReserved).Should().BeFalse();
        BatchLimiter.MayStart(new BatchLimits(MaxVideos: 2), items, _ => false).Should().BeTrue();
    }

    [Fact]
    public async Task Queue_ShouldKeepTheLimitWhenAnEarlyItemFinishesBeforeTheBatchIsFullyQueued()
    {
        Task? earlyCheck = null;
        _queue.QueueItems.CollectionChanged += (_, _) =>
        {
            if (earlyCheck != null || _queue.QueueItems.Count != 1)
                return;

            // Simulate a completion and the processor's limit check between two inserts.
            _queue.QueueItems[0].Status = DownloadStatus.Complete;
            earlyCheck = _queue.EnforceBatchLimitsAsync();
        };

        var urls = new[] { "https://example.com/first", "https://example.com/second" };
        var batch = await _queue.AddBatchToQueueAsync(urls, null, new BatchLimits(MaxVideos: 1));
        await earlyCheck!;

        batch.Queued.Should().Be(2);
        batch.Stop!.RemovedUrls.Should().Equal(urls[1]);
        _queue.QueueItems.Should().ContainSingle().Which.Url.Should().Be(urls[0]);
    }

    [Fact]
    public async Task Queue_AtTheLimit_ShouldRemoveTheBatchsWaitingVideosAndSayItOnce()
    {
        var other = await _queue.AddBatchToQueueAsync(["https://example.com/other1", "https://example.com/other2"], null, new BatchLimits(MaxVideos: 5));
        await _queue.AddToQueueAsync("https://example.com/single");
        var urls = Enumerable.Range(1, 5).Select(i => $"https://example.com/batch{i}").ToList();
        var batch = await _queue.AddBatchToQueueAsync(urls, "Gateway", new BatchLimits(MaxVideos: 2));
        var stops = new List<BatchStop>();
        batch.Stopped += stops.Add;

        batch.Queued.Should().Be(5);
        var items = _queue.QueueItems.Where(i => i.BatchId == batch.Id).ToList();
        items.Should().HaveCount(5).And.OnlyContain(i => i.VpnRoute == "Gateway");
        items[0].Status = DownloadStatus.Complete;
        items[1].Status = DownloadStatus.Downloading;
        await _queue.EnforceBatchLimitsAsync();
        stops.Should().BeEmpty();

        items[1].Status = DownloadStatus.Complete;
        await _queue.EnforceBatchLimitsAsync();
        await _queue.EnforceBatchLimitsAsync();

        stops.Should().ContainSingle();
        stops[0].Message.Should().Be("Stopped after 2 videos (limit); 3 not downloaded");
        stops[0].RemovedUrls.Should().BeEquivalentTo(urls.Skip(2));
        _queue.QueueItems.Select(i => i.Url).Should().NotContain(urls.Skip(2))
            .And.Contain(["https://example.com/other1", "https://example.com/other2", "https://example.com/single"], "other batches and single downloads are not touched");
        _queue.QueueItems.Count(i => i.BatchId == other.Id).Should().Be(2);
    }

    [Fact]
    public async Task Queue_AfterTheTimeLimit_ShouldStopTheBatchButNotARunningDownload()
    {
        var now = Start;
        _queue.UtcNow = () => now;
        var batch = await _queue.AddBatchToQueueAsync(["https://example.com/t1", "https://example.com/t2"], null, new BatchLimits(MaxMinutes: 30));
        var running = _queue.QueueItems.Single(i => i.Url.EndsWith("t1"));
        running.Status = DownloadStatus.Downloading;

        now = Start.AddMinutes(31);
        await _queue.EnforceBatchLimitsAsync();

        batch.Stop!.Reason.Should().Be("30 minutes");
        running.Status.Should().Be(DownloadStatus.Downloading, "running downloads finish");
        _queue.QueueItems.Should().Contain(running).And.NotContain(i => i.Url.EndsWith("t2"));
    }

    [Fact]
    public async Task BackgroundCheck_ThatTakesLongerThanTheTimeLimit_ShouldStillDownloadWhatItFound()
    {
        _settings.BatchStopAfterMinutes = 30;
        var now = DateTime.UtcNow;
        _queue.UtcNow = () => now;
        var subscriptions = new Mock<ISubscriptionService>();
        subscriptions.Setup(s => s.GetChannelByIdAsync(1)).ReturnsAsync(new Channel { Id = 1, Name = "One", Url = "u", IsSubscribed = true, AutoDownload = true });
        subscriptions.Setup(s => s.CheckAllSubscriptionsForNewVideosAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() =>
        {
            now = now.AddMinutes(45);
            return [new Video { Id = 1, Url = "https://example.com/slow", Title = "Slow", ChannelId = 1 }];
        });
        using var polling = new BackgroundPollingService(subscriptions.Object, _settings,
            new AutoDownloadService(subscriptions.Object, _queue, Mock.Of<IPlaylistRepository>(), settings: _settings));

        await polling.CheckAllSubscriptionsAsync();
        await _queue.EnforceBatchLimitsAsync();

        _queue.QueueItems.Select(i => i.Url).Should().Equal("https://example.com/slow");
    }

    [Fact]
    public async Task Run_ShouldKeepOneBatchOpenForAllItsVideos_AndStopItWhenTheRunIsOver()
    {
        var now = Start;
        _queue.UtcNow = () => now;
        DownloadBatch? batch = null;
        var run = new LimitedRun(new BatchLimits(MaxVideos: 1, MaxMinutes: 60), downloads: true, () => now) { OnBatch = b => batch = b };
        now = Start.AddMinutes(10);

        (await run.QueueAsync(_queue, [new PendingDownload("https://example.com/r1", "West", null), new PendingDownload("https://example.com/r2", "West", null)]))
            .Added.Should().Be(2);
        batch!.StartedUtc.Should().Be(Start, "the time counts from the start of the run");
        run.Reached.Should().BeNull();
        _queue.QueueItems[0].Status = DownloadStatus.Complete;
        await _queue.EnforceBatchLimitsAsync();

        run.Reached.Should().Be("1 videos");
        batch.Stop.Should().BeNull("a check of the run may still find more");
        (await run.QueueAsync(_queue, [new PendingDownload("https://example.com/r3", "East", null)])).Added.Should().Be(1, "only its own videos are counted");
        _queue.QueueItems.Should().HaveCount(3).And.OnlyContain(i => i.BatchId == batch.Id);

        await run.CompleteAsync();

        batch.Stop!.RemovedUrls.Should().Equal("https://example.com/r2", "https://example.com/r3");
        _queue.QueueItems.Should().ContainSingle();
    }

    [Fact]
    public void Run_ShouldReachItsLimitByTheVideosItsChecksFindAndByItsTime()
    {
        var now = Start;
        var run = new LimitedRun(new BatchLimits(MaxVideos: 2, MaxMinutes: 30), downloads: false, () => now);

        run.CountFound().Should().BeNull();
        run.TimeLeft.Should().Be(TimeSpan.FromMinutes(30));
        run.CountFound().Should().Be("2 videos");
        run.Reached.Should().Be("2 videos");

        run = new LimitedRun(new BatchLimits(MaxMinutes: 30), downloads: true, () => now);
        now = Start.AddMinutes(30);
        run.Reached.Should().Be("30 minutes");
        new LimitedRun(BatchLimits.None, downloads: true).Reached.Should().BeNull();
    }

    [Fact]
    public async Task FoundVideoQueuer_InARun_ShouldGiveEachCheckBackOnlyItsOwnVideos()
    {
        var run = new LimitedRun(new BatchLimits(MaxVideos: 1), downloads: true);
        var queuer = new FoundVideoQueuer(_queue, action =>
        {
            action();
            return Task.CompletedTask;
        });
        var first = new OperationHistoryEntry { Title = "Check one" };
        first.AddFoundVideos([Found("a")]);
        var second = new OperationHistoryEntry { Title = "Check two" };
        second.AddFoundVideos([Found("b"), Found("c")]);

        (await queuer.QueueFoundAsync(first, null, run: run)).Added.Should().Be(1);
        (await queuer.QueueFoundAsync(second, null, run: run)).Added.Should().Be(2);
        second.BatchId.Should().Be(first.BatchId).And.NotBeNull();
        second.Description.Should().Be("Queued 2 of 2 videos (stops after 1 videos)");

        _queue.QueueItems.Single(i => i.Url.EndsWith("=a")).Status = DownloadStatus.Complete;
        await run.CompleteAsync();

        await TestWait.UntilAsync(() => second.HasFoundVideos, "the second check offers its videos again");
        second.FoundVideos.Select(v => v.Title).Should().Equal("b", "c");
        second.Description.Should().Be("Stopped after 1 videos (limit); 2 not downloaded");
        first.HasFoundVideos.Should().BeFalse();
        first.Description.Should().Be("Queued 1 of 1 videos (stops after 1 videos)");
    }

    [Fact]
    public async Task FoundVideoQueuer_WithLimits_ShouldQueueABatchAndGiveBackWhatItLeftOut()
    {
        var queue = new Mock<IDownloadQueueManager>();
        var batch = new DownloadBatch(new BatchLimits(MaxVideos: 1), Start) { Queued = 3 };
        queue.Setup(q => q.AddBatchToQueueAsync(It.IsAny<IReadOnlyList<string>>(), "Gateway", It.IsAny<BatchLimits>())).ReturnsAsync(batch);
        var entry = new OperationHistoryEntry { VpnRoute = "Gateway", Title = "Check Seeded channel" };
        entry.AddFoundVideos([Found("a"), Found("b"), Found("c")]);
        var queuer = new FoundVideoQueuer(queue.Object, action =>
        {
            action();
            return Task.CompletedTask;
        });

        var queued = await queuer.QueueFoundAsync(entry, new BatchLimits(MaxVideos: 1));

        queued.Should().Be(new QueuedVideos(3, 3, batch));
        entry.BatchId.Should().Be(batch.Id);
        entry.HasFoundVideos.Should().BeFalse();
        entry.Description.Should().Be("Queued 3 of 3 videos (stops after 1 videos)");

        batch.TryBeginStop();
        batch.MarkStopped(new BatchStop("1 videos", 1, ["https://www.youtube.com/watch?v=b", "https://www.youtube.com/watch?v=c"]));

        // The entry hears of the stop in the background
        await TestWait.UntilAsync(() => entry.Description.StartsWith("Stopped"), "the entry shows the stop");
        entry.Description.Should().Be("Stopped after 1 videos (limit); 2 not downloaded");
        entry.FoundVideos.Select(v => v.Url).Should().Equal("https://www.youtube.com/watch?v=b", "https://www.youtube.com/watch?v=c");
    }

    [Fact]
    public async Task FoundVideoQueuer_WithoutLimits_ShouldNotMakeABatch()
    {
        var queue = new Mock<IDownloadQueueManager>();
        var entry = new OperationHistoryEntry();
        entry.AddFoundVideos([Found("a")]);

        (await new FoundVideoQueuer(queue.Object, action =>
        {
            action();
            return Task.CompletedTask;
        }).QueueAsync(entry, BatchLimits.None)).Should().Be(1);

        queue.Verify(q => q.AddBatchToQueueAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<BatchLimits>()), Times.Never);
        entry.BatchId.Should().BeNull();
    }

    private static Video Found(string id) => new() { Url = $"https://www.youtube.com/watch?v={id}", Title = id };
}
