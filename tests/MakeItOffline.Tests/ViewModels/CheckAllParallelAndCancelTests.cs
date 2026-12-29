using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.ViewModels;

public class CheckAllParallelAndCancelTests : IDisposable
{
    private readonly string _tempDir;

    public CheckAllParallelAndCancelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mio_checkall_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private sealed class ParallelTrackingRunner : IChannelCheckRunner
    {
        private readonly Func<int, CancellationToken, Task<ChannelCheckRun>> _handler;
        public int CurrentConcurrent;
        public int PeakConcurrent;
        public int StartedCount;

        public ParallelTrackingRunner(Func<int, CancellationToken, Task<ChannelCheckRun>> handler)
        {
            _handler = handler;
        }

        public Task<ChannelCheckRun> CheckChannelAsync(int channelId, CheckTrigger trigger) =>
            CheckChannelAsync(channelId, trigger, CancellationToken.None);

        public async Task<ChannelCheckRun> CheckChannelAsync(int channelId, CheckTrigger trigger, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref StartedCount);
            var active = Interlocked.Increment(ref CurrentConcurrent);
            int observed;
            do
            {
                observed = Volatile.Read(ref PeakConcurrent);
                if (active <= observed)
                    break;
            }
            while (Interlocked.CompareExchange(ref PeakConcurrent, active, observed) != observed);

            try
            {
                return await _handler(channelId, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref CurrentConcurrent);
            }
        }

        public Task<ChannelCheckRun> CheckPlaylistAsync(int playlistId, CheckTrigger trigger) =>
            CheckPlaylistAsync(playlistId, trigger, CancellationToken.None);

        public Task<ChannelCheckRun> CheckPlaylistAsync(int playlistId, CheckTrigger trigger, CancellationToken cancellationToken) =>
            CheckChannelAsync(playlistId + 1000, trigger, cancellationToken);
    }

    private static SubscriptionsViewModel CreateViewModel(
        IReadOnlyList<Channel> channels,
        IChannelCheckRunner runner,
        int maxConcurrent = 3)
    {
        var subService = new Mock<ISubscriptionService>();
        subService.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(channels);
        subService.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync([]);
        subService.Setup(s => s.GetSubscriptionStatsAsync()).ReturnsAsync(new SubscriptionStats());

        var settings = new AppSettings { MaxConcurrentDownloads = maxConcurrent };
        var polling = new BackgroundPollingService(subService.Object, settings);
        var vm = new SubscriptionsViewModel(subService.Object, polling, settings, checkRunner: runner);
        vm.Channels.Clear();
        foreach (var c in channels)
            vm.Channels.Add(c);
        return vm;
    }

    [Fact]
    public async Task CheckAllNowCommand_RunsChecksInParallel()
    {
        var channels = Enumerable.Range(1, 4)
            .Select(i => new Channel { Id = i, Name = $"Channel {i}", Url = $"https://youtube.com/@c{i}" })
            .ToList();

        var twoRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlight = 0;

        var runner = new ParallelTrackingRunner(async (id, ct) =>
        {
            if (Interlocked.Increment(ref inFlight) >= 2)
                twoRunning.TrySetResult();

            // Each check waits for a second one to run beside it (proves parallelism); checked one at a time, the
            // first would wait in vain and the test fail on the timeout
            await twoRunning.Task.WaitAsync(TestWait.Timeout, ct);
            return new ChannelCheckRun(
                new OperationHistoryEntry { OperationType = OperationType.Check, Title = $"Check {id}" },
                new ChannelCheckResult { Success = true });
        });

        var vm = CreateViewModel(channels, runner, maxConcurrent: 3);

        await vm.CheckAllNowCommand.ExecuteAsync(null);

        runner.PeakConcurrent.Should().BeGreaterThanOrEqualTo(2, "Check All should check multiple subscriptions in parallel");
        runner.StartedCount.Should().Be(4);
        vm.IsCheckingInProgress.Should().BeFalse();
        vm.IsCheckingSubscriptions.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopChecks_ShouldEndTheCheckOfOneRow(bool playlist)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new ParallelTrackingRunner(async (id, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => { }, TaskScheduler.Default);
            return new ChannelCheckRun(new OperationHistoryEntry { OperationType = OperationType.Check, Title = $"Check {id}" },
                new ChannelCheckResult { Success = false });
        });
        var channel = new Channel { Id = 1, Name = "Channel", Url = "https://youtube.com/@c" };
        var vm = CreateViewModel([channel], runner);

        var check = playlist
            ? vm.CheckPlaylistForVideosCommand.ExecuteAsync(new Playlist { Id = 2, Name = "Playlist", Url = "https://youtube.com/playlist?list=p" })
            : vm.CheckChannelForVideosCommand.ExecuteAsync(channel);
        await entered.Task;
        vm.StopChecks();

        await check.WaitAsync(TimeSpan.FromSeconds(20));
        vm.IsCheckingChannel.Should().BeFalse();
        vm.IsCheckingPlaylist.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DownloadAll_ShouldCheckEverything_ThenLookForWhatIsPending_UnlessStopped(bool stop)
    {
        var channels = Enumerable.Range(1, 2).Select(i => new Channel { Id = i, Name = $"Channel {i}", Url = $"https://youtube.com/@c{i}" }).ToList();
        var subService = new Mock<ISubscriptionService>();
        subService.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(channels);
        subService.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync([]);
        subService.Setup(s => s.GetSubscriptionStatsAsync()).ReturnsAsync(new SubscriptionStats());
        subService.Setup(s => s.GetPendingDownloadsAsync(It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync([]);
        SubscriptionsViewModel vm = null!;
        var runner = new ParallelTrackingRunner((id, ct) =>
        {
            if (stop)
                vm.StopChecks();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ChannelCheckRun(
                new OperationHistoryEntry { OperationType = OperationType.Check, Title = $"Check {id}" },
                new ChannelCheckResult { Success = true }));
        });
        var settings = new AppSettings();
        vm = new SubscriptionsViewModel(subService.Object, new BackgroundPollingService(subService.Object, settings), settings,
            runner, queue: Mock.Of<IDownloadQueueManager>());
        vm.Channels.Clear();
        foreach (var channel in channels)
            vm.Channels.Add(channel);

        await vm.DownloadAllAsync();

        runner.StartedCount.Should().BeGreaterThan(0);
        foreach (var channel in channels)
            subService.Verify(s => s.GetPendingDownloadsAsync(channel.Id, null), stop ? Times.Never() : Times.Once());
        // Those of no channel or playlist too
        subService.Verify(s => s.GetPendingOfFoldersAsync(null), stop ? Times.Never() : Times.Once());
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task CheckAndDownload_ShouldCheckTheOneRow_ThenLookForWhatIsPending(bool playlist, bool stop, bool dontDownload)
    {
        var subService = new Mock<ISubscriptionService>();
        subService.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync([]);
        subService.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync([]);
        subService.Setup(s => s.GetSubscriptionStatsAsync()).ReturnsAsync(new SubscriptionStats());
        subService.Setup(s => s.GetPendingDownloadsAsync(It.IsAny<int?>(), It.IsAny<int?>())).ReturnsAsync([]);
        SubscriptionsViewModel vm = null!;
        var runner = new ParallelTrackingRunner((id, ct) =>
        {
            if (stop)
                vm.StopChecks();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ChannelCheckRun(
                new OperationHistoryEntry { OperationType = OperationType.Check, Title = $"Check {id}" },
                new ChannelCheckResult { Success = true }));
        });
        var settings = new AppSettings();
        vm = new SubscriptionsViewModel(subService.Object, new BackgroundPollingService(subService.Object, settings), settings,
            runner, queue: Mock.Of<IDownloadQueueManager>());
        object row = playlist
            ? new Playlist { Id = 7, Name = "List", Url = "https://youtube.com/playlist?list=PL7", DontDownload = dontDownload }
            : new Channel { Id = 7, Name = "Channel", Url = "https://youtube.com/@c7", DontDownload = dontDownload };

        await vm.CheckAndDownloadCommand.ExecuteAsync(row);

        runner.StartedCount.Should().Be(dontDownload ? 0 : 1);
        subService.Verify(s => s.GetPendingDownloadsAsync(playlist ? null : 7, playlist ? 7 : null), stop || dontDownload ? Times.Never() : Times.Once());
        if (dontDownload)
            vm.CheckStatusMessage.Should().Contain("Channel");
    }

    [Fact]
    public async Task CheckAll_ShouldTellOnceThatItEnded()
    {
        var channels = Enumerable.Range(1, 3).Select(i => new Channel { Id = i, Name = $"Channel {i}", Url = $"https://youtube.com/@c{i}" }).ToList();
        var grouped = 0;
        var runner = new ParallelTrackingRunner((id, _) =>
        {
            if (OperationNotices.IsGrouped)
                Interlocked.Increment(ref grouped);
            return Task.FromResult(new ChannelCheckRun(
                new OperationHistoryEntry { OperationType = OperationType.Check, Title = $"Check {id}" },
                new ChannelCheckResult { Success = true }));
        });

        await CreateViewModel(channels, runner).CheckAllNowCommand.ExecuteAsync(null);

        grouped.Should().Be(3, "each check leaves the notice to Check all");
        OperationNotices.IsGrouped.Should().BeFalse();
    }

    [Fact]
    public async Task CancelCheckAllCommand_CancelsInFlightChecksAndSkipsRemaining()
    {
        var channels = Enumerable.Range(1, 8)
            .Select(i => new Channel { Id = i, Name = $"Channel {i}", Url = $"https://youtube.com/@c{i}" })
            .ToList();

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedCancel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new ParallelTrackingRunner(async (id, ct) =>
        {
            firstStarted.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
            catch (OperationCanceledException)
            {
                observedCancel.TrySetResult();
                throw;
            }

            return new ChannelCheckRun(
                new OperationHistoryEntry { OperationType = OperationType.Check, Title = $"Check {id}" },
                new ChannelCheckResult { Success = true });
        });

        var vm = CreateViewModel(channels, runner, maxConcurrent: 2);

        var checkTask = vm.CheckAllNowCommand.ExecuteAsync(null);
        await firstStarted.Task.WaitAsync(TestWait.Timeout);

        vm.IsCheckingInProgress.Should().BeTrue();
        vm.CancelCheckAllCommand.CanExecute(null).Should().BeTrue();

        vm.CancelCheckAllCommand.Execute(null);

        await observedCancel.Task.WaitAsync(TestWait.Timeout);
        await checkTask.WaitAsync(TestWait.Timeout);

        vm.IsCheckingInProgress.Should().BeFalse();
        vm.IsCheckingSubscriptions.Should().BeFalse();
        vm.IsCancellingCheck.Should().BeFalse();
        runner.StartedCount.Should().BeLessThan(channels.Count, "cancelling Check All should not start remaining queued channels");
    }

    [Fact]
    public async Task FileScannerService_ScansSubdirectoriesInParallelAndMatchesAllVideos()
    {
        var dbPath = Path.Combine(_tempDir, "scan.db");
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;

        var root = Path.Combine(_tempDir, "library");
        Directory.CreateDirectory(root);

        await using (var setup = new MakeItOfflineDbContext(options))
        {
            await setup.Database.EnsureCreatedAsync();
            for (var i = 1; i <= 6; i++)
            {
                var sub = Path.Combine(root, $"Channel_{i}");
                Directory.CreateDirectory(sub);
                var vidId = $"dQw4w9WgXc{i}";
                await File.WriteAllBytesAsync(Path.Combine(sub, $"Episode {i} [{vidId}].mp4"), [1, 2, 3, 4]);
                setup.Videos.Add(new Video
                {
                    Title = $"Episode {i}",
                    Url = $"https://www.youtube.com/watch?v={vidId}",
                    Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued
                });
            }

            await setup.SaveChangesAsync();
        }

        await using var db = new MakeItOfflineDbContext(options);
        var scanner = new FileScannerService(db);
        var result = await scanner.ScanAndMatchFilesAsync([root], FileScanScope.All);

        result.Success.Should().BeTrue();
        result.MatchedVideos.Should().Be(6);
        result.MatchedById.Should().Be(6);
    }
}
