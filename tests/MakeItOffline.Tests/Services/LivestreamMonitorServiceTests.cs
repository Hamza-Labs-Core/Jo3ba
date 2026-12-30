using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.DesktopNotifications;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The livestream watcher: streams that start, end, never start or fail to answer, with notifications, recording and
/// what happens once a stream has finished.
/// </summary>
public sealed class LivestreamMonitorServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly VideoRepository _videos;
    private readonly ChannelRepository _channels;
    private readonly AppSettings _settings = new();
    private readonly Mock<ISubscriptionService> _subscriptions = new();
    private readonly Mock<INotificationService> _notifications = new();
    private readonly Mock<ILivestreamRecorder> _recorder = new();
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly List<AppNotification> _shown = [];
    private readonly List<(AppEvent Event, string? Screen)> _events = [];
    private readonly List<string> _operations = [];
    private readonly Dictionary<string, Func<RunResult<VideoData>>> _answers = new();
    private readonly List<(string Url, string? Route)> _fetches = [];
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Livestreams", Guid.NewGuid().ToString("N"));
    private DateTime _now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    public LivestreamMonitorServiceTests()
    {
        Directory.CreateDirectory(_folder);
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        var factory = new TestDbContextFactory(options);
        _videos = new VideoRepository(factory);
        _channels = new ChannelRepository(factory);

        _subscriptions.Setup(s => s.FetchVideoAsync(It.IsAny<string>(), It.IsAny<string?>()))
            .ReturnsAsync((string url, string? route) =>
            {
                _fetches.Add((url, route));
                return _answers.TryGetValue(url, out var answer)
                    ? answer()
                    : new RunResult<VideoData>(false, ["ERROR: no answer in this test"], null!);
            });
        _notifications.Setup(n => n.Show(It.IsAny<AppNotification>())).Callback<AppNotification>(_shown.Add);
        _notifications.Setup(n => n.ShowEvent(It.IsAny<AppEvent>(), It.IsAny<AppNotification>(), It.IsAny<bool>(), It.IsAny<string?>()))
            .Callback<AppEvent, AppNotification, bool, string?>((appEvent, notification, toast, screen) =>
            {
                _events.Add((appEvent, screen));
                if (toast)
                    _shown.Add(notification);
            });
        _notifications.Setup(n => n.ShowInfo(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .Callback<string, string, int>((title, message, _) => _shown.Add(new AppNotification { Title = title, Message = message }));
        _queue.Setup(q => q.QueueItems).Returns(new ObservableCollection<DownloadItem>());
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private readonly List<string> _opened = [];

    private LivestreamBrowser Browser() => new(new MirrorService(_settings), _opened.Add);

    private LivestreamMonitorService Monitor(LivestreamBrowser? browser = null) => new(
        _videos, _subscriptions.Object, _notifications.Object, _recorder.Object, _queue.Object, _settings,
        () => _now, title => new RecordingLog(title, _operations), browser ?? Browser());

    private async Task<Video> AddStreamAsync(VideoLiveStatus status, string id, bool autoDownload = false, string? route = null, DateTime? startsAt = null,
        bool dontDownload = false)
    {
        var channel = await _channels.AddAsync(new Channel
        {
            Url = $"https://www.youtube.com/@{id}",
            Name = $"Channel {id}",
            IsSubscribed = true,
            AutoDownload = autoDownload,
            DontDownload = dontDownload,
            VpnRoute = route,
            CreatedAt = _now
        });
        return await _videos.AddAsync(new Video
        {
            Url = $"https://www.youtube.com/watch?v={id}",
            Title = $"Stream {id}",
            ChannelId = channel.Id,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued,
            LiveStatus = status,
            LiveStartsAt = startsAt,
            LiveStatusChangedAt = _now,
            CreatedAt = _now
        });
    }

    private void Answer(Video video, LiveStatus status) => _answers[video.Url] = () =>
        new RunResult<VideoData>(true, [], new VideoData { ID = "x", Title = video.Title, LiveStatus = status });

    private async Task<Video> ReloadAsync(Video video) => (await _videos.GetByIdAsync(video.Id))!;

    [Fact]
    public async Task UpcomingThatGoesLive_ShouldNotifyOnceAndNotAgainOnTheNextTick()
    {
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "upcoming001");
        Answer(video, LiveStatus.IsLive);
        var monitor = Monitor();

        var first = await monitor.CheckNowAsync();
        var second = await monitor.CheckNowAsync();

        first.WentLive.Should().Be(1);
        second.WentLive.Should().Be(0);
        (await ReloadAsync(video)).LiveStatus.Should().Be(VideoLiveStatus.Live);
        _shown.Should().ContainSingle(n => n.Title == $"Channel upcoming001 is live: {video.Title}");
        var shown = _shown.Single();
        shown.ActionText.Should().Be("Open in browser");
        _opened.Should().BeEmpty("automatic opening is off by default");
        shown.OnAction!();
        _opened.Should().Equal(video.Url);
        shown.OnDesktopClick!();
        _opened.Should().Equal(video.Url, video.Url);
        shown.SecondaryActionText.Should().Be("Record");
        _events.Should().ContainSingle("the start is also an OS notification, when those are on")
            .Which.Should().Be((AppEvent.LivestreamStarted, "Library"));
        _operations.Should().ContainSingle("only the tick that changed something is an operation")
            .Which.Should().Contain("1 went live");
    }

    [Theory]
    [InlineData("ended")]
    [InlineData("not a livestream")]
    [InlineData("deleted")]
    public async Task LivePopup_StaysWhileTheStreamIsLiveAndHidesOnceItIsNot(string how)
    {
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "popup000001");
        var other = await AddStreamAsync(VideoLiveStatus.Upcoming, "popup000002");
        Answer(video, LiveStatus.IsLive);
        Answer(other, LiveStatus.IsLive);
        using var monitor = Monitor();
        await monitor.CheckNowAsync();
        await monitor.HideEndedNoticesAsync();
        _notifications.Verify(n => n.Dismiss(It.IsAny<Guid>()), Times.Never, "both are still live");
        var popup = _shown.Single(n => n.Title.EndsWith(video.Title, StringComparison.Ordinal));

        if (how == "ended")
        {
            Answer(video, LiveStatus.PostLive);
            await monitor.CheckNowAsync();
        }
        else if (how == "deleted")
        {
            await _videos.DeleteAsync(video.Id);
        }
        else
        {
            await _videos.UpdateLiveStatusAsync(video.Id, VideoLiveStatus.NotLive, null);
        }

        await monitor.HideEndedNoticesAsync();
        await monitor.HideEndedNoticesAsync();

        _notifications.Verify(n => n.Dismiss(popup.Id), Times.Once);
        _notifications.Verify(n => n.Dismiss(It.IsAny<Guid>()), Times.Once, "the other stream is still live");
    }

    [Fact]
    public async Task LivePopup_ClosedByTheUser_IsNotHiddenAgain()
    {
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "popup000003");
        Answer(video, LiveStatus.IsLive);
        using var monitor = Monitor();
        await monitor.CheckNowAsync();
        _notifications.Raise(n => n.NotificationDismissed += null, _notifications.Object, _shown.Single().Id);

        await _videos.UpdateLiveStatusAsync(video.Id, VideoLiveStatus.WasLive, null);
        await monitor.HideEndedNoticesAsync();

        _notifications.Verify(n => n.Dismiss(It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public async Task OpenOnStart_OpensOnlyNewStartsOnceEvenWithoutNotifications()
    {
        _settings.Livestreams.OpenInBrowserOnStart = true;
        _settings.Livestreams.NotifyOnStart = false;
        var starting = await AddStreamAsync(VideoLiveStatus.Upcoming, "start000001");
        var live = await AddStreamAsync(VideoLiveStatus.Live, "live0000001");
        var waiting = await AddStreamAsync(VideoLiveStatus.Upcoming, "wait0000001");
        Answer(starting, LiveStatus.IsLive);
        Answer(live, LiveStatus.IsLive);
        Answer(waiting, LiveStatus.IsUpcoming);
        using var monitor = Monitor();

        await monitor.CheckNowAsync();
        await monitor.CheckNowAsync();
        await _videos.UpdateLiveStatusAsync(starting.Id, VideoLiveStatus.Upcoming, null);
        Answer(waiting, LiveStatus.IsLive);
        await monitor.CheckNowAsync();

        _opened.Should().Equal(starting.Url, waiting.Url);
        _shown.Should().BeEmpty();
    }

    [Fact]
    public async Task StartAlarm_UsesTheLastChoiceEvenIfItChangedDuringTheCheck()
    {
        _settings.Livestreams.AlarmOnStart = false;
        _settings.Livestreams.NotifyOnStart = false;
        var chosen = await AddStreamAsync(VideoLiveStatus.Upcoming, "alarm000002");
        var other = await AddStreamAsync(VideoLiveStatus.Upcoming, "alarm000003");
        var player = new LivestreamAlarmTests.FakePlayer();
        var alarm = new LivestreamAlarm(player, () => _folder);
        using var monitor = new LivestreamMonitorService(_videos, _subscriptions.Object, _notifications.Object,
            _recorder.Object, _queue.Object, _settings, () => _now, title => new RecordingLog(title, _operations), Browser(), alarm);
        Answer(other, LiveStatus.IsLive);
        _subscriptions.Setup(s => s.FetchVideoAsync(chosen.Url, It.IsAny<string?>())).Returns(async () =>
        {
            await _videos.SetLivestreamActionsAsync(chosen.Id, LivestreamActions.Default with { Alarm = true });
            return new RunResult<VideoData>(true, [], new VideoData { LiveStatus = LiveStatus.IsLive });
        });

        (await monitor.CheckNowAsync()).WentLive.Should().Be(2);
        await monitor.CheckNowAsync();
        player.Played.Should().ContainSingle();
        _shown.Should().BeEmpty();
        _settings.Livestreams.AlarmOnStart.Should().BeFalse();
    }

    [Fact]
    public async Task MutedStream_ShouldStillNotifyWithoutPlayingTheGlobalAlarm()
    {
        _settings.Livestreams.AlarmOnStart = true;
        var muted = await AddStreamAsync(VideoLiveStatus.Upcoming, "alarm000004");
        await _videos.SetLivestreamActionsAsync(muted.Id, LivestreamActions.Default with { Alarm = false });
        Answer(muted, LiveStatus.IsLive);
        var player = new LivestreamAlarmTests.FakePlayer();
        using var monitor = new LivestreamMonitorService(_videos, _subscriptions.Object, _notifications.Object,
            _recorder.Object, _queue.Object, _settings, () => _now, title => new RecordingLog(title, _operations),
            Browser(), new LivestreamAlarm(player, () => _folder));

        await monitor.CheckNowAsync();
        _shown.Should().ContainSingle();
        player.Played.Should().BeEmpty();
        _settings.Livestreams.AlarmOnStart.Should().BeTrue();
    }

    private SubscriptionService CheckSeeing(Video video, LiveStatus status) => new(_channels, Mock.Of<IPlaylistRepository>(), _videos, _settings,
        new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "Channel",
                Entries = [new VideoData { ID = video.Url.Split("v=")[1], Title = video.Title, LiveStatus = status }]
            }))
        });

    [Fact]
    public async Task ChannelCheckThatSeesTheStartFirst_StillNotifiesOpensSoundsAndRecordsOnce()
    {
        _settings.Livestreams.OpenInBrowserOnStart = true;
        _settings.Livestreams.AlarmOnStart = true;
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "start000002", autoDownload: true);
        var player = new LivestreamAlarmTests.FakePlayer();
        var check = CheckSeeing(video, LiveStatus.IsLive);
        using var monitor = new LivestreamMonitorService(_videos, check, _notifications.Object, _recorder.Object, _queue.Object, _settings,
            () => _now, title => new RecordingLog(title, _operations), Browser(), new LivestreamAlarm(player, () => _folder));

        await check.CheckChannelForNewVideosAsync(video.ChannelId!.Value);
        await monitor.LastChange;
        await check.CheckChannelForNewVideosAsync(video.ChannelId!.Value);
        await monitor.LastChange;

        _shown.Should().ContainSingle(n => n.Title == $"Channel start000002 is live: {video.Title}");
        player.Played.Should().ContainSingle();
        _opened.Should().Equal(video.Url);
        _recorder.Verify(r => r.RecordAsync(It.Is<Video>(v => v.Id == video.Id)), Times.Once);
        _operations.Should().ContainSingle().Which.Should().Contain("1 went live");
    }

    [Fact]
    public async Task ChannelCheckThatSeesTheEndFirst_StillDownloadsTheFinishedVideo()
    {
        _settings.Livestreams.WhenStreamEnds = StreamEndAction.DownloadFinished;
        var video = await AddStreamAsync(VideoLiveStatus.Live, "ended000001");
        var check = CheckSeeing(video, LiveStatus.WasLive);
        using var monitor = new LivestreamMonitorService(_videos, check, _notifications.Object, _recorder.Object, _queue.Object, _settings,
            () => _now, title => new RecordingLog(title, _operations), Browser());

        await check.CheckChannelForNewVideosAsync(video.ChannelId!.Value);
        await monitor.LastChange;

        _shown.Should().ContainSingle(n => n.Title == $"{video.Title} has ended");
        _queue.Verify(q => q.AddToQueueAsync(video.Url, MakeItOffline.Avalonia.Models.DownloadPriority.Normal, null), Times.Once);
    }

    [Fact]
    public async Task ChannelCheckThatSeesTheStart_WithWatchingOff_DoesNothingMore()
    {
        _settings.Livestreams.Watch = false;
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "start000005", autoDownload: true);
        var check = CheckSeeing(video, LiveStatus.IsLive);
        using var monitor = new LivestreamMonitorService(_videos, check, _notifications.Object, _recorder.Object, _queue.Object, _settings,
            () => _now, title => new RecordingLog(title, _operations), Browser());

        await check.CheckChannelForNewVideosAsync(video.ChannelId!.Value);
        await monitor.LastChange;

        (await ReloadAsync(video)).LiveStatus.Should().Be(VideoLiveStatus.Live);
        _shown.Should().BeEmpty();
        _recorder.Verify(r => r.RecordAsync(It.IsAny<Video>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChoicesOfOneStream_GoBeforeTheSettings(bool on)
    {
        _settings.Livestreams.NotifyOnStart = !on;
        _settings.Livestreams.OpenInBrowserOnStart = !on;
        _settings.Livestreams.AutoRecord = on ? AutoRecordMode.Off : AutoRecordMode.AllChannels;
        _settings.Livestreams.WhenStreamEnds = on ? StreamEndAction.DoNothing : StreamEndAction.DownloadFinished;
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "choices0001");
        (await _videos.SetLivestreamActionsAsync(video.Id, new LivestreamActions(on, on, on, on, on))).Should().BeTrue();
        using var monitor = Monitor();

        Answer(video, LiveStatus.IsLive);
        await monitor.CheckNowAsync();
        _shown.Should().HaveCount(on ? 1 : 0);
        _opened.Should().HaveCount(on ? 1 : 0);
        _recorder.Verify(r => r.RecordAsync(It.IsAny<Video>()), on ? Times.Once() : Times.Never());

        Answer(video, LiveStatus.WasLive);
        await monitor.CheckNowAsync();
        _shown.Should().HaveCount(on ? 2 : 0, "a muted stream says nothing at its end either");
        _queue.Verify(q => q.AddToQueueAsync(video.Url, It.IsAny<MakeItOffline.Avalonia.Models.DownloadPriority>(), It.IsAny<string?>()),
            on ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task CancelAll_TurnsOffTheWatchedStreamsOnly()
    {
        var upcoming = await AddStreamAsync(VideoLiveStatus.Upcoming, "cancel00001", autoDownload: true);
        var ended = await AddStreamAsync(VideoLiveStatus.WasLive, "cancel00002");

        (await _videos.CancelLivestreamActionsAsync()).Should().Be(1);

        (await ReloadAsync(upcoming)).LiveActions.Should().Be(LivestreamActions.Off);
        (await ReloadAsync(ended)).LiveActions.Should().Be(LivestreamActions.Default);
        Answer(upcoming, LiveStatus.IsLive);
        using var monitor = Monitor();
        await monitor.CheckNowAsync();
        _shown.Should().BeEmpty();
        _recorder.Verify(r => r.RecordAsync(It.IsAny<Video>()), Times.Never);
        (await ReloadAsync(upcoming)).LiveStatus.Should().Be(VideoLiveStatus.Live, "it is still watched");
    }

    [Fact]
    public async Task NotALivestream_StaysOneWhateverChecksSay_UntilTakenBack()
    {
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "correct0001");
        await _videos.CorrectLiveStatusAsync(video.Id, isStream: false);
        await CheckSeeing(video, LiveStatus.IsLive).CheckChannelForNewVideosAsync(video.ChannelId!.Value);
        (await _videos.UpdateLiveStatusAsync(video.Id, VideoLiveStatus.Live, null)).Changed.Should().BeFalse();

        var corrected = await ReloadAsync(video);
        corrected.LiveStatus.Should().Be(VideoLiveStatus.NotLive);
        corrected.HasLivestreamMenu.Should().BeTrue("the menu can take it back");
        (await _videos.GetWatchedLivestreamsAsync(10)).Should().BeEmpty();

        await _videos.CorrectLiveStatusAsync(video.Id, isStream: true);
        (await _videos.GetWatchedLivestreamsAsync(10)).Should().ContainSingle();
    }

    [Theory]
    [InlineData(-29, true)]
    [InlineData(1, true)]
    [InlineData(-31, false)]
    [InlineData(5, false)]
    public async Task NearItsStart_AStreamIsLookedAtBetweenTheIntervals(int startsInMinutes, bool looked)
    {
        var near = await AddStreamAsync(VideoLiveStatus.Upcoming, "near0000001", startsAt: _now.AddMinutes(startsInMinutes));
        await AddStreamAsync(VideoLiveStatus.Upcoming, "near0000002");
        await AddStreamAsync(VideoLiveStatus.Live, "near0000003", startsAt: _now);
        Answer(near, LiveStatus.IsLive);
        using var monitor = Monitor();

        (await monitor.CheckNearStartAsync()).WentLive.Should().Be(looked ? 1 : 0);

        _fetches.Select(f => f.Url).Should().Equal(looked ? [near.Url] : Array.Empty<string>());
    }

    [Fact]
    public async Task BrowserFailure_StillNotifiesAndRecordsAndAllowsManualRetry()
    {
        _settings.Livestreams.OpenInBrowserOnStart = true;
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "start000003", autoDownload: true);
        Answer(video, LiveStatus.IsLive);
        var attempts = 0;
        using var monitor = Monitor(new LivestreamBrowser(new MirrorService(_settings), _ =>
        {
            if (++attempts == 1)
                throw new InvalidOperationException("No browser");
        }));

        (await monitor.CheckNowAsync()).Failed.Should().Be(0);
        attempts.Should().Be(1);
        _recorder.Verify(r => r.RecordAsync(It.Is<Video>(v => v.Id == video.Id)), Times.Once);
        _shown.Single().OnAction!();
        attempts.Should().Be(2);
    }

    [Theory]
    [InlineData("file:///C:/local.exe")]
    [InlineData("custom:launch")]
    [InlineData("relative/path")]
    public void Browser_RejectsNonWebAddresses(string url)
    {
        var video = new Video { Url = url, Title = "Test" };
        Browser().Open(video).Should().BeFalse();
        _opened.Should().BeEmpty();
    }

    [Fact]
    public void Browser_RespectsTheWatchSwitchAndUsesTheSelectedMirror()
    {
        var video = new Video { Url = "https://www.youtube.com/watch?v=start000004", Title = "Test" };
        var mirror = new Mock<IMirrorService>();
        mirror.Setup(m => m.ResolveBrowserUrl(video.Url)).Returns("https://mirror.example/watch?v=start000004");
        var browser = new LivestreamBrowser(mirror.Object, _opened.Add);
        var settings = new LivestreamSettings { Watch = false, OpenInBrowserOnStart = true };

        browser.OpenOnStart(video, settings).Should().BeFalse();
        settings.Watch = true;
        browser.OpenOnStart(video, settings).Should().BeTrue();
        _opened.Should().Equal("https://mirror.example/watch?v=start000004");
    }

    private sealed class CountingAlarm : ILivestreamAlarm
    {
        private readonly LivestreamAlarm _real;

        public CountingAlarm(LivestreamAlarmTests.FakePlayer player, string folder) => _real = new LivestreamAlarm(player, () => folder);

        public List<int> Started { get; } = [];

        public bool StreamStarted(int videoId, LivestreamSettings settings, bool? alarmOverride = null)
        {
            Started.Add(videoId);
            return _real.StreamStarted(videoId, settings, alarmOverride);
        }

        public bool PlayChosen(LivestreamSettings settings) => _real.PlayChosen(settings);
    }

    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 0)]
    public async Task UpcomingThatGoesLive_ShouldSoundTheAlarmOnce_WhenItIsOn(bool alarmOn, bool notify, int sounds)
    {
        _settings.Livestreams.AlarmOnStart = alarmOn;
        _settings.Livestreams.NotifyOnStart = notify;
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "alarm000001");
        Answer(video, LiveStatus.IsLive);
        var player = new LivestreamAlarmTests.FakePlayer();
        var alarm = new CountingAlarm(player, _folder);
        var monitor = new LivestreamMonitorService(_videos, _subscriptions.Object, _notifications.Object, _recorder.Object, _queue.Object, _settings,
            () => _now, title => new RecordingLog(title, _operations), Browser(), alarm);

        await monitor.CheckNowAsync();
        await monitor.CheckNowAsync();

        alarm.Started.Should().Equal([video.Id], "only the change from upcoming to live sounds it");
        player.Played.Should().HaveCount(sounds, "the alarm is its own setting, with or without the notification");
    }

    [Fact]
    public async Task LiveThatEnds_ShouldNotify()
    {
        var video = await AddStreamAsync(VideoLiveStatus.Live, "livenow0001");
        Answer(video, LiveStatus.WasLive);

        var result = await Monitor().CheckNowAsync();

        result.Ended.Should().Be(1);
        (await ReloadAsync(video)).LiveStatus.Should().Be(VideoLiveStatus.WasLive);
        _shown.Should().ContainSingle(n => n.Title == $"{video.Title} has ended");
        _events.Should().ContainSingle().Which.Event.Should().Be(AppEvent.LivestreamEnded);
    }

    [Fact]
    public async Task UpcomingThatNeverStarts_ShouldStopBeingWatchedAfterTheGiveUpTime()
    {
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "upcoming002", startsAt: _now.AddHours(1));
        Answer(video, LiveStatus.IsUpcoming);
        _settings.Livestreams.GiveUpHours = 24;
        var monitor = Monitor();

        (await monitor.CheckNowAsync()).GaveUp.Should().Be(0);
        _now = _now.AddHours(26);
        (await monitor.CheckNowAsync()).GaveUp.Should().Be(1);

        (await ReloadAsync(video)).LiveStatus.Should().Be(VideoLiveStatus.NotLive);
        (await _videos.GetWatchedLivestreamsAsync(50)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(VideoLiveStatus.Upcoming, VideoLiveStatus.NotLive, "ERROR: [youtube] x: Private video. Sign in if you've been granted access to this video")]
    [InlineData(VideoLiveStatus.Live, VideoLiveStatus.WasLive, "ERROR: [youtube] x: Video unavailable. This video has been removed by the uploader")]
    public async Task StreamThatIsGone_ShouldStopBeingWatchedAfterAWhile(VideoLiveStatus was, VideoLiveStatus becomes, string error)
    {
        var video = await AddStreamAsync(was, "gone001", autoDownload: true, startsAt: _now);
        _answers[video.Url] = () => new RunResult<VideoData>(false, [error], null!);
        var monitor = Monitor();

        (await monitor.CheckNowAsync()).Should().Match<LivestreamCheckResult>(r => r.Failed == 1 && r.GaveUp == 0);
        _now += LivestreamMonitorService.GoneLimit;
        (await monitor.CheckNowAsync()).Should().Match<LivestreamCheckResult>(r => r.Failed == 0 && r.GaveUp == 1);

        (await ReloadAsync(video)).LiveStatus.Should().Be(becomes);
        _queue.Invocations.Should().NotContain(i => i.Method.Name == nameof(IDownloadQueueManager.AddToQueueAsync), "there is nothing left to download");
        _shown.Should().BeEmpty();
    }

    [Fact]
    public async Task StreamThatComesBack_OrOnlyFailsForTheNetwork_ShouldStayWatched()
    {
        var video = await AddStreamAsync(VideoLiveStatus.Live, "back001");
        var monitor = Monitor();
        void Fail(string error) => _answers[video.Url] = () => new RunResult<VideoData>(false, [error], null!);

        Fail("ERROR: [youtube] x: Video unavailable");
        await monitor.CheckNowAsync();
        _now += TimeSpan.FromHours(2);
        Answer(video, LiveStatus.IsLive);
        await monitor.CheckNowAsync();
        _now += TimeSpan.FromHours(2);
        Fail("ERROR: [youtube] x: Video unavailable");
        (await monitor.CheckNowAsync()).GaveUp.Should().Be(0, "it was there in between");

        Fail("ERROR: [youtube] x: Unable to download webpage: getaddrinfo failed");
        _now += TimeSpan.FromHours(1);
        await monitor.CheckNowAsync();
        _now += TimeSpan.FromDays(2);
        (await monitor.CheckNowAsync()).GaveUp.Should().Be(0);
        (await ReloadAsync(video)).LiveStatus.Should().Be(VideoLiveStatus.Live);
    }

    private LivestreamMonitorService MonitorWithAutoDownload(ISubscriptionService check)
    {
        _subscriptions.Setup(s => s.GetChannelByIdAsync(It.IsAny<int>())).Returns((int id) => _channels.GetByIdAsync(id));
        return new LivestreamMonitorService(_videos, check, _notifications.Object, _recorder.Object, _queue.Object, _settings,
            () => _now, title => new RecordingLog(title, _operations), Browser(), null,
            new AutoDownloadService(_subscriptions.Object, _queue.Object, Mock.Of<IPlaylistRepository>(), null, _settings));
    }

    private int TimesQueued(Video video) => _queue.Invocations.Count(i =>
        i.Method.Name == nameof(IDownloadQueueManager.AddToQueueAsync) && Equals(i.Arguments[0], video.Url));

    [Theory]
    [InlineData(true, false, null, StreamEndAction.Automatic, 1)]
    [InlineData(true, false, null, StreamEndAction.DoNothing, 1)]
    [InlineData(false, false, null, StreamEndAction.Automatic, 0)]
    [InlineData(false, false, null, StreamEndAction.DownloadFinished, 1)]
    [InlineData(true, true, null, StreamEndAction.DownloadFinished, 0)]
    [InlineData(true, false, false, StreamEndAction.Automatic, 0)]
    [InlineData(false, false, true, StreamEndAction.DoNothing, 1)]
    public async Task PremiereThatHasAired_DownloadsLikeANewVideo(bool autoDownload, bool dontDownload, bool? choice, StreamEndAction whenEnded, int queued)
    {
        _settings.Livestreams.WhenStreamEnds = whenEnded;
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "premiere001", autoDownload, dontDownload: dontDownload);
        await _videos.SetLivestreamActionsAsync(video.Id, LivestreamActions.Default with { DownloadWhenEnded = choice });
        Answer(video, LiveStatus.NotLive);
        using var monitor = MonitorWithAutoDownload(_subscriptions.Object);

        await monitor.CheckNowAsync();
        await monitor.CheckNowAsync();

        TimesQueued(video).Should().Be(queued);
        (await ReloadAsync(video)).LiveStatus.Should().Be(VideoLiveStatus.NotLive);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChannelCheckThatSeesTheAiredPremiereFirst_DownloadsItOnce(bool watch)
    {
        _settings.Livestreams.Watch = watch;
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "premiere002", autoDownload: true);
        var check = CheckSeeing(video, LiveStatus.NotLive);
        using var monitor = MonitorWithAutoDownload(check);

        await check.CheckChannelForNewVideosAsync(video.ChannelId!.Value);
        await monitor.LastChange;
        await check.CheckChannelForNewVideosAsync(video.ChannelId!.Value);
        await monitor.LastChange;

        TimesQueued(video).Should().Be(1);
        (await ReloadAsync(video)).LiveStatus.Should().Be(VideoLiveStatus.NotLive);
    }

    [Theory]
    [InlineData(VideoLiveStatus.Upcoming)]
    [InlineData(VideoLiveStatus.Live)]
    public async Task ChannelListWithoutAStatus_LeavesTheStreamToTheWatcher(VideoLiveStatus status)
    {
        var video = await AddStreamAsync(status, "nostatus001", autoDownload: true);
        var check = CheckSeeing(video, LiveStatus.None);
        using var monitor = MonitorWithAutoDownload(check);

        await check.CheckChannelForNewVideosAsync(video.ChannelId!.Value);
        await monitor.LastChange;

        (await ReloadAsync(video)).LiveStatus.Should().Be(status);
        TimesQueued(video).Should().Be(0);
    }

    [Fact]
    public async Task NotificationsOff_ShouldStillUpdateTheStatusButShowNothing()
    {
        _settings.Livestreams.NotifyOnStart = false;
        _settings.Livestreams.NotifyOnEnd = false;
        var starting = await AddStreamAsync(VideoLiveStatus.Upcoming, "upcoming003");
        var ending = await AddStreamAsync(VideoLiveStatus.Live, "livenow0003");
        Answer(starting, LiveStatus.IsLive);
        Answer(ending, LiveStatus.WasLive);

        await Monitor().CheckNowAsync();

        (await ReloadAsync(starting)).LiveStatus.Should().Be(VideoLiveStatus.Live);
        (await ReloadAsync(ending)).LiveStatus.Should().Be(VideoLiveStatus.WasLive);
        _shown.Should().BeEmpty();
    }

    [Fact]
    public async Task PinnedRoute_ShouldBeUsedForTheCheck()
    {
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "upcoming004", route: "Proton 2");
        Answer(video, LiveStatus.IsUpcoming);

        await Monitor().CheckNowAsync();

        _fetches.Should().ContainSingle().Which.Should().Be((video.Url, "Proton 2"));
    }

    [Fact]
    public async Task FailedCheck_ShouldKeepTheStatus()
    {
        var video = await AddStreamAsync(VideoLiveStatus.Live, "livenow0005");
        _answers[video.Url] = () => new RunResult<VideoData>(false, ["ERROR: [youtube] Connection timed out"], null!);

        var result = await Monitor().CheckNowAsync();

        result.Failed.Should().Be(1);
        (await ReloadAsync(video)).LiveStatus.Should().Be(VideoLiveStatus.Live);
        _operations.Should().BeEmpty("nothing changed");
    }

    [Fact]
    public async Task NotStartedError_ShouldKeepAnUpcomingStreamWithItsStartTime()
    {
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "upcoming006");
        _answers[video.Url] = () => new RunResult<VideoData>(false, ["ERROR: [youtube] upcoming006: This live event will begin in 90 minutes."], null!);

        var result = await Monitor().CheckNowAsync();

        result.Failed.Should().Be(0);
        var saved = await ReloadAsync(video);
        saved.LiveStatus.Should().Be(VideoLiveStatus.Upcoming);
        saved.LiveStartsAt.Should().Be(_now.AddMinutes(90));
    }

    [Theory]
    [InlineData(AutoRecordMode.AutoDownloadChannels, true, true)]
    [InlineData(AutoRecordMode.AutoDownloadChannels, false, false)]
    [InlineData(AutoRecordMode.AllChannels, false, true)]
    [InlineData(AutoRecordMode.Off, true, false)]
    public async Task GoingLive_ShouldRecordAsTheSettingSays(AutoRecordMode mode, bool autoDownload, bool records)
    {
        _settings.Livestreams.AutoRecord = mode;
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "upcoming007", autoDownload);
        Answer(video, LiveStatus.IsLive);

        await Monitor().CheckNowAsync();

        _recorder.Verify(r => r.RecordAsync(It.Is<Video>(v => v.Id == video.Id)), records ? Times.Once() : Times.Never());
        _shown.Single().SecondaryActionText.Should().Be(records ? null : "Record", "a stream being recorded needs no Record button");
    }

    [Theory]
    [InlineData(AutoRecordMode.AutoDownloadChannels)]
    [InlineData(AutoRecordMode.AllChannels)]
    public async Task GoingLive_OfADontDownloadChannel_ShouldNotRecord(AutoRecordMode mode)
    {
        _settings.Livestreams.AutoRecord = mode;
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "upcoming017", autoDownload: true, dontDownload: true);
        Answer(video, LiveStatus.IsLive);

        await Monitor().CheckNowAsync();

        _recorder.Verify(r => r.RecordAsync(It.IsAny<Video>()), Times.Never);
    }

    [Theory]
    [InlineData(StreamEndAction.Automatic)]
    [InlineData(StreamEndAction.DownloadFinished)]
    public async Task EndedStream_OfADontDownloadChannel_ShouldNotDownload(StreamEndAction action)
    {
        _settings.Livestreams.WhenStreamEnds = action;
        var video = await AddStreamAsync(VideoLiveStatus.Live, "livenow0018", autoDownload: true, dontDownload: true);
        Answer(video, LiveStatus.WasLive);

        var result = await Monitor().CheckNowAsync();

        result.Queued.Should().Be(0);
        _queue.Verify(q => q.AddToQueueAsync(video.Url, It.IsAny<MakeItOffline.Avalonia.Models.DownloadPriority>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public async Task RecordOnTheNotification_ShouldRecordTheStream()
    {
        _settings.Livestreams.AutoRecord = AutoRecordMode.Off;
        var video = await AddStreamAsync(VideoLiveStatus.Upcoming, "upcoming008");
        Answer(video, LiveStatus.IsLive);
        await Monitor().CheckNowAsync();

        _shown.Single().OnSecondaryAction!();

        _recorder.Verify(r => r.RecordAsync(It.Is<Video>(v => v.Id == video.Id)), Times.Once);
    }

    [Theory]
    [InlineData(StreamEndAction.DoNothing, LiveRecordingState.None, false)]
    [InlineData(StreamEndAction.DoNothing, LiveRecordingState.Interrupted, false)]
    [InlineData(StreamEndAction.DownloadFinished, LiveRecordingState.None, true)]
    [InlineData(StreamEndAction.DownloadFinished, LiveRecordingState.Interrupted, true)]
    [InlineData(StreamEndAction.DownloadFinished, LiveRecordingState.Complete, false)]
    [InlineData(StreamEndAction.DownloadIfInterrupted, LiveRecordingState.None, false)]
    [InlineData(StreamEndAction.DownloadIfInterrupted, LiveRecordingState.Interrupted, true)]
    [InlineData(StreamEndAction.DownloadIfInterrupted, LiveRecordingState.Complete, false)]
    public async Task EndedStream_ShouldBeHandledAsTheSettingSays(StreamEndAction action, LiveRecordingState recording, bool downloads)
    {
        _settings.Livestreams.WhenStreamEnds = action;
        var video = await AddStreamAsync(VideoLiveStatus.Live, "livenow0009", route: "Proton 1");
        await _videos.SetLiveRecordingAsync(video.Id, recording);
        Answer(video, LiveStatus.WasLive);

        var result = await Monitor().CheckNowAsync();

        result.Queued.Should().Be(downloads ? 1 : 0);
        _queue.Verify(q => q.AddToQueueAsync(video.Url, MakeItOffline.Avalonia.Models.DownloadPriority.Normal, "Proton 1"),
            downloads ? Times.Once() : Times.Never());
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Automatic_ShouldDownloadTheFinishedVideoOnlyForAutoDownloadChannels(bool autoDownload, bool downloads)
    {
        var video = await AddStreamAsync(VideoLiveStatus.Live, "livenow0010", autoDownload);
        Answer(video, LiveStatus.WasLive);

        await Monitor().CheckNowAsync();

        _queue.Verify(q => q.AddToQueueAsync(video.Url, It.IsAny<MakeItOffline.Avalonia.Models.DownloadPriority>(), It.IsAny<string?>()),
            downloads ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task StillProcessing_ShouldWaitAndDownloadOnceTheFinishedVideoIsReady()
    {
        _settings.Livestreams.WhenStreamEnds = StreamEndAction.DownloadFinished;
        var video = await AddStreamAsync(VideoLiveStatus.Live, "livenow0011");
        Answer(video, LiveStatus.PostLive);
        var monitor = Monitor();

        await monitor.CheckNowAsync();
        (await ReloadAsync(video)).LiveStatus.Should().Be(VideoLiveStatus.PostLive);
        await monitor.CheckNowAsync();
        _queue.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<MakeItOffline.Avalonia.Models.DownloadPriority>(), It.IsAny<string?>()), Times.Never);

        Answer(video, LiveStatus.WasLive);
        await monitor.CheckNowAsync();

        (await ReloadAsync(video)).LiveStatus.Should().Be(VideoLiveStatus.WasLive);
        _queue.Verify(q => q.AddToQueueAsync(video.Url, It.IsAny<MakeItOffline.Avalonia.Models.DownloadPriority>(), It.IsAny<string?>()), Times.Once);
    }

    [Fact]
    public async Task StillProcessingAfterTwelveHours_ShouldBeHandledAsFinished()
    {
        _settings.Livestreams.WhenStreamEnds = StreamEndAction.DownloadFinished;
        var video = await AddStreamAsync(VideoLiveStatus.PostLive, "postlive001");
        Answer(video, LiveStatus.PostLive);
        var monitor = Monitor();

        _now = _now.AddHours(13);
        await monitor.CheckNowAsync();

        (await ReloadAsync(video)).LiveStatus.Should().Be(VideoLiveStatus.WasLive);
        _queue.Verify(q => q.AddToQueueAsync(video.Url, It.IsAny<MakeItOffline.Avalonia.Models.DownloadPriority>(), It.IsAny<string?>()), Times.Once);
    }

    [Fact]
    public async Task InterruptedRecording_OfASimulatedVideo_ShouldStayItsFile()
    {
        _settings.Livestreams.WhenStreamEnds = StreamEndAction.DownloadFinished;
        var video = await AddStreamAsync(VideoLiveStatus.Live, "livenow0013");
        var recording = Path.Combine(_folder, "Stream livenow0013.ts");
        await File.WriteAllTextAsync(recording, "recorded part");
        var tracked = (await _videos.GetByIdForEditAsync(video.Id))!;
        tracked.FilePath = recording;
        tracked.Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete;
        tracked.LiveRecording = LiveRecordingState.Interrupted;
        tracked.AlwaysSimulate = true;
        await _videos.UpdateAsync(tracked);
        Answer(video, LiveStatus.WasLive);

        await Monitor().CheckNowAsync();

        File.Exists(recording).Should().BeTrue();
        (await ReloadAsync(video)).Should().BeEquivalentTo(new { FilePath = recording, Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete });
    }

    [Fact]
    public async Task CompleteRecording_OfAStreamChosenToBeDownloaded_ShouldBeKeptBesideTheFinishedVideo()
    {
        _settings.Livestreams.WhenStreamEnds = StreamEndAction.DoNothing;
        var video = await AddStreamAsync(VideoLiveStatus.PostLive, "livenow0014", route: "Proton 1");
        var recording = Path.Combine(_folder, "Stream livenow0014.ts");
        await File.WriteAllTextAsync(recording, "recorded");
        var tracked = (await _videos.GetByIdForEditAsync(video.Id))!;
        tracked.FilePath = recording;
        tracked.Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete;
        tracked.LiveRecording = LiveRecordingState.Complete;
        await _videos.UpdateAsync(tracked);
        await _videos.SetLivestreamActionsAsync(video.Id, LivestreamActions.Default with { DownloadWhenEnded = true });
        Answer(video, LiveStatus.WasLive);

        (await Monitor().CheckNowAsync()).Queued.Should().Be(1);

        File.Exists(Path.Combine(_folder, $"Stream livenow0014{LiveRecordingFiles.Suffix}.ts")).Should().BeTrue();
        (await ReloadAsync(video)).FilePath.Should().BeNull();
        _queue.Verify(q => q.AddToQueueAsync(video.Url, MakeItOffline.Avalonia.Models.DownloadPriority.Normal, "Proton 1", null, null, false, null,
            It.Is<MakeItOffline.Avalonia.Models.DownloadChoices>(c => c.IsRedownload)), Times.Once);
    }

    [Fact]
    public async Task InterruptedRecording_ShouldBeKeptBesideTheFinishedVideoAndNotOverwritten()
    {
        _settings.Livestreams.WhenStreamEnds = StreamEndAction.DownloadFinished;
        var video = await AddStreamAsync(VideoLiveStatus.Live, "livenow0012");
        var recording = Path.Combine(_folder, "Stream livenow0012.ts");
        await File.WriteAllTextAsync(recording, "recorded part");
        var tracked = (await _videos.GetByIdForEditAsync(video.Id))!;
        tracked.FilePath = recording;
        tracked.Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete;
        tracked.LiveRecording = LiveRecordingState.Interrupted;
        await _videos.UpdateAsync(tracked);
        Answer(video, LiveStatus.WasLive);

        await Monitor().CheckNowAsync();

        var aside = Path.Combine(_folder, $"Stream livenow0012{LiveRecordingFiles.Suffix}.ts");
        File.Exists(aside).Should().BeTrue();
        (await File.ReadAllTextAsync(aside)).Should().Be("recorded part");
        File.Exists(recording).Should().BeFalse("the finished video downloads under the video's own name");
        var saved = await ReloadAsync(video);
        saved.FilePath.Should().BeNull();
        saved.Status.Should().Be(MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued);
        _queue.Verify(q => q.AddToQueueAsync(video.Url, It.IsAny<MakeItOffline.Avalonia.Models.DownloadPriority>(), It.IsAny<string?>()), Times.Once);
        MisplacedVideoMover.CompanionFiles(Path.Combine(_folder, "Stream livenow0012.mp4"))
            .Should().Contain(aside, "the kept recording moves with the video");
    }

    [Fact]
    public async Task ManyWatchedStreams_ShouldBeCheckedAtMostFiftyAtATime()
    {
        for (var i = 0; i < LivestreamMonitorService.MaxPerTick + 5; i++)
            await AddStreamAsync(VideoLiveStatus.Upcoming, $"upcoming{i:000}x", startsAt: _now.AddHours(1 + i));

        var result = await Monitor().CheckNowAsync();

        result.Watched.Should().Be(LivestreamMonitorService.MaxPerTick);
        _fetches.Should().HaveCount(LivestreamMonitorService.MaxPerTick);
    }

    private sealed class RecordingLog(string title, List<string> operations) : IOperationLog
    {
        public void Line(string text) { }
        public void Progress(int done, int total) { }
        public void Finish(bool success, string summary) => operations.Add($"{title}: {summary}");
    }
}
