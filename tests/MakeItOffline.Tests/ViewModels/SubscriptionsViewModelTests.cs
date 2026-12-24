using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;
using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// The + Add dialog: one address as before, several addresses (one per line) added at once with a result.
/// </summary>
public class SubscriptionsViewModelTests
{
    private readonly Mock<ISubscriptionService> _service = new();
    private readonly SubscriptionsViewModel _viewModel;

    public SubscriptionsViewModelTests()
    {
        _service.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(Array.Empty<Channel>());
        _service.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(Array.Empty<Playlist>());
        _service.Setup(s => s.GetSubscriptionStatsAsync()).ReturnsAsync(new SubscriptionStats());
        var settings = new AppSettings();
        _viewModel = new SubscriptionsViewModel(_service.Object, new BackgroundPollingService(_service.Object, settings), settings);
    }

    [Fact]
    public async Task LibraryMenu_UsesClickedSubscriptionForEditorsAndUnsubscribe()
    {
        var channel = new Channel { Id = 8, Name = "Channel", Url = "channel", IsSubscribed = true };
        var playlist = new Playlist { Id = 8, Name = "Playlist", Url = "playlist", IsSubscribed = true };
        _viewModel.Channels.Add(channel);
        _viewModel.Playlists.Add(playlist);
        _service.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync([channel]);
        var opened = 0;
        var reloads = 0;
        var actions = new LibrarySubscriptionActions(_viewModel, () => opened++,
            () => { reloads++; return Task.CompletedTask; }, () => Task.CompletedTask);
        var entry = new LibrarySidebarItem(new Playlist { Id = 8, Name = "Detached", Url = "playlist", IsSubscribed = true });

        await actions.EditRoute.ExecuteAsync(entry);
        opened.Should().Be(1);
        _viewModel.SelectedTabIndex.Should().Be(SubscriptionsViewModel.PlaylistsTab);
        _viewModel.EditingVpnRouteOf.Should().BeSameAs(playlist);
        _viewModel.CancelEditVpnRouteCommand.Execute(null);

        await actions.Unsubscribe.ExecuteAsync(entry);
        _service.Verify(s => s.UnsubscribeFromPlaylistAsync(8), Times.Once);
        _viewModel.Playlists.Should().BeEmpty();
        _viewModel.Channels.Should().ContainSingle().Which.Should().BeSameAs(channel);
        reloads.Should().Be(1);
    }

    [Fact]
    public async Task LibraryMenu_DetailsOpenOverTheLibraryAndClosingStaysThere()
    {
        // Details used to switch to Subscriptions, where the panel lived, so closing it left the person there
        var channel = new Channel { Id = 4, Name = "Channel", Url = "https://www.youtube.com/@channel", IsSubscribed = true };
        _viewModel.Channels.Add(channel);
        _viewModel.SelectedTabIndex = SubscriptionsViewModel.PlaylistsTab;
        _service.Setup(s => s.GetChannelStatisticsAsync(4)).ReturnsAsync(new ChannelStatistics { TotalVideos = 2 });
        _service.Setup(s => s.GetChannelVideosAsync(4, It.IsAny<int>())).ReturnsAsync(Array.Empty<Video>());
        var opened = 0;
        var actions = new LibrarySubscriptionActions(_viewModel, () => opened++,
            () => Task.CompletedTask, () => Task.CompletedTask);

        await actions.Details.ExecuteAsync(new LibrarySidebarItem(new Channel { Id = 4, Name = "Detached", Url = "x" }));

        actions.Subscriptions.Should().BeSameAs(_viewModel, "the Library shows the same details panel");
        opened.Should().Be(0, "the details open where the person is, so closing returns there");
        _viewModel.IsChannelDetailsOpen.Should().BeTrue();
        _viewModel.DetailsChannel.Should().BeSameAs(channel);
        _viewModel.SelectedTabIndex.Should().Be(SubscriptionsViewModel.PlaylistsTab, "the Subscriptions screen is left as it was");

        _viewModel.CloseChannelDetailsCommand.Execute(null);
        _viewModel.IsChannelDetailsOpen.Should().BeFalse();
        opened.Should().Be(0);
    }

    [Fact]
    public async Task ChannelDetails_ViewInLibraryClosesTheDetailsFirst()
    {
        // The Library shows the same panel, so it must not stay open over the videos it leads to
        var channel = new Channel { Id = 6, Name = "Channel", Url = "https://www.youtube.com/@six", IsSubscribed = true };
        _service.Setup(s => s.GetChannelStatisticsAsync(6)).ReturnsAsync(new ChannelStatistics());
        _service.Setup(s => s.GetChannelVideosAsync(6, It.IsAny<int>())).ReturnsAsync(Array.Empty<Video>());
        await _viewModel.ShowChannelDetailsCommand.ExecuteAsync(channel);
        bool? openWhenNavigating = null;
        _viewModel.NavigateToChannelVideos += (id, _) => openWhenNavigating = _viewModel.IsChannelDetailsOpen;

        _viewModel.ViewChannelVideosCommand.Execute(channel);

        openWhenNavigating.Should().BeFalse();
        _viewModel.DetailsChannel.Should().BeNull();
    }

    [Fact]
    public async Task ChannelDetails_CopyTextCopiesTheUrlAndFolder()
    {
        var copied = new List<string?>();
        _viewModel.CopyTextAsync = text =>
        {
            copied.Add(text);
            return Task.FromResult(true);
        };

        await _viewModel.CopyDetailsTextCommand.ExecuteAsync(@"C:\Videos\Channel");
        await _viewModel.CopyDetailsTextCommand.ExecuteAsync("  ");

        copied.Should().Equal(@"C:\Videos\Channel");
    }

    [Fact]
    public async Task LibraryMenu_CanSubscribeAndToggleAutoDownloadForAChannel()
    {
        var channel = new Channel { Id = 5, Name = "Channel", Url = "channel", VpnRoute = "West" };
        var actions = new LibrarySubscriptionActions(_viewModel, () => { },
            () => Task.CompletedTask, () => Task.CompletedTask);
        var entry = new LibrarySidebarItem(channel);
        await actions.Subscribe.ExecuteAsync(entry);
        _service.Verify(s => s.SubscribeToChannelAsync("channel", false, "West"), Times.Once);
        _viewModel.SelectedTabIndex.Should().Be(SubscriptionsViewModel.ChannelsTab);

        await actions.ToggleAutoDownload.ExecuteAsync(entry);
        _service.Verify(s => s.UpdateChannelSettingsAsync(5, true), Times.Once);
    }

    [Fact]
    public void DownloadEnded_RefreshesCountsAndKeepsSelection()
    {
        var count = 1;
        _service.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(() =>
            new[] { new Channel { Id = 5, Name = "A", Url = "a", PendingDownloadCount = count } });
        _service.Setup(s => s.GetSubscriptionStatsAsync()).ReturnsAsync(() => new SubscriptionStats { TotalPendingDownloads = count });
        var queue = new Mock<IDownloadQueueManager>();
        var settings = new AppSettings();
        var vm = new SubscriptionsViewModel(_service.Object, new BackgroundPollingService(_service.Object, settings),
            settings, queue: queue.Object);
        vm.Channels.Single().IsCheckedForRun = true;
        vm.Stats!.TotalPendingDownloads.Should().Be(1);
        count = 0;
        queue.Raise(q => q.DownloadEnded += null, queue.Object, new DownloadItem());
        vm.Channels.Single().HasPendingDownloads.Should().BeFalse();
        vm.Channels.Single().IsCheckedForRun.Should().BeTrue();
        vm.Stats.TotalPendingDownloads.Should().Be(0);
    }

    [Theory]
    [InlineData("channel", 1, null)]
    [InlineData("playlist", null, 1)]
    [InlineData("all", null, null)]
    public async Task DownloadPending_UsesScopeRouteAndProfile(string scope, int? channelId, int? playlistId)
    {
        var queue = new Mock<IDownloadQueueManager>();
        var settings = new AppSettings();
        var vm = new SubscriptionsViewModel(_service.Object, new BackgroundPollingService(_service.Object, settings),
            settings, queue: queue.Object);
        _service.Setup(s => s.GetPendingDownloadsAsync(channelId, playlistId))
            .ReturnsAsync(new[] { new PendingDownload("video", "West", 7) });
        object? row = scope switch
        {
            "channel" => new Channel { Id = 1, Name = "A", Url = "a" },
            "playlist" => new Playlist { Id = 1, Name = "B", Url = "b" },
            _ => null
        };
        await vm.DownloadPendingCommand.ExecuteAsync(row);
        queue.Verify(q => q.AddToQueueAsync("video", DownloadPriority.Normal, "West", 7), Times.Once);
        settings.BatchStopAfterVideos = 4;
        queue.Setup(q => q.AddBatchToQueueAsync(It.IsAny<IReadOnlyList<PendingDownload>>(), It.IsAny<BatchLimits>()))
            .ReturnsAsync(new DownloadBatch(BatchLimits.FromSettings(settings), DateTime.UtcNow) { Queued = 1 });
        await vm.DownloadPendingCommand.ExecuteAsync(row);
        queue.Verify(q => q.AddBatchToQueueAsync(It.Is<IReadOnlyList<PendingDownload>>(items => items.Single().ProfileId == 7),
            It.Is<BatchLimits>(limits => limits.MaxVideos == 4)), Times.Once);
    }

    [Fact]
    public async Task CheckProfiles_PersistBothTypes_ApplyExactSelectionAndRunOnlyThoseRows()
    {
        _service.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(() =>
            new[] { new Channel { Id = 1, Name = "A", Url = "a" }, new Channel { Id = 2, Name = "B", Url = "b" } });
        _service.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(() =>
            new[] { new Playlist { Id = 2, Name = "P", Url = "p" } });
        var runner = new Mock<IChannelCheckRunner>();
        var run = new ChannelCheckRun(new OperationHistoryEntry(), new ChannelCheckResult());
        runner.Setup(r => r.CheckChannelAsync(1, CheckTrigger.User, It.IsAny<CancellationToken>())).ReturnsAsync(run);
        runner.Setup(r => r.CheckPlaylistAsync(2, CheckTrigger.User, It.IsAny<CancellationToken>())).ReturnsAsync(run);
        var storage = new Mock<ISettingsService>();
        SubscriptionsViewModel Create(AppSettings settings) => new(_service.Object,
            new BackgroundPollingService(_service.Object, settings), settings, runner.Object, settingsService: storage.Object);
        var settings = new AppSettings();
        var vm = Create(settings);
        vm.SelectAllCommand.Execute(null);
        vm.SelectedCheckCount.Should().Be(3);
        vm.Channels[1].IsCheckedForRun = false;
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedCheckCount.Should().Be(2);
        vm.CheckProfileName = " Daily ";
        await vm.SaveCheckProfileCommand.ExecuteAsync(null);
        storage.Verify(s => s.SaveSettingsAsync(settings), Times.Once);
        var loaded = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(settings))!;
        vm = Create(loaded);
        vm.SelectedCheckProfile = vm.CheckProfiles.Single();
        vm.SelectedCheckProfile.Name.Should().Be("Daily");
        vm.SelectedCheckCount.Should().Be(2);
        await vm.CheckSelectedCommand.ExecuteAsync(null);
        vm.SelectNoneCommand.Execute(null);
        vm.SelectedCheckCount.Should().Be(0);
        await vm.CheckProfileCommand.ExecuteAsync(null);
        runner.Verify(r => r.CheckChannelAsync(1, CheckTrigger.User, It.IsAny<CancellationToken>()), Times.Exactly(2));
        runner.Verify(r => r.CheckPlaylistAsync(2, CheckTrigger.User, It.IsAny<CancellationToken>()), Times.Exactly(2));
        runner.VerifyNoOtherCalls();
        await vm.DeleteCheckProfileCommand.ExecuteAsync(null);
        loaded.SubscriptionCheckProfiles.Should().BeEmpty();
        storage.Verify(s => s.SaveSettingsAsync(loaded), Times.Once);
    }

    [Fact]
    public async Task CheckProfile_EdgeCases_ShouldGuardConcurrentChecksAndDeletedIdsAndDuplicates()
    {
        _service.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync([new Channel { Id = 1, Name = "A", Url = "a" }]);
        _service.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync([]);
        var runner = new Mock<IChannelCheckRunner>();
        var settings = new AppSettings();
        var storage = new Mock<ISettingsService>();
        var vm = new SubscriptionsViewModel(_service.Object, new BackgroundPollingService(_service.Object, settings),
            settings, runner.Object, settingsService: storage.Object);

        // Blank name or 0 selected rejected without persisting
        vm.CheckProfileName = "   ";
        await vm.SaveCheckProfileCommand.ExecuteAsync(null);
        vm.CheckProfiles.Should().BeEmpty();

        // Save valid profile then reject case-insensitive duplicate
        vm.SelectAllCommand.Execute(null);
        vm.CheckProfileName = "Morning";
        await vm.SaveCheckProfileCommand.ExecuteAsync(null);
        vm.CheckProfiles.Should().ContainSingle();

        vm.CheckProfileName = "morning";
        await vm.SaveCheckProfileCommand.ExecuteAsync(null);
        vm.CheckProfiles.Should().ContainSingle();

        // Profile with only deleted/missing IDs should complete immediately without blocking or calling runner
        var stale = new SubscriptionCheckProfile(Guid.NewGuid(), "Stale", [999], [888]);
        vm.CheckProfiles.Add(stale);
        vm.SelectedCheckProfile = stale;
        vm.SelectedCheckCount.Should().Be(0);
        // A check that waited for subscriptions that are gone would never end: the wait fails the test instead
        await TestWait.ForAsync(vm.CheckProfileCommand.ExecuteAsync(null));
        runner.VerifyNoOtherCalls();

        // Concurrent check guard prevents clobbering current selection
        vm.SelectAllCommand.Execute(null);
        vm.SelectedCheckCount.Should().Be(1);
        vm.IsCheckingSubscriptions = true;
        vm.CanCheckSelected.Should().BeFalse();
        vm.CanCheckProfile.Should().BeFalse();
        await vm.CheckProfileCommand.ExecuteAsync(null);
        vm.SelectedCheckCount.Should().Be(1, "active check guard must prevent clobbering selection");
        runner.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DownloadPending_WhenItemsAlreadyQueued_ShouldSkipDuplicatesAndReportAccurateCount()
    {
        var queue = new Mock<IDownloadQueueManager>();
        queue.SetupGet(q => q.QueueItems).Returns(
        [
            new DownloadItem { Url = "https://youtu.be/already", Status = MakeItOffline.Avalonia.Models.DownloadStatus.Queued }
        ]);
        var settings = new AppSettings();
        var vm = new SubscriptionsViewModel(_service.Object, new BackgroundPollingService(_service.Object, settings),
            settings, queue: queue.Object);
        _service.Setup(s => s.GetPendingDownloadsAsync(null, null))
            .ReturnsAsync([
                new PendingDownload("https://youtu.be/already", null, null),
                new PendingDownload("https://youtu.be/fresh", "West", 3)
            ]);

        await vm.DownloadPendingCommand.ExecuteAsync(null);

        queue.Verify(q => q.AddToQueueAsync("https://youtu.be/fresh", DownloadPriority.Normal, "West", 3), Times.Once);
        queue.Verify(q => q.AddToQueueAsync("https://youtu.be/already", It.IsAny<DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>()), Times.Never);
        vm.CheckStatusMessage.Should().Contain("Queued 1 of 2");
        vm.CheckStatusMessage.Should().Contain("1 already in queue");
    }

    [Fact]
    public async Task CheckStatus_ShownLater_ShouldNotBeHiddenByAnEarlierMessagesTimer()
    {
        // An unsubscribe's short message, then an export's longer one: the first timer used to hide the export's result
        var first = _viewModel.ShowCheckStatusAsync("Unsubscribed", 20);
        var second = _viewModel.ShowCheckStatusAsync("Exported \"Channel\"", 60_000);

        await first;

        _viewModel.IsCheckStatusVisible.Should().BeTrue("the later message has its own time");
        _viewModel.CheckStatusMessage.Should().Be("Exported \"Channel\"");
        second.IsCompleted.Should().BeFalse();
    }

    [Fact]
    public async Task CheckStatus_ShouldHideWhenItsTimeIsUp()
    {
        await _viewModel.ShowCheckStatusAsync("Unsubscribed", 20);

        _viewModel.IsCheckStatusVisible.Should().BeFalse();
    }

    [Fact]
    public async Task OneUrl_ShouldSubscribeAsBefore()
    {
        _service.Setup(s => s.SubscribeToChannelAsync("https://www.youtube.com/@one", true, VpnRoutes.Default))
            .ReturnsAsync(new Channel { Id = 1, Url = "https://www.youtube.com/@one", Name = "Loading..." });
        _viewModel.ShowAddSubscriptionDialogCommand.Execute(null);
        _viewModel.NewSubscriptionUrl = "  https://www.youtube.com/@one  ";
        _viewModel.NewSubscriptionAutoDownload = true;

        await _viewModel.AddSubscriptionCommand.ExecuteAsync(null);

        _service.Verify(s => s.SubscribeToChannelAsync("https://www.youtube.com/@one", true, VpnRoutes.Default), Times.Once);
        _service.Verify(s => s.AddManyAsync(It.IsAny<IReadOnlyList<SubscriptionCandidate>>(), It.IsAny<bool>(), It.IsAny<string?>(),
            It.IsAny<IProgress<int>?>(), It.IsAny<CancellationToken>()), Times.Never);
        _viewModel.IsAddSubscriptionDialogOpen.Should().BeFalse();
        _viewModel.HasAddResult.Should().BeFalse();
    }

    [Fact]
    public async Task OnePlaylistUrl_ShouldSubscribeToThePlaylistAndShowItsTab()
    {
        _service.Setup(s => s.SubscribeToPlaylistAsync(It.IsAny<string>(), false, It.IsAny<string?>()))
            .ReturnsAsync(new Playlist { Id = 1, Url = "u", Name = "Loading..." });
        _viewModel.ShowAddSubscriptionDialogCommand.Execute(null);
        _viewModel.NewSubscriptionUrl = "https://www.youtube.com/playlist?list=PL1\n\n";

        await _viewModel.AddSubscriptionCommand.ExecuteAsync(null);

        _service.Verify(s => s.SubscribeToPlaylistAsync("https://www.youtube.com/playlist?list=PL1", false, VpnRoutes.Default), Times.Once);
        _viewModel.ActiveTab.Should().Be("Playlists");
    }

    [Fact]
    public async Task SeveralUrls_ShouldBeAddedAtOnceAndShowWhatHappened()
    {
        IReadOnlyList<SubscriptionCandidate>? added = null;
        _service.Setup(s => s.AddManyAsync(It.IsAny<IReadOnlyList<SubscriptionCandidate>>(), true, "West",
                It.IsAny<IProgress<int>?>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<SubscriptionCandidate>, bool, string?, IProgress<int>?, CancellationToken>((c, _, _, _, _) => added = c)
            .ReturnsAsync((IReadOnlyList<SubscriptionCandidate> c, bool _, string? _, IProgress<int>? _, CancellationToken _) =>
                new AddManyResult([
                    new AddManyLine(c[0], AddOutcome.Added, "Added channel A"),
                    new AddManyLine(c[1], AddOutcome.AlreadySubscribed, "Already subscribed: B"),
                    new AddManyLine(c[2], AddOutcome.Invalid, "Not a valid URL: nonsense")
                ], false));
        _viewModel.ShowAddSubscriptionDialogCommand.Execute(null);
        _viewModel.NewSubscriptionUrl = "https://www.youtube.com/@a\r\nhttps://www.youtube.com/@b\nnonsense";
        _viewModel.NewSubscriptionAutoDownload = true;
        _viewModel.SelectedVpnRoute = "West";

        await _viewModel.AddSubscriptionCommand.ExecuteAsync(null);

        added!.Select(c => c.Url).Should().Equal("https://www.youtube.com/@a", "https://www.youtube.com/@b", "nonsense");
        _service.Verify(s => s.SubscribeToChannelAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string?>()), Times.Never);
        _viewModel.IsAddSubscriptionDialogOpen.Should().BeTrue("the result is shown in the dialog");
        _viewModel.HasAddResult.Should().BeTrue();
        _viewModel.CanAddSubscription.Should().BeFalse();
        _viewModel.AddResultSummary.Should().Be("1 added, 1 already subscribed, 1 not a valid URL");
        _viewModel.AddResultDetails.Should().Contain("Already subscribed: B").And.Contain("Not a valid URL: nonsense");
        _viewModel.AddResultText.Should().StartWith("1 added").And.Contain("Added channel A");

        _viewModel.CloseAddSubscriptionDialogCommand.Execute(null);
        _viewModel.ShowAddSubscriptionDialogCommand.Execute(null);
        _viewModel.HasAddResult.Should().BeFalse("a new dialog starts empty");
    }

    [Fact]
    public async Task SeveralUrls_WhenAddingFails_ShouldShowWhy()
    {
        _service.Setup(s => s.AddManyAsync(It.IsAny<IReadOnlyList<SubscriptionCandidate>>(), It.IsAny<bool>(), It.IsAny<string?>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database is locked"));
        _viewModel.ShowAddSubscriptionDialogCommand.Execute(null);
        _viewModel.NewSubscriptionUrl = "https://www.youtube.com/@a\nhttps://www.youtube.com/@b";

        await _viewModel.AddSubscriptionCommand.ExecuteAsync(null);

        _viewModel.AddResultSummary.Should().Contain("database is locked");
        _viewModel.HasAddResult.Should().BeTrue();
    }

    // ===== DL58: Custom download… of a channel, a playlist or the ticked ones =====

    [Fact]
    public void StartCustomDownload_ShouldAskForTheChooserWithTheChannelOrPlaylist()
    {
        var asked = new List<(CustomDownloadTargets Targets, string Name)>();
        _viewModel.CustomDownloadRequested += (targets, name) => asked.Add((targets, name));

        _viewModel.StartCustomDownloadCommand.Execute(new Channel { Id = 3, Name = "Three", Url = "c3" });
        _viewModel.StartCustomDownloadCommand.Execute(new Playlist { Id = 5, Name = "Five", Url = "p5" });
        _viewModel.StartCustomDownloadCommand.Execute("not a subscription");

        asked.Should().HaveCount(2);
        asked[0].Targets.ChannelIds.Should().Equal(3);
        asked[0].Name.Should().Be("Three");
        asked[1].Targets.PlaylistIds.Should().Equal(5);
    }

    [Fact]
    public void StartCustomDownloadForAll_ShouldAskForTheChooserWithAllSubscriptions_WithoutTicks()
    {
        var asked = new List<(CustomDownloadTargets Targets, string Name)>();
        _viewModel.CustomDownloadRequested += (targets, name) => asked.Add((targets, name));

        _viewModel.StartCustomDownloadForAllCommand.Execute(null);

        asked.Should().Equal((CustomDownloadTargets.All, "All channels and playlists"));
    }

    [Fact]
    public void StartCustomDownloadForSelected_ShouldTakeTheTickedOnes_AndNothingWhenNoneIsTicked()
    {
        var asked = new List<CustomDownloadTargets>();
        _viewModel.CustomDownloadRequested += (targets, _) => asked.Add(targets);
        var ticked = new Channel { Id = 1, Name = "Ticked", Url = "c1", IsCheckedForRun = true };
        _viewModel.Channels.Add(ticked);
        _viewModel.Channels.Add(new Channel { Id = 2, Name = "Not ticked", Url = "c2" });
        _viewModel.Playlists.Add(new Playlist { Id = 7, Name = "Ticked list", Url = "p7", IsCheckedForRun = true });

        _viewModel.StartCustomDownloadForSelectedCommand.Execute(null);
        ticked.IsCheckedForRun = false;
        _viewModel.Playlists[0].IsCheckedForRun = false;
        _viewModel.StartCustomDownloadForSelectedCommand.Execute(null);

        asked.Should().ContainSingle();
        asked[0].ChannelIds.Should().Equal(1);
        asked[0].PlaylistIds.Should().Equal(7);
    }
}
