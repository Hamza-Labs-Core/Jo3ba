using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Moq;
using Xunit;

using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// Download Selected on the Subscriptions screen: checks the ticked channels and playlists and queues what each check
/// finds, like Tartube's Download for the channels marked for downloading.
/// </summary>
public class SubscriptionDownloadSelectedTests
{
    private readonly Mock<ISubscriptionService> _subscriptions = new();
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly FindingRunner _runner = new();

    /// <summary>Each check finds one new video, named after the channel or playlist.</summary>
    private sealed class FindingRunner : IChannelCheckRunner
    {
        public ConcurrentBag<int> Channels { get; } = new();
        public ConcurrentBag<int> Playlists { get; } = new();
        public Action? Checked { get; set; }

        public Task<ChannelCheckRun> CheckChannelAsync(int channelId, CheckTrigger trigger, LimitedRun run, CancellationToken cancellationToken)
        {
            if (!run.Downloads)
                run.CountFound();
            return CheckChannelAsync(channelId, trigger, cancellationToken);
        }

        private static ChannelCheckRun Found(string url)
        {
            var video = new Video { Url = url, Title = url };
            var operation = new OperationHistoryEntry { OperationType = OperationType.Check, Title = "Check" };
            operation.AddFoundVideos([video]);
            return new ChannelCheckRun(operation, new ChannelCheckResult { Success = true, NewVideos = [video] });
        }

        public Task<ChannelCheckRun> CheckChannelAsync(int channelId, CheckTrigger trigger) =>
            CheckChannelAsync(channelId, trigger, CancellationToken.None);

        public Task<ChannelCheckRun> CheckChannelAsync(int channelId, CheckTrigger trigger, CancellationToken cancellationToken)
        {
            Channels.Add(channelId);
            Checked?.Invoke();
            return Task.FromResult(Found($"https://www.youtube.com/watch?v=c{channelId}"));
        }

        public Task<ChannelCheckRun> CheckPlaylistAsync(int playlistId, CheckTrigger trigger) =>
            CheckPlaylistAsync(playlistId, trigger, CancellationToken.None);

        public Task<ChannelCheckRun> CheckPlaylistAsync(int playlistId, CheckTrigger trigger, CancellationToken cancellationToken)
        {
            Playlists.Add(playlistId);
            return Task.FromResult(Found($"https://www.youtube.com/watch?v=p{playlistId}"));
        }
    }

    private static Channel NewChannel(int id, bool ticked = true, bool dontCheck = false, bool dontDownload = false) => new()
    {
        Id = id,
        Name = $"Channel {id}",
        Url = $"https://www.youtube.com/@c{id}",
        IsSubscribed = true,
        DontCheck = dontCheck,
        DontDownload = dontDownload,
        IsCheckedForRun = ticked
    };

    private static Playlist NewPlaylist(int id, bool ticked = true) => new()
    {
        Id = id,
        Name = $"Playlist {id}",
        Url = $"https://www.youtube.com/playlist?list=p{id}",
        IsSubscribed = true,
        IsCheckedForRun = ticked
    };

    private SubscriptionsViewModel CreateViewModel(IReadOnlyList<Channel> channels, IReadOnlyList<Playlist> playlists, AppSettings? settings = null)
    {
        _subscriptions.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(channels);
        _subscriptions.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(playlists);
        _subscriptions.Setup(s => s.GetSubscriptionStatsAsync()).ReturnsAsync(new SubscriptionStats());
        // The view model's first load runs during construction (the mocks answer at once) and keeps only the ticks the
        // screen already had, so it unticks these rows: tick them again once they are on the screen, as a user would
        var ticked = channels.Where(c => c.IsCheckedForRun).Cast<object>()
            .Concat(playlists.Where(p => p.IsCheckedForRun)).ToList();
        settings ??= new AppSettings();
        var vm = new SubscriptionsViewModel(_subscriptions.Object, new BackgroundPollingService(_subscriptions.Object, settings), settings,
            checkRunner: _runner, queue: _queue.Object);
        vm.Channels.Clear();
        foreach (var channel in channels)
            vm.Channels.Add(channel);
        vm.Playlists.Clear();
        foreach (var playlist in playlists)
            vm.Playlists.Add(playlist);
        foreach (var channel in channels)
            channel.IsCheckedForRun = ticked.Contains(channel);
        foreach (var playlist in playlists)
            playlist.IsCheckedForRun = ticked.Contains(playlist);
        vm.SelectedCheckCount = ticked.Count;
        return vm;
    }

    [Fact]
    public async Task DownloadSelected_ChecksTheTickedOnes_AndQueuesWhatTheyFind()
    {
        var vm = CreateViewModel([NewChannel(1), NewChannel(2, ticked: false)], [NewPlaylist(3)]);

        await vm.DownloadSelectedCommand.ExecuteAsync(null);

        _runner.Channels.Should().Equal(1);
        _runner.Playlists.Should().Equal(3);
        _queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=c1", DownloadPriority.Normal), Times.Once);
        _queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=p3", DownloadPriority.Normal), Times.Once);
        _queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=c2", It.IsAny<DownloadPriority>(), It.IsAny<string?>()), Times.Never);
        _queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=c2", It.IsAny<DownloadPriority>()), Times.Never);
    }

    [Fact]
    public async Task DownloadSelected_CancelledDuringACheck_ShouldQueueNothing()
    {
        var vm = CreateViewModel([NewChannel(1)], []);
        _runner.Checked = () => vm.CancelCheckAllCommand.Execute(null);

        await vm.DownloadSelectedCommand.ExecuteAsync(null);

        _runner.Channels.Should().Equal(1);
        _queue.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>()), Times.Never);
    }

    [Fact]
    public async Task DownloadSelected_LeavesOutDontCheck_AndQueuesNothingForDontDownload()
    {
        var vm = CreateViewModel([NewChannel(1, dontCheck: true), NewChannel(2, dontDownload: true), NewChannel(3)], []);

        await vm.DownloadSelectedCommand.ExecuteAsync(null);

        _runner.Channels.Should().BeEquivalentTo([2, 3]);
        _queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=c2", It.IsAny<DownloadPriority>(), It.IsAny<string?>()), Times.Never);
        _queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=c2", It.IsAny<DownloadPriority>()), Times.Never);
        _queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=c3", DownloadPriority.Normal), Times.Once);
    }

    [Fact]
    public async Task CheckSelected_StillOnlyChecks()
    {
        var vm = CreateViewModel([NewChannel(1)], []);

        await vm.CheckSelectedCommand.ExecuteAsync(null);

        _runner.Channels.Should().Equal(1);
        _queue.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>()), Times.Never);
        _queue.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>()), Times.Never);
    }

    [Fact]
    public async Task DownloadSelected_WithLimits_QueuesEverythingAsOneBatchAndClosesIt()
    {
        var added = new List<string>();
        _queue.Setup(q => q.OpenBatchAsync(It.IsAny<BatchLimits>(), It.IsAny<DateTime>()))
            .ReturnsAsync((BatchLimits limits, DateTime started) => new DownloadBatch(limits, started));
        _queue.Setup(q => q.AddToBatchAsync(It.IsAny<DownloadBatch>(), It.IsAny<IReadOnlyList<PendingDownload>>()))
            .Returns((DownloadBatch batch, IReadOnlyList<PendingDownload> items) =>
            {
                added.AddRange(items.Select(i => i.Url));
                batch.Queued += items.Count;
                return Task.CompletedTask;
            });
        var vm = CreateViewModel([NewChannel(1), NewChannel(2)], [NewPlaylist(3)], new AppSettings { BatchStopAfterVideos = 2 });

        await vm.DownloadSelectedCommand.ExecuteAsync(null);

        added.Should().BeEquivalentTo("https://www.youtube.com/watch?v=c1", "https://www.youtube.com/watch?v=c2", "https://www.youtube.com/watch?v=p3");
        _queue.Verify(q => q.OpenBatchAsync(It.Is<BatchLimits>(l => l.MaxVideos == 2), It.IsAny<DateTime>()), Times.Once);
        _queue.Verify(q => q.CloseBatchAsync(It.IsAny<DownloadBatch>()), Times.Once);
    }

    [Fact]
    public async Task CheckSelected_WithLimits_StopsOnceTheChecksFoundThatManyVideos()
    {
        var settings = new AppSettings { BatchStopAfterVideos = 2, MaxConcurrentDownloads = 1 };
        var vm = CreateViewModel([NewChannel(1), NewChannel(2), NewChannel(3), NewChannel(4)], [], settings);

        await vm.CheckSelectedCommand.ExecuteAsync(null);

        _runner.Channels.Should().BeEquivalentTo([1, 2]);
    }

    [Fact]
    public async Task DownloadSelected_WithNothingTicked_DoesNothing()
    {
        var vm = CreateViewModel([NewChannel(1, ticked: false)], []);

        vm.CanCheckSelected.Should().BeFalse();
        await vm.DownloadSelectedCommand.ExecuteAsync(null);

        _runner.Channels.Should().BeEmpty();
    }
}
