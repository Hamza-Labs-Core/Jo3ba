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

/// <summary>The "Don't check" and "Don't download" switches on the Subscriptions screen.</summary>
public class SubscriptionSwitchesViewModelTests
{
    private readonly Mock<ISubscriptionService> _subscriptions = new();
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly RecordingRunner _runner = new();

    private sealed class RecordingRunner : IChannelCheckRunner
    {
        public ConcurrentBag<int> Channels { get; } = new();
        public ConcurrentBag<int> Playlists { get; } = new();
        public ConcurrentBag<CheckTrigger> Triggers { get; } = new();

        private static ChannelCheckRun Done() => new(
            new OperationHistoryEntry { OperationType = OperationType.Check, Title = "Check" },
            new ChannelCheckResult { Success = true });

        public Task<ChannelCheckRun> CheckChannelAsync(int channelId, CheckTrigger trigger) =>
            CheckChannelAsync(channelId, trigger, CancellationToken.None);

        public Task<ChannelCheckRun> CheckChannelAsync(int channelId, CheckTrigger trigger, CancellationToken cancellationToken)
        {
            Channels.Add(channelId);
            Triggers.Add(trigger);
            return Task.FromResult(Done());
        }

        public Task<ChannelCheckRun> CheckPlaylistAsync(int playlistId, CheckTrigger trigger) =>
            CheckPlaylistAsync(playlistId, trigger, CancellationToken.None);

        public Task<ChannelCheckRun> CheckPlaylistAsync(int playlistId, CheckTrigger trigger, CancellationToken cancellationToken)
        {
            Playlists.Add(playlistId);
            return Task.FromResult(Done());
        }
    }

    private static Channel NewChannel(int id, bool dontCheck = false, bool dontDownload = false) => new()
    {
        Id = id,
        Name = $"Channel {id}",
        Url = $"https://www.youtube.com/@c{id}",
        IsSubscribed = true,
        DontCheck = dontCheck,
        DontDownload = dontDownload
    };

    private static Playlist NewPlaylist(int id, bool dontCheck = false) => new()
    {
        Id = id,
        Name = $"Playlist {id}",
        Url = $"https://www.youtube.com/playlist?list=p{id}",
        IsSubscribed = true,
        DontCheck = dontCheck
    };

    private SubscriptionsViewModel CreateViewModel(IReadOnlyList<Channel> channels, IReadOnlyList<Playlist> playlists)
    {
        _subscriptions.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(channels);
        _subscriptions.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(playlists);
        _subscriptions.Setup(s => s.GetSubscriptionStatsAsync()).ReturnsAsync(new SubscriptionStats());
        var settings = new AppSettings();
        var vm = new SubscriptionsViewModel(_subscriptions.Object, new BackgroundPollingService(_subscriptions.Object, settings), settings,
            checkRunner: _runner, queue: _queue.Object);
        vm.Channels.Clear();
        foreach (var channel in channels)
            vm.Channels.Add(channel);
        vm.Playlists.Clear();
        foreach (var playlist in playlists)
            vm.Playlists.Add(playlist);
        return vm;
    }

    [Fact]
    public async Task CheckAll_ShouldLeaveOutDontCheckSubscriptions()
    {
        var vm = CreateViewModel([NewChannel(1, dontCheck: true), NewChannel(2)], [NewPlaylist(3, dontCheck: true), NewPlaylist(4)]);

        await vm.CheckAllNowCommand.ExecuteAsync(null);

        _runner.Channels.Should().Equal(2);
        _runner.Playlists.Should().Equal(4);
    }

    [Fact]
    public async Task CheckSelected_ShouldLeaveOutDontCheckSubscriptions()
    {
        var vm = CreateViewModel([NewChannel(1, dontCheck: true), NewChannel(2)], []);
        vm.Channels[0].IsCheckedForRun = true;
        vm.Channels[1].IsCheckedForRun = true;
        vm.SelectedCheckCount = 2;

        await vm.CheckSelectedCommand.ExecuteAsync(null);

        _runner.Channels.Should().Equal(2);
    }

    [Fact]
    public async Task CheckAll_WhenEverySubscriptionHasDontCheck_ShouldCheckNothing()
    {
        var vm = CreateViewModel([NewChannel(1, dontCheck: true)], [NewPlaylist(2, dontCheck: true)]);

        await vm.CheckAllNowCommand.ExecuteAsync(null);

        _runner.Channels.Should().BeEmpty();
        _runner.Playlists.Should().BeEmpty();
        vm.IsCheckingInProgress.Should().BeFalse();
    }

    [Fact]
    public async Task CheckChannel_WithDontCheck_ShouldStillRunItsOwnCheck()
    {
        var channel = NewChannel(1, dontCheck: true);
        var vm = CreateViewModel([channel], []);

        await vm.CheckChannelForVideosCommand.ExecuteAsync(channel);

        _runner.Channels.Should().Equal(1);
    }

    [Fact]
    public async Task ToggleChannelSwitches_ShouldSaveAndShowThem()
    {
        var channel = NewChannel(1);
        var vm = CreateViewModel([channel], []);

        await vm.ToggleChannelDontCheckCommand.ExecuteAsync(channel);
        await vm.ToggleChannelDontDownloadCommand.ExecuteAsync(channel);

        channel.DontCheck.Should().BeTrue();
        channel.DontDownload.Should().BeTrue();
        channel.DontCheckMenuHeader.Should().Be("Allow checks");
        channel.DontDownloadMenuHeader.Should().Be("Allow downloads");
        channel.IsSubscribed.Should().BeTrue();
        _subscriptions.Verify(s => s.SetChannelSwitchesAsync(1, true, false), Times.Once);
        _subscriptions.Verify(s => s.SetChannelSwitchesAsync(1, true, true), Times.Once);
    }

    [Fact]
    public async Task TogglePlaylistDontCheck_ShouldSaveAndShowIt()
    {
        var playlist = NewPlaylist(4);
        var vm = CreateViewModel([], [playlist]);

        await vm.TogglePlaylistDontCheckCommand.ExecuteAsync(playlist);
        await vm.TogglePlaylistDontDownloadCommand.ExecuteAsync(playlist);
        await vm.TogglePlaylistDontCheckCommand.ExecuteAsync(playlist);

        playlist.DontCheck.Should().BeFalse();
        playlist.DontDownload.Should().BeTrue();
        _subscriptions.Verify(s => s.SetPlaylistSwitchesAsync(4, false, true), Times.Once);
    }

    [Fact]
    public async Task ToggleAlwaysSimulate_ShouldSaveAndShowIt()
    {
        var channel = NewChannel(1);
        var playlist = NewPlaylist(4);
        var vm = CreateViewModel([channel], [playlist]);

        await vm.ToggleChannelAlwaysSimulateCommand.ExecuteAsync(channel);
        await vm.TogglePlaylistAlwaysSimulateCommand.ExecuteAsync(playlist);
        await vm.TogglePlaylistAlwaysSimulateCommand.ExecuteAsync(playlist);

        channel.AlwaysSimulate.Should().BeTrue();
        channel.AlwaysSimulateMenuHeader.Should().Be("Stop simulating");
        playlist.AlwaysSimulate.Should().BeFalse();
        playlist.AlwaysSimulateMenuHeader.Should().Be("Always simulate");
        _subscriptions.Verify(s => s.SetChannelAlwaysSimulateAsync(1, true), Times.Once);
        _subscriptions.Verify(s => s.SetPlaylistAlwaysSimulateAsync(4, true), Times.Once);
        _subscriptions.Verify(s => s.SetPlaylistAlwaysSimulateAsync(4, false), Times.Once);
    }

    [Fact]
    public async Task ToggleDontAddVideos_ShouldSaveAndShowIt()
    {
        var channel = NewChannel(1, dontDownload: true);
        var playlist = NewPlaylist(4);
        var vm = CreateViewModel([channel], [playlist]);

        await vm.ToggleChannelDontAddVideosCommand.ExecuteAsync(channel);
        await vm.TogglePlaylistDontAddVideosCommand.ExecuteAsync(playlist);
        await vm.TogglePlaylistDontAddVideosCommand.ExecuteAsync(playlist);

        channel.DontAddVideos.Should().BeTrue();
        channel.DontDownload.Should().BeFalse();
        playlist.DontAddVideos.Should().BeFalse();
        _subscriptions.Verify(s => s.SetChannelDontAddVideosAsync(1, true), Times.Once);
        _subscriptions.Verify(s => s.SetPlaylistDontAddVideosAsync(4, true), Times.Once);
        _subscriptions.Verify(s => s.SetPlaylistDontAddVideosAsync(4, false), Times.Once);
    }

    [Fact]
    public async Task ChannelThatAddsNoVideos_ShouldBeLeftOutOfCheckAll_AndListedByDownloads()
    {
        var channel = NewChannel(1);
        channel.DontAddVideos = true;
        var vm = CreateViewModel([channel, NewChannel(2)], []);
        _subscriptions.Setup(s => s.GetPendingDownloadsAsync(1, null)).ReturnsAsync([]);

        await vm.CheckAllNowCommand.ExecuteAsync(null);
        _runner.Channels.Should().Equal(2);

        await vm.DownloadPendingCommand.ExecuteAsync(channel);
        _runner.Channels.Should().BeEquivalentTo([2, 1]);
        _runner.Triggers.Should().BeEquivalentTo([CheckTrigger.User, CheckTrigger.UserDownload]);
    }

    [Fact]
    public async Task CheckAll_ShouldCheckAChannelThatAddsNoVideos_WhenARuleDownloadsFromIt()
    {
        var (ruled, other) = (NewChannel(1), NewChannel(2));
        ruled.DontAddVideos = other.DontAddVideos = true;
        var playlist = NewPlaylist(4);
        playlist.DontAddVideos = true;
        var vm = CreateViewModel([ruled, other], [playlist, NewPlaylist(5)]);
        _subscriptions.Setup(s => s.RuleDownloadsFromAsync(1, null)).ReturnsAsync(true);

        await vm.CheckAllNowCommand.ExecuteAsync(null);

        _runner.Channels.Should().Equal(1);
        _runner.Playlists.Should().Equal(5);
    }

    [Fact]
    public async Task ToggleChannelDontCheck_WhenSavingFails_ShouldLeaveItAsItWas()
    {
        var channel = NewChannel(1);
        var vm = CreateViewModel([channel], []);
        _subscriptions.Setup(s => s.SetChannelSwitchesAsync(1, true, false)).ThrowsAsync(new System.InvalidOperationException("Channel not found: ID 1"));

        await vm.ToggleChannelDontCheckCommand.ExecuteAsync(channel);

        channel.DontCheck.Should().BeFalse();
    }

    [Fact]
    public async Task DownloadPending_OfADontDownloadRow_ShouldQueueNothing()
    {
        var channel = NewChannel(1, dontDownload: true);
        var vm = CreateViewModel([channel], []);

        await vm.DownloadPendingCommand.ExecuteAsync(channel);

        _subscriptions.Verify(s => s.GetPendingDownloadsAsync(It.IsAny<int?>(), It.IsAny<int?>()), Times.Never);
        _queue.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public void Checkable_ShouldKeepOnlyThoseWithoutDontCheck()
    {
        var logger = new Mock<ILoggerService>();

        var kept = SubscriptionSwitches.Checkable([NewChannel(1, dontCheck: true), NewChannel(2)], "Test", logger.Object);

        kept.Select(c => c.Id).Should().Equal(2);
        logger.Verify(l => l.LogInformation(It.Is<string>(m => m.Contains("Don't check is on")), It.IsAny<object[]>()), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARemovedRow_ShouldNotComeBack_WhenTheRowsWereReadAgainMeanwhile(bool stillReading)
    {
        var vm = CreateViewModel([], [NewPlaylist(1)]);
        await vm.RefreshCommand.ExecuteAsync(null);
        var picked = vm.Playlists.Single();
        var removed = false;
        var reading = new TaskCompletionSource<IEnumerable<Playlist>>();
        _subscriptions.Setup(s => s.GetAllPlaylistSubscriptionsAsync())
            .Returns(() => removed ? Task.FromResult<IEnumerable<Playlist>>([]) : reading.Task);
        _subscriptions.Setup(s => s.UnsubscribeFromPlaylistAsync(1)).Callback(() => removed = true).Returns(Task.CompletedTask);

        // A download that ends reads the rows again, as other objects
        var refresh = vm.RefreshCommand.ExecuteAsync(null);
        if (!stillReading)
        {
            reading.SetResult([NewPlaylist(1)]);
            await refresh;
        }
        await vm.UnsubscribePlaylistCommand.ExecuteAsync(picked);
        reading.TrySetResult([NewPlaylist(1)]);
        await refresh;

        vm.FilteredPlaylists.Should().BeEmpty();
    }
}
