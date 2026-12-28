using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Moq;
using Xunit;

using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;

namespace MakeItOffline.Tests.Services;

public class ChannelCheckRunnerTests
{
    private readonly Mock<ISubscriptionService> _subscriptions = new();
    private readonly FakeHistory _history = new();
    private readonly List<FakeTerminal> _terminals = new();
    private readonly ChannelCheckRunner _runner;

    public ChannelCheckRunnerTests()
    {
        _runner = new ChannelCheckRunner(_subscriptions.Object, _history, title =>
        {
            var terminal = new FakeTerminal(title);
            _terminals.Add(terminal);
            return terminal;
        }, action =>
        {
            action();
            return Task.CompletedTask;
        });
    }

    private static Video Found(string id) => new() { Url = $"https://www.youtube.com/watch?v={id}", Title = id };

    private void GivenChannel(int id, string name, string? route, ChannelCheckResult result)
    {
        _subscriptions.Setup(s => s.GetChannelByIdAsync(id))
            .ReturnsAsync(new Channel { Id = id, Name = name, Url = $"https://www.youtube.com/@{id}", VpnRoute = route });
        _subscriptions.Setup(s => s.CheckChannelForNewVideosStreamingAsync(id, It.IsAny<Action<string>>()))
            .Callback<int, Action<string>>((_, output) => output("[youtube] checking"))
            .ReturnsAsync(result);
    }

    [Theory]
    [InlineData(CheckTrigger.User, false)]
    [InlineData(CheckTrigger.CheckOnlySchedule, false)]
    [InlineData(CheckTrigger.UserDownload, true)]
    [InlineData(CheckTrigger.Schedule, true)]
    [InlineData(CheckTrigger.Startup, true)]
    public async Task CheckChannel_ThatAddsNoVideos_ShouldOnlyRunWhenItDownloads(CheckTrigger trigger, bool runs)
    {
        GivenChannel(7, "Seeded channel", null, new ChannelCheckResult { Success = true, NewVideos = [Found("a")] });
        _subscriptions.Setup(s => s.AddsNoVideosAsync(7, null)).ReturnsAsync(true);

        var run = await _runner.CheckChannelAsync(7, trigger);

        _subscriptions.Verify(s => s.CheckChannelForNewVideosStreamingAsync(7, It.IsAny<Action<string>>()), runs ? Times.Once : Times.Never);
        run.Result.Success.Should().BeTrue();
        run.Operation.FoundVideos.Should().HaveCount(runs ? 1 : 0);
        if (!runs)
            run.Operation.Description.Should().Contain("adds no videos to the library").And.Contain("Download pending videos");
    }

    [Fact]
    public async Task CheckChannel_ShouldLetCommentsBeReadOnlyWhenEverythingIsHandedOver_AndNotWaitForThem()
    {
        GivenChannel(7, "Seeded channel", null, new ChannelCheckResult { Success = true, NewVideos = [Found("a")] });
        Action<string>? output = null;
        _subscriptions.Setup(s => s.CheckChannelForNewVideosStreamingAsync(7, It.IsAny<Action<string>>()))
            .Callback<int, Action<string>>((_, write) => output = write)
            .ReturnsAsync(new ChannelCheckResult { Success = true, NewVideos = [Found("a")] });
        var comments = new TaskCompletionSource();
        bool? finishedBefore = null;
        _subscriptions.Setup(s => s.RunAfterChecksAsync()).Returns(() =>
        {
            finishedBefore = _terminals.Single().Success;
            return comments.Task;
        });

        var run = await _runner.CheckChannelAsync(7, CheckTrigger.User).WaitAsync(TimeSpan.FromSeconds(30));

        finishedBefore.Should().BeTrue();
        run.Operation.FoundVideos.Should().ContainSingle();
        output!("  Comments read: a: 3");
        run.Operation.GetOutput().Should().Contain("Comments read: a: 3");
        _terminals.Single().Lines.Should().NotContain(line => line.Contains("Comments read"), "another check may have the terminal by now");
        comments.SetResult();
    }

    [Theory]
    [InlineData(CheckTrigger.User, true, false, true)]
    [InlineData(CheckTrigger.User, false, false, false)]
    [InlineData(CheckTrigger.User, true, true, false)]
    [InlineData(CheckTrigger.CheckOnlySchedule, true, false, false)]
    public async Task CheckChannel_ThatAddsNoVideos_ShouldRunForARuleThatDownloadsFromIt(CheckTrigger trigger, bool rule, bool dontDownload, bool runs)
    {
        GivenChannel(7, "Seeded channel", null, new ChannelCheckResult { Success = true, NewVideos = [] });
        _subscriptions.Setup(s => s.GetChannelByIdAsync(7)).ReturnsAsync(new Channel { Id = 7, Name = "Seeded channel", Url = "https://www.youtube.com/@7", DontDownload = dontDownload });
        _subscriptions.Setup(s => s.AddsNoVideosAsync(7, null)).ReturnsAsync(true);
        _subscriptions.Setup(s => s.RuleDownloadsFromAsync(7, null)).ReturnsAsync(rule);
        var runner = new ChannelCheckRunner(_subscriptions.Object, _history, title => new FakeTerminal(title), action =>
        {
            action();
            return Task.CompletedTask;
        }, new Mock<IDownloadRuleService>().Object, new Mock<IDownloadQueueManager>().Object, new AppSettings());

        await runner.CheckChannelAsync(7, trigger);

        _subscriptions.Verify(s => s.CheckChannelForNewVideosStreamingAsync(7, It.IsAny<Action<string>>()), runs ? Times.Once : Times.Never);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(5)]
    public async Task QueueFound_ShouldSayWhereAVideoWithoutALibraryRowComesFrom(int? maxVideos)
    {
        var source = new UnlistedSource(7, null, 1);
        var unlisted = Found("a");
        unlisted.Unlisted = source;
        var entry = new OperationHistoryEntry { VpnRoute = "Route" };
        entry.AddFoundVideos([unlisted, Found("b")]);
        var queue = new Mock<IDownloadQueueManager>();
        IReadOnlyList<PendingDownload>? batch = null;
        queue.Setup(q => q.AddBatchToQueueAsync(It.IsAny<IReadOnlyList<PendingDownload>>(), It.IsAny<BatchLimits>()))
            .Callback<IReadOnlyList<PendingDownload>, BatchLimits>((items, _) => batch = items)
            .ReturnsAsync(new DownloadBatch(BatchLimits.None, DateTime.UtcNow));

        await new FoundVideoQueuer(queue.Object, action => { action(); return Task.CompletedTask; })
            .QueueAsync(entry, maxVideos is int max ? new BatchLimits(MaxVideos: max) : null);

        if (maxVideos != null)
        {
            batch!.Select(b => b.Unlisted).Should().Equal(source, null);
            return;
        }

        queue.Verify(q => q.AddToQueueAsync(unlisted.Url, DownloadPriority.Normal, "Route", null, null, true, null,
            It.Is<DownloadChoices>(c => c.Unlisted == source)), Times.Once);
        queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=b", DownloadPriority.Normal, "Route"), Times.Once);
    }

    [Fact]
    public async Task CheckChannel_ShouldKeepTheFoundVideosAndTheChannelsRouteOnTheOperation()
    {
        GivenChannel(7, "Seeded channel", "Channel gateway", new ChannelCheckResult
        {
            Success = true,
            NewVideos = [Found("a"), Found("b")],
            TotalEntriesFound = 5,
            ExistingVideosSkipped = 3
        });

        var run = await _runner.CheckChannelAsync(7, CheckTrigger.User);

        run.Operation.OperationType.Should().Be(OperationType.Check);
        run.Operation.FoundVideos.Select(v => v.Title).Should().Equal("a", "b");
        run.Operation.VpnRoute.Should().Be("Channel gateway");
        run.Operation.Description.Should().Be("Found 2 new video(s) - click Download All to queue");
        run.Operation.OutputLines.Should().Contain("[youtube] checking");
        run.Result.NewVideos.Should().HaveCount(2);
        _history.Completed.Should().ContainSingle().Which.Status.Should().Be(OperationStatus.Completed);
        _terminals.Should().ContainSingle().Which.Lines.Should().Contain("[youtube] checking");
        _terminals[0].Success.Should().BeTrue();
        _subscriptions.Verify(s => s.CheckChannelForNewVideosStreamingAsync(7, It.IsAny<Action<string>>()), Times.Once);
    }

    [Fact]
    public async Task CheckChannel_WithNothingNew_ShouldSaySoAndKeepNoRoute()
    {
        GivenChannel(7, "Seeded channel", "Channel gateway", new ChannelCheckResult { Success = true, TotalEntriesFound = 4, ExistingVideosSkipped = 4 });

        var run = await _runner.CheckChannelAsync(7, CheckTrigger.User);

        run.Operation.HasFoundVideos.Should().BeFalse();
        run.Operation.VpnRoute.Should().BeNull();
        run.Operation.Description.Should().Be("No new videos found (4 existing, 4 total)");
    }

    [Fact]
    public async Task CheckChannel_ThatFails_ShouldMarkTheOperationFailedWithTheError()
    {
        GivenChannel(7, "Seeded channel", null, new ChannelCheckResult { Success = false, ErrorMessage = "This channel does not exist" });

        var run = await _runner.CheckChannelAsync(7, CheckTrigger.User);

        run.Result.Success.Should().BeFalse();
        run.Operation.Description.Should().Be("Failed: This channel does not exist");
        _history.Completed.Should().ContainSingle().Which.Should().Be((OperationStatus.Failed, "This channel does not exist"));
        _terminals[0].Success.Should().BeFalse();
    }

    [Fact]
    public async Task CheckChannel_ThatThrows_ShouldMarkTheOperationFailed()
    {
        _subscriptions.Setup(s => s.GetChannelByIdAsync(7)).ReturnsAsync(new Channel { Id = 7, Name = "Broken", Url = "https://x.test/@b" });
        _subscriptions.Setup(s => s.CheckChannelForNewVideosStreamingAsync(7, It.IsAny<Action<string>>()))
            .ThrowsAsync(new InvalidOperationException("yt-dlp is missing"));

        var run = await _runner.CheckChannelAsync(7, CheckTrigger.User);

        run.Result.Success.Should().BeFalse();
        run.Result.ErrorMessage.Should().Be("yt-dlp is missing");
        run.Operation.OutputLines.Should().Contain("[ERROR] InvalidOperationException: yt-dlp is missing");
        _history.Completed.Should().ContainSingle().Which.Status.Should().Be(OperationStatus.Failed);
    }

    [Fact]
    public async Task CheckChannel_ThatIsGone_ShouldFailWithoutCheckingAnything()
    {
        var run = await _runner.CheckChannelAsync(99, CheckTrigger.Schedule);

        run.Result.Success.Should().BeFalse();
        run.Operation.Title.Should().Be("Check channel 99 (scheduled)");
        _subscriptions.Verify(s => s.CheckChannelForNewVideosStreamingAsync(It.IsAny<int>(), It.IsAny<Action<string>>()), Times.Never);
        _terminals.Should().BeEmpty();
    }

    [Theory]
    [InlineData(CheckTrigger.User, "Check Seeded channel")]
    [InlineData(CheckTrigger.Schedule, "Check Seeded channel (scheduled)")]
    [InlineData(CheckTrigger.Startup, "Check Seeded channel (at startup)")]
    public async Task CheckChannel_ShouldNameWhatStartedItInTheTitle(CheckTrigger trigger, string title)
    {
        GivenChannel(7, "Seeded channel", null, new ChannelCheckResult { Success = true });

        var run = await _runner.CheckChannelAsync(7, trigger);

        run.Operation.Title.Should().Be(title);
        _terminals[0].Title.Should().Be("Check: Seeded channel");
    }

    [Fact]
    public async Task CheckPlaylist_ShouldUseThePlaylistCheckAndItsRoute()
    {
        _subscriptions.Setup(s => s.GetPlaylistByIdAsync(3))
            .ReturnsAsync(new Playlist { Id = 3, Name = "My list", Url = "https://www.youtube.com/playlist?list=x", VpnRoute = "Playlist gateway" });
        _subscriptions.Setup(s => s.CheckPlaylistForNewVideosStreamingAsync(3, It.IsAny<Action<string>>()))
            .ReturnsAsync(new ChannelCheckResult { Success = true, NewVideos = [Found("p")] });

        var run = await _runner.CheckPlaylistAsync(3, CheckTrigger.Schedule);

        run.Operation.Title.Should().Be("Check My list (scheduled)");
        run.Operation.VpnRoute.Should().Be("Playlist gateway");
        run.Operation.FoundVideos.Should().ContainSingle();
        _subscriptions.Verify(s => s.CheckPlaylistForNewVideosStreamingAsync(3, It.IsAny<Action<string>>()), Times.Once);
        _subscriptions.Verify(s => s.CheckChannelForNewVideosStreamingAsync(It.IsAny<int>(), It.IsAny<Action<string>>()), Times.Never);
    }

    [Fact]
    public async Task FoundVideoQueuer_ShouldQueueEachVideoOnTheRouteOnceAndSayHowMany()
    {
        var queue = new Mock<IDownloadQueueManager>();
        queue.Setup(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=bad", DownloadPriority.Normal, "Gateway"))
            .ThrowsAsync(new InvalidOperationException("no"));
        var entry = new OperationHistoryEntry { VpnRoute = "Gateway" };
        entry.AddFoundVideos([Found("a"), Found("bad"), Found("c")]);
        var queuer = new FoundVideoQueuer(queue.Object, action =>
        {
            action();
            return Task.CompletedTask;
        });

        var added = await queuer.QueueAsync(entry);
        var again = await queuer.QueueAsync(entry);

        added.Should().Be(2);
        again.Should().Be(0);
        queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=a", DownloadPriority.Normal, "Gateway"), Times.Once);
        queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=c", DownloadPriority.Normal, "Gateway"), Times.Once);
        entry.HasFoundVideos.Should().BeFalse();
        entry.Description.Should().Be("Queued 2 of 3 videos");
    }

    [Fact]
    public async Task LibrarySwitches_AutomaticQueueLeavesHeldVideosForAnExplicitDownload()
    {
        var queue = new Mock<IDownloadQueueManager>();
        var entry = new OperationHistoryEntry();
        var held = Found("held");
        held.DontDownload = true;
        entry.AddFoundVideos([held, Found("normal")]);
        var queuer = new FoundVideoQueuer(queue.Object, action =>
        {
            action();
            return Task.CompletedTask;
        });

        (await queuer.QueueFoundAsync(entry, null)).Added.Should().Be(1);
        entry.FoundVideos.Select(v => v.Url).Should().Equal(new[] { held }.Select(v => v.Url));
        queue.Verify(q => q.AddToQueueAsync(held.Url, DownloadPriority.Normal), Times.Never);
        (await queuer.QueueAsync(entry)).Should().Be(1);
        queue.Verify(q => q.AddToQueueAsync(held.Url, DownloadPriority.Normal), Times.Once);
        entry.HasFoundVideos.Should().BeFalse();
    }

    /// <summary>The runner with these settings; rules send every video to the queue when there is one.</summary>
    private ChannelCheckRunner RunnerWith(AppSettings settings, IDownloadQueueManager? queue = null)
    {
        var rules = new Mock<IDownloadRuleService>();
        rules.Setup(r => r.ApplyToFoundVideosAsync(It.IsAny<IReadOnlyList<Video>>(), It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync((IReadOnlyList<Video> videos, int? _, int? _) =>
            {
                var outcome = new FoundVideoRules();
                outcome.ToDownload.AddRange(videos.Select(v => new RuleMatch(v, new DownloadRule { Name = "All", ConditionsJson = "[]", ActionsJson = "{}" })));
                return outcome;
            });
        return new ChannelCheckRunner(_subscriptions.Object, _history, title => new FakeTerminal(title), action =>
        {
            action();
            return Task.CompletedTask;
        }, queue == null ? null : rules.Object, queue, settings);
    }

    [Theory]
    [InlineData(false, false, CheckTrigger.User, true)]
    [InlineData(true, false, CheckTrigger.User, false)]
    [InlineData(true, true, CheckTrigger.User, true)]
    [InlineData(true, false, CheckTrigger.CheckOnlySchedule, true)]
    public async Task CheckInARun_ShouldCountItsFindsOnlyWhereNothingIsDownloaded(bool downloads, bool dontDownload, CheckTrigger trigger, bool counted)
    {
        Func<string?>? countFound = null;
        _subscriptions.Setup(s => s.GetChannelByIdAsync(7)).ReturnsAsync(new Channel { Id = 7, Name = "One", Url = "u", DontDownload = dontDownload });
        _subscriptions.Setup(s => s.CheckChannelForNewVideosStreamingAsync(7, It.IsAny<Action<string>>())).ReturnsAsync(new ChannelCheckResult { Success = true });
        _subscriptions.Setup(s => s.CheckChannelForNewVideosStreamingAsync(7, It.IsAny<Action<string>>(), It.IsAny<Func<string?>?>(), It.IsAny<CancellationToken>()))
            .Callback((int _, Action<string> _, Func<string?>? count, CancellationToken _) => countFound = count)
            .ReturnsAsync(new ChannelCheckResult { Success = true });

        await _runner.CheckChannelAsync(7, trigger, new LimitedRun(new BatchLimits(MaxVideos: 1), downloads), CancellationToken.None);

        (countFound?.Invoke()).Should().Be(counted ? "1 videos" : null);
    }

    [Fact]
    public async Task CheckOnItsOwn_ShouldBeARunWithTheLimitsOfSettings()
    {
        _subscriptions.Setup(s => s.GetPlaylistByIdAsync(3)).ReturnsAsync(new Playlist { Id = 3, Name = "One", Url = "u" });
        string? reached = null;
        _subscriptions.Setup(s => s.CheckPlaylistForNewVideosStreamingAsync(3, It.IsAny<Action<string>>(), It.IsAny<Func<string?>?>(), It.IsAny<CancellationToken>()))
            .Callback((int _, Action<string> _, Func<string?>? count, CancellationToken _) => reached = count!())
            .ReturnsAsync(new ChannelCheckResult { Success = true });

        await RunnerWith(new AppSettings { BatchStopAfterVideos = 1 }).CheckPlaylistAsync(3, CheckTrigger.User);

        reached.Should().Be("1 videos");
    }

    [Fact]
    public async Task TimeLimitOfTheRun_ShouldEndACheckUnderWay()
    {
        _subscriptions.Setup(s => s.GetChannelByIdAsync(7)).ReturnsAsync(new Channel { Id = 7, Name = "Slow", Url = "u" });
        _subscriptions.Setup(s => s.CheckChannelForNewVideosStreamingAsync(7, It.IsAny<Action<string>>(), It.IsAny<CancellationToken>()))
            .Returns(async (int _, Action<string> _, CancellationToken token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return new ChannelCheckResult { Success = true };
            });
        // The run began a minute ago less a moment
        var start = DateTime.UtcNow.AddMinutes(-1).AddMilliseconds(300);
        var first = true;
        var run = new LimitedRun(new BatchLimits(MaxMinutes: 1), downloads: true, () =>
        {
            var now = first ? start : DateTime.UtcNow;
            first = false;
            return now;
        });

        var check = await _runner.CheckChannelAsync(7, CheckTrigger.User, run, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        check.Result.Success.Should().BeFalse();
        check.Operation.Status.Should().Be(OperationStatus.Cancelled);
        check.Operation.Description.Should().Be("Stopped after 1 minutes (limit)");
    }

    [Fact]
    public async Task TimerAheadOfTheClock_ShouldStillSayTheLimitEndedTheCheck()
    {
        _subscriptions.Setup(s => s.GetChannelByIdAsync(7)).ReturnsAsync(new Channel { Id = 7, Name = "Slow", Url = "u" });
        _subscriptions.Setup(s => s.CheckChannelForNewVideosStreamingAsync(7, It.IsAny<Action<string>>(), It.IsAny<CancellationToken>()))
            .Returns(async (int _, Action<string> _, CancellationToken token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return new ChannelCheckResult { Success = true };
            });
        // By this clock 20 ms are left, also when the timer has run out
        var start = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        var calls = 0;
        var run = new LimitedRun(new BatchLimits(MaxMinutes: 1), downloads: true,
            () => Interlocked.Increment(ref calls) == 1 ? start : start.AddMinutes(1).AddMilliseconds(-20));

        var check = await _runner.CheckChannelAsync(7, CheckTrigger.User, run, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        check.Operation.Description.Should().Be("Stopped after 1 minutes (limit)");
        run.Reached.Should().Be("1 minutes", "the run checks nothing more");
    }

    [Fact]
    public async Task ATimeLimitLongerThanATimerCanRun_ShouldNotFailTheCheck()
    {
        GivenChannel(7, "Seeded channel", null, new ChannelCheckResult { Success = true });
        _subscriptions.Setup(s => s.CheckChannelForNewVideosStreamingAsync(7, It.IsAny<Action<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChannelCheckResult { Success = true });

        var check = await _runner.CheckChannelAsync(7, CheckTrigger.User, new LimitedRun(new BatchLimits(MaxMinutes: 100_000), downloads: true), CancellationToken.None);

        check.Result.Success.Should().BeTrue();
    }

    [Theory]
    [InlineData(true, 1, true)]
    [InlineData(true, 0, false)]
    [InlineData(false, 0, true)]
    public async Task CheckChannel_ShouldTellTheLibrary_WhenItMayHaveAddedVideos(bool success, int found, bool told)
    {
        GivenChannel(7, "Seven", null, new ChannelCheckResult { Success = success, NewVideos = Enumerable.Range(0, found).Select(n => Found($"v{n}")).ToList() });
        // Other tests check channels at the same time: only calls from this check count
        var mine = new AsyncLocal<bool> { Value = true };
        var calls = 0;
        void Count()
        {
            if (mine.Value)
                Interlocked.Increment(ref calls);
        }

        ChannelCheckRunner.VideosAdded += Count;
        try
        {
            await _runner.CheckChannelAsync(7, CheckTrigger.User);
        }
        finally
        {
            ChannelCheckRunner.VideosAdded -= Count;
        }

        calls.Should().Be(told ? 1 : 0);
    }

    [Fact]
    public async Task CancelledAfterTheListWasRead_ShouldOfferTheVideos_AndQueueNoneOfThem()
    {
        using var cancel = new CancellationTokenSource();
        _subscriptions.Setup(s => s.GetChannelByIdAsync(7)).ReturnsAsync(new Channel { Id = 7, Name = "Seven", Url = "u" });
        _subscriptions.Setup(s => s.CheckChannelForNewVideosStreamingAsync(7, It.IsAny<Action<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                cancel.Cancel();
                return new ChannelCheckResult { Success = true, NewVideos = [Found("v")] };
            });
        var queue = new Mock<IDownloadQueueManager>(MockBehavior.Strict);

        var check = await RunnerWith(new AppSettings(), queue.Object).CheckChannelAsync(7, CheckTrigger.User, cancel.Token);

        check.Operation.FoundVideos.Should().ContainSingle();
    }

    [Fact]
    public async Task VideosChosenByRules_ShouldJoinTheBatchOfTheRun()
    {
        var queue = new Mock<IDownloadQueueManager>();
        var batch = new DownloadBatch(new BatchLimits(MaxVideos: 5), DateTime.UtcNow);
        queue.Setup(q => q.OpenBatchAsync(It.IsAny<BatchLimits>(), It.IsAny<DateTime>())).ReturnsAsync(batch);
        queue.Setup(q => q.AddToBatchAsync(batch, It.IsAny<IReadOnlyList<PendingDownload>>()))
            .Returns((DownloadBatch b, IReadOnlyList<PendingDownload> items) =>
            {
                b.Queued += items.Count;
                return Task.CompletedTask;
            });
        _subscriptions.Setup(s => s.GetChannelByIdAsync(It.IsAny<int>())).ReturnsAsync((int id) => new Channel { Id = id, Name = $"C{id}", Url = "u" });
        _subscriptions.Setup(s => s.CheckChannelForNewVideosStreamingAsync(It.IsAny<int>(), It.IsAny<Action<string>>()))
            .ReturnsAsync((int id, Action<string> _) => new ChannelCheckResult { Success = true, NewVideos = [Found($"v{id}")] });
        var runner = RunnerWith(new AppSettings(), queue.Object);
        var run = new LimitedRun(new BatchLimits(MaxVideos: 5), downloads: true);

        var first = await runner.CheckChannelAsync(1, CheckTrigger.Schedule, run, CancellationToken.None);
        var second = await runner.CheckChannelAsync(2, CheckTrigger.Schedule, run, CancellationToken.None);

        (first.Result.QueuedByRules, second.Result.QueuedByRules).Should().Be((1, 1));
        batch.Queued.Should().Be(2);
        queue.Verify(q => q.OpenBatchAsync(It.IsAny<BatchLimits>(), It.IsAny<DateTime>()), Times.Once);
    }

    [Fact]
    public async Task FoundVideoQueuer_WithoutARoute_ShouldUseTheAppDefault()
    {
        var queue = new Mock<IDownloadQueueManager>();
        var entry = new OperationHistoryEntry();
        entry.AddFoundVideos([Found("a")]);

        (await new FoundVideoQueuer(queue.Object, action =>
        {
            action();
            return Task.CompletedTask;
        }).QueueAsync(entry)).Should().Be(1);

        queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=a", DownloadPriority.Normal), Times.Once);
        entry.Description.Should().Be("Queued 1 of 1 videos");
    }

    [Fact]
    public async Task CheckChannel_WithRules_ShouldNotOfferSkippedVideosAndQueueDownloadMatchesOnTheRoute()
    {
        var rules = new Mock<IDownloadRuleService>();
        var queue = new Mock<IDownloadQueueManager>();
        var skip = new DownloadRule { Name = "No shorts", ConditionsJson = "[]", ActionsJson = "{}" };
        var download = new DownloadRule { Name = "Tutorials", ConditionsJson = "[]", ActionsJson = "{}" };
        Video a = Found("a"), shorts = Found("shorts"), tutorial = Found("tutorial");
        rules.Setup(r => r.ApplyToFoundVideosAsync(It.IsAny<IReadOnlyList<Video>>(), 7, null)).ReturnsAsync(() =>
        {
            var outcome = new FoundVideoRules();
            outcome.Unmatched.Add(a);
            outcome.Skipped.Add(new RuleMatch(shorts, skip));
            outcome.ToDownload.Add(new RuleMatch(tutorial, download));
            outcome.Notes.Add("Skipped by rule 'No shorts': shorts");
            outcome.Notes.Add("Queued by rule 'Tutorials': tutorial");
            return outcome;
        });
        var runner = new ChannelCheckRunner(_subscriptions.Object, _history, title => new FakeTerminal(title), action =>
        {
            action();
            return Task.CompletedTask;
        }, rules.Object, queue.Object, new AppSettings());
        GivenChannel(7, "Seeded channel", "Channel gateway", new ChannelCheckResult { Success = true, NewVideos = [a, shorts, tutorial] });

        var run = await runner.CheckChannelAsync(7, CheckTrigger.User);

        run.Operation.FoundVideos.Select(v => v.Url).Should().Equal(new[] { a }.Select(v => v.Url));
        run.Result.NewVideos.Should().Equal(a);
        run.Result.SkippedByRules.Should().Be(1);
        run.Result.QueuedByRules.Should().Be(1);
        run.Operation.OutputLines.Should().Contain("  Skipped by rule 'No shorts': shorts").And.Contain(l => l.Contains("Queued 1 of 1 videos chosen by rules"));
        run.Operation.Description.Should().Be("Found 1 new video(s) - click Download All to queue (1 skipped, 1 queued by rules)");
        queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=tutorial", DownloadPriority.Normal, "Channel gateway"), Times.Once);
        queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=shorts", It.IsAny<DownloadPriority>(), It.IsAny<string?>()), Times.Never);
    }

    [Theory]
    [InlineData(true, CheckTrigger.Schedule, "Don't download is on")]
    [InlineData(false, CheckTrigger.CheckOnlySchedule, "This schedule only checks")]
    public async Task CheckChannel_WithDontDownloadOrACheckOnlySchedule_ShouldOfferWhatRulesChoseAndQueueNothing(
        bool dontDownload, CheckTrigger trigger, string why)
    {
        var rules = new Mock<IDownloadRuleService>();
        var queue = new Mock<IDownloadQueueManager>();
        var download = new DownloadRule { Name = "Tutorials", ConditionsJson = "[]", ActionsJson = "{}" };
        Video a = Found("a"), tutorial = Found("tutorial");
        rules.Setup(r => r.ApplyToFoundVideosAsync(It.IsAny<IReadOnlyList<Video>>(), 7, null)).ReturnsAsync(() =>
        {
            var outcome = new FoundVideoRules();
            outcome.Unmatched.Add(a);
            outcome.ToDownload.Add(new RuleMatch(tutorial, download));
            return outcome;
        });
        var runner = new ChannelCheckRunner(_subscriptions.Object, _history, title => new FakeTerminal(title), action =>
        {
            action();
            return Task.CompletedTask;
        }, rules.Object, queue.Object, new AppSettings());
        _subscriptions.Setup(s => s.GetChannelByIdAsync(7)).ReturnsAsync(new Channel
        {
            Id = 7,
            Name = "Seeded channel",
            Url = "https://www.youtube.com/@7",
            DontDownload = dontDownload
        });
        _subscriptions.Setup(s => s.CheckChannelForNewVideosStreamingAsync(7, It.IsAny<Action<string>>()))
            .ReturnsAsync(new ChannelCheckResult { Success = true, NewVideos = [a, tutorial] });

        var run = await runner.CheckChannelAsync(7, trigger);

        run.Result.NewVideos.Should().Equal(a, tutorial);
        run.Result.QueuedByRules.Should().Be(0);
        run.Operation.FoundVideos.Select(v => v.Url).Should().Equal(new[] { a, tutorial }.Select(v => v.Url));
        run.Operation.OutputLines.Should().Contain(l => l.Contains(why));
        queue.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public async Task CheckChannel_WithDontCheck_ShouldStillRunWhenAskedForItself()
    {
        _subscriptions.Setup(s => s.GetChannelByIdAsync(7)).ReturnsAsync(new Channel
        {
            Id = 7,
            Name = "Seeded channel",
            Url = "https://www.youtube.com/@7",
            DontCheck = true
        });
        _subscriptions.Setup(s => s.CheckChannelForNewVideosStreamingAsync(7, It.IsAny<Action<string>>()))
            .ReturnsAsync(new ChannelCheckResult { Success = true, NewVideos = [Found("a")] });

        var run = await _runner.CheckChannelAsync(7, CheckTrigger.User);

        run.Result.Success.Should().BeTrue();
        run.Operation.FoundVideos.Should().ContainSingle();
    }

    [Fact]
    public async Task CheckChannel_WhenRulesFail_ShouldOfferEveryVideo()
    {
        var rules = new Mock<IDownloadRuleService>();
        rules.Setup(r => r.ApplyToFoundVideosAsync(It.IsAny<IReadOnlyList<Video>>(), It.IsAny<int?>(), It.IsAny<int?>()))
            .ThrowsAsync(new InvalidOperationException("database is locked"));
        var runner = new ChannelCheckRunner(_subscriptions.Object, _history, title => new FakeTerminal(title), action =>
        {
            action();
            return Task.CompletedTask;
        }, rules.Object, new Mock<IDownloadQueueManager>().Object, null);
        GivenChannel(7, "Seeded channel", null, new ChannelCheckResult { Success = true, NewVideos = [Found("a"), Found("b")] });

        var run = await runner.CheckChannelAsync(7, CheckTrigger.User);

        run.Operation.FoundVideos.Should().HaveCount(2);
        run.Operation.OutputLines.Should().Contain("[WARN] Rules could not be used: database is locked");
    }

    private sealed class FakeTerminal(string title) : ICheckTerminal
    {
        public string Title { get; } = title;

        public List<string> Lines { get; } = new();

        public bool? Success { get; private set; }

        public void Write(string line) => Lines.Add(line);

        public void Finish(bool success) => Success = success;
    }

    private sealed class FakeHistory : IOperationsHistoryService
    {
        public ObservableCollection<OperationHistoryEntry> Operations { get; } = new();

        public List<(OperationStatus Status, string? Error)> Completed { get; } = new();

        public OperationHistoryEntry AddOperation(OperationType type, string title, string description = "")
        {
            var entry = new OperationHistoryEntry { OperationType = type, Title = title, Description = description, Status = OperationStatus.InProgress };
            Operations.Add(entry);
            return entry;
        }

        public void UpdateProgress(OperationHistoryEntry entry, int current, int total, string? description = null)
        {
        }

        public void Complete(OperationHistoryEntry entry, OperationStatus status = OperationStatus.Completed, string? errorMessage = null)
        {
            entry.Status = status;
            Completed.Add((status, errorMessage));
        }

        public void ClearAll() => Operations.Clear();

        public void ClearCompleted()
        {
        }
    }
}
