using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>What the queue keeps when the app is closed and opened again, and the order it downloads in.</summary>
public sealed class QueueRestartTests : IAsyncLifetime
{
    private static readonly DateTime Start = new(2026, 12, 1, 2, 0, 0, DateTimeKind.Utc);
    private readonly TestDbContextFactory _factory = new(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly List<DownloadQueueManager> _queues = [];
    private readonly AppSettings _settings = new()
    {
        MaxConcurrentDownloads = 1,
        DownloadFolder = "/tmp/queue-restart-tests",
        DelayBetweenDownloadsMs = 0
    };

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var queue in _queues)
            await queue.StopQueueAsync();
    }

    private DownloadQueueRepository Repository => new(_factory);

    /// <summary>Opens the app: a queue that reads what the one before saved. Terminals are never given, so nothing downloads.</summary>
    private async Task<DownloadQueueManager> OpenAsync(DateTime? now = null, Func<string, Task<TerminalInstance?>>? terminal = null)
    {
        var logger = new TestLoggerService();
        var downloads = new DownloadService(_settings, new VideoRepository(_factory), logger);
        var queue = new DownloadQueueManager(Repository, downloads, logger, new DownloadThrottleService(_settings, logger), _settings)
        {
            AcquireTerminalAsync = terminal ?? (_ => Task.FromResult<TerminalInstance?>(null)),
            UtcNow = () => now ?? Start
        };
        _queues.Add(queue);
        await TestWait.ForAsync(queue.QueueLoaded);
        await queue.PauseAllAsync();
        return queue;
    }

    private async Task SetSavedAsync(string url, MakeItOffline.Avalonia.Models.Data.DownloadStatus status, long size = 0)
    {
        await using var db = _factory.CreateDbContext();
        var row = await db.DownloadQueue.SingleAsync(q => q.Url == url);
        row.Status = status;
        row.FileSizeBytes = size;
        await db.SaveChangesAsync();
    }

    private static string Url(int i) => $"https://example.com/{i}";

    private static string[] Urls(int count) => Enumerable.Range(1, count).Select(Url).ToArray();

    [Fact]
    public async Task BatchLimit_ShouldCountWhatFinishedBeforeTheRestart()
    {
        var first = await OpenAsync();
        await first.AddBatchToQueueAsync(Urls(5), null, new BatchLimits(MaxVideos: 2));
        await SetSavedAsync(Url(1), MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete);

        var second = await OpenAsync();
        second.QueueItems.Should().HaveCount(4, "a finished library video is in the library");
        await second.EnforceBatchLimitsAsync();
        second.QueueItems.Should().HaveCount(4, "one of two videos is done");

        second.QueueItems.Single(i => i.Url == Url(2)).Status = DownloadStatus.Complete;
        await second.EnforceBatchLimitsAsync();

        second.QueueItems.Select(i => i.Url).Should().Equal(Url(2));
        (await Repository.GetBatchesAsync()).Should().BeEmpty("the batch is done");
    }

    [Fact]
    public async Task BatchLimit_ReachedBeforeTheRestart_ShouldStopTheRest()
    {
        var first = await OpenAsync();
        await first.AddBatchToQueueAsync(Urls(3), null, new BatchLimits(MaxBytes: 10));
        await first.AddToQueueAsync("https://example.com/single");
        await SetSavedAsync(Url(1), MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete, size: 10);

        var second = await OpenAsync();
        await second.EnforceBatchLimitsAsync();

        second.QueueItems.Select(i => i.Url).Should().Equal("https://example.com/single");
    }

    [Fact]
    public async Task BatchTimeLimit_ShouldCountFromWhenItWasQueued()
    {
        var first = await OpenAsync();
        await first.AddBatchToQueueAsync(Urls(2), null, new BatchLimits(MaxMinutes: 30));

        var early = await OpenAsync(Start.AddMinutes(29));
        await early.EnforceBatchLimitsAsync();
        early.QueueItems.Should().HaveCount(2);

        var late = await OpenAsync(Start.AddMinutes(31));
        await late.EnforceBatchLimitsAsync();
        late.QueueItems.Should().BeEmpty();
    }

    [Fact]
    public async Task ClearingFinishedDownloads_ShouldNotResetTheLimit()
    {
        var first = await OpenAsync();
        await first.AddBatchToQueueAsync(Urls(4), null, new BatchLimits(MaxVideos: 2));
        first.QueueItems[0].Status = DownloadStatus.Complete;
        await first.ClearCompletedAsync();
        await first.EnforceBatchLimitsAsync();
        first.QueueItems.Should().HaveCount(3);

        var second = await OpenAsync();
        second.QueueItems[0].Status = DownloadStatus.Complete;
        await second.EnforceBatchLimitsAsync();

        second.QueueItems.Select(i => i.Url).Should().Equal(Url(2));
    }

    [Fact]
    public async Task ABatchWithNothingLeft_ShouldBeForgotten()
    {
        var first = await OpenAsync();
        await first.AddBatchToQueueAsync(Urls(1), null, new BatchLimits(MaxVideos: 5));
        await SetSavedAsync(Url(1), MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete);

        var second = await OpenAsync();
        await second.EnforceBatchLimitsAsync();

        (await Repository.GetBatchesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task MovedToTheTop_ShouldDownloadFirst_AlsoAfterARestart()
    {
        var first = await OpenAsync();
        foreach (var url in Urls(3))
            await first.AddToQueueAsync(url);
        await first.MoveToTopAsync(first.QueueItems[2].QueueId);

        var asked = new TaskCompletionSource();
        DownloadQueueManager? queue = null;
        string? started = null;
        queue = await OpenAsync();
        queue.QueueItems.Select(i => i.Url).Should().Equal(Url(3), Url(1), Url(2));

        _settings.AutoResumeEnabled = true;
        var running = await OpenAsync(terminal: async _ =>
        {
            started ??= _queues[^1].QueueItems.First(i => i.CancellationTokenSource != null).Url;
            asked.TrySetResult();
            await Task.Yield();
            return null;
        });
        await running.ResumeAllAsync();
        await TestWait.ForAsync(asked.Task);

        started.Should().Be(Url(3));
    }

    [Fact]
    public async Task Reordering_ShouldNotUndoAStatusSavedMeanwhile()
    {
        var queue = await OpenAsync();
        foreach (var url in Urls(3))
            await queue.AddToQueueAsync(url);
        await SetSavedAsync(Url(1), MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete, size: 7);

        await Repository.UpdateQueuePositionsAsync(queue.QueueItems.Reverse().Select(i => i.QueueId).ToList());

        var rows = await Repository.GetAllAsync();
        rows.Select(r => r.Url).Should().Equal(Url(3), Url(2), Url(1));
        rows[2].Status.Should().Be(MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete);
        rows[2].FileSizeBytes.Should().Be(7);
    }

    [Theory]
    [InlineData(true, DownloadStatus.Queued)]
    [InlineData(false, DownloadStatus.Paused)]
    public async Task UnfinishedDownloads_ShouldFollowTheSettingAtStart(bool resume, DownloadStatus expected)
    {
        var first = await OpenAsync();
        await first.AddToQueueAsync(Url(1));
        await SetSavedAsync(Url(1), MakeItOffline.Avalonia.Models.Data.DownloadStatus.Downloading);
        await first.AddRecordingAsync(Url(2), null, true, null);
        await SetSavedAsync(Url(2), MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued);

        _settings.AutoResumeEnabled = resume;
        var logger = new TestLoggerService();
        var queue = new DownloadQueueManager(Repository, new DownloadService(_settings, new VideoRepository(_factory), logger), logger,
            new DownloadThrottleService(_settings, logger), _settings)
        { AcquireTerminalAsync = _ => new TaskCompletionSource<TerminalInstance?>().Task };
        _queues.Add(queue);
        await TestWait.ForAsync(queue.QueueLoaded);

        queue.QueueItems.Single(i => i.Url == Url(1)).Status.Should().Be(expected);
        queue.QueueItems.Single(i => i.Url == Url(2)).Status.Should().Be(DownloadStatus.Queued, "a recording would miss its stream");
    }

    [Fact]
    public async Task AddingAgain_ShouldReplaceAFailedOrCancelledDownloadOnly()
    {
        var queue = await OpenAsync();
        foreach (var url in Urls(3))
            await queue.AddToQueueAsync(url);
        queue.QueueItems[0].Status = DownloadStatus.Failed;
        queue.QueueItems[1].Status = DownloadStatus.Cancelled;

        (await queue.RemoveEndedAsync(Url(1))).Should().BeTrue();
        (await queue.RemoveEndedAsync(Url(2))).Should().BeTrue();
        (await queue.RemoveEndedAsync(Url(3))).Should().BeFalse();

        queue.QueueItems.Select(i => i.Url).Should().Equal(Url(3));
        await queue.AddToQueueAsync(Url(1));
        queue.QueueItems.Should().HaveCount(2);
    }

    [Theory]
    [InlineData(DownloadStatus.Failed)]
    [InlineData(DownloadStatus.Cancelled)]
    public async Task RecordingAgain_AfterItEnded_ShouldQueueIt(DownloadStatus ended)
    {
        var queue = await OpenAsync();
        (await queue.AddRecordingAsync(Url(1), null, false, null)).Should().BeTrue();
        var item = queue.QueueItems.Single();
        item.Status = ended;
        item.ErrorMessage = "gone";
        item.StopRecordingRequested = true;

        (await queue.AddRecordingAsync(Url(1), null, false, null)).Should().BeTrue();

        queue.QueueItems.Should().ContainSingle().Which.Status.Should().Be(DownloadStatus.Queued);
        item.ErrorMessage.Should().BeEmpty();
        item.StopRecordingRequested.Should().BeFalse();
    }

    [Fact]
    public async Task Recording_WhileTheStreamIsBeingDownloaded_ShouldSayNo()
    {
        var queue = await OpenAsync();
        await queue.AddToQueueAsync(Url(1));
        queue.QueueItems[0].Status = DownloadStatus.Downloading;

        (await queue.AddRecordingAsync(Url(1), null, false, null)).Should().BeFalse();
        queue.QueueItems[0].Status = DownloadStatus.Queued;
    }

    [Fact]
    public async Task DownloadsAtOnce_ChangedInSettings_ShouldReachTheQueue()
    {
        var queue = await OpenAsync();
        _settings.MaxConcurrentDownloads = 6;
        queue.MaxConcurrentDownloads.Should().Be(6);
        queue.DownloadsAtOnceNow().Should().Be(6);
    }
}
