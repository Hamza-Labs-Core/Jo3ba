using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;
using DownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;
using LibraryStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Custom downloads run with the real library, queue, livestream recorder and download service: what they record, what
/// a second run looks at again, and what the check's operation says afterwards. Only yt-dlp is faked.
/// </summary>
public sealed class CustomDownloadRunTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "CustomDownloadRuns", Guid.NewGuid().ToString("N"));
    private readonly AppSettings _settings = new();
    private readonly FakeYtDlpRunner _ytDlp = new();
    private readonly Dictionary<string, VideoData> _site = [];
    private TestDbContextFactory _factory = null!;
    private VideoRepository _videos = null!;
    private SubscriptionService _subscriptions = null!;
    private DownloadService _downloads = null!;
    private DownloadQueueManager _queue = null!;
    private Channel _channel = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _settings.DownloadFolder = _folder;
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        await using (var context = new MakeItOfflineDbContext(options))
            await context.Database.EnsureCreatedAsync();
        _factory = new TestDbContextFactory(options);
        _videos = new VideoRepository(_factory);
        var channels = new ChannelRepository(_factory);
        _ytDlp.FetchHandler = (url, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], _site[url]));
        _subscriptions = new SubscriptionService(channels, new PlaylistRepository(_factory), _videos, _settings, _ytDlp);
        var logger = new TestLoggerService();
        _downloads = new DownloadService(_settings, _videos, logger, null, _ytDlp, null);
        _queue = new DownloadQueueManager(new DownloadQueueRepository(_factory), _downloads, logger, new DownloadThrottleService(_settings, logger), _settings)
        {
            AcquireTerminalAsync = _ => Task.FromResult<TerminalInstance?>(null)
        };
        await TestWait.ForAsync(_queue.QueueLoaded);
        await _queue.PauseAllAsync();
        _channel = await channels.AddAsync(new Channel { Url = "https://www.youtube.com/@one", Name = "One", IsSubscribed = true, VpnRoute = VpnRoutes.Direct, CreatedAt = DateTime.UtcNow });
    }

    public async Task DisposeAsync()
    {
        await _queue.StopQueueAsync();
        _connection.Dispose();
        Directory.Delete(_folder, true);
    }

    private CustomDownloadRunner Runner(IChannelCheckRunner? checks = null) =>
        new(_subscriptions, checks, _queue, new FolderRepository(_factory), new TestLoggerService(), new LivestreamRecorder(_queue, _videos));

    private static string Url(string id) => $"https://www.youtube.com/watch?v={id}";

    private Task<Video> AddVideoAsync(string id, VideoLiveStatus status = VideoLiveStatus.NotLive) => _videos.AddAsync(new Video
    {
        Url = Url(id),
        Title = id,
        ChannelId = _channel.Id,
        LiveStatus = status,
        Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued,
        CreatedAt = DateTime.UtcNow
    });

    private CustomDownload Set(CustomDownloadLivestreams livestreams, bool subtitles = false)
    {
        var set = new CustomDownload { Name = "Mine", CheckFirst = false, Livestreams = livestreams, OnlyWithSubtitles = subtitles };
        _settings.CustomDownloads.Add(set);
        return set;
    }

    private async Task<CustomDownloadOutcome> RunAsync(CustomDownload set, CustomDownloadRunOptions? options = null)
    {
        var outcome = await Runner().RunAsync(set, CustomDownloadTargets.Channel(_channel.Id), options: options);
        await (options?.Run?.CompleteAsync() ?? Task.CompletedTask);
        return outcome;
    }

    /// <summary>Downloads everything waiting in the queue, as the queue does.</summary>
    private async Task DownloadQueuedAsync()
    {
        foreach (var item in _queue.QueueItems.Where(q => q.Status == DownloadStatus.Queued).ToList())
            await _downloads.DownloadVideoAsync(item, null);
    }

    // ===== Videos in a library folder by themselves, and those of no channel or playlist =====

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FolderVideos_ShouldBeQueued_ButAScheduleShouldLeaveOutWhatFailedTodayOrWasCancelled(bool scheduled)
    {
        int parent, child;
        await using (var db = _factory.CreateDbContext())
        {
            var folder = new Folder { Name = "Parent", CreatedAt = DateTime.UtcNow };
            db.Folders.Add(folder);
            await db.SaveChangesAsync();
            var sub = new Folder { Name = "Child", ParentFolderId = folder.Id, CreatedAt = DateTime.UtcNow };
            db.Folders.Add(sub);
            await db.SaveChangesAsync();
            (parent, child) = (folder.Id, sub.Id);
            Video In(string id, int? folderId, LibraryStatus status = LibraryStatus.Queued, string? error = null) =>
                new() { Url = Url(id), Title = id, FolderId = folderId, Status = status, ErrorMessage = error, CreatedAt = DateTime.UtcNow };
            db.Videos.AddRange(In("in-parent", parent), In("in-child", child), In("elsewhere", null),
                In("cancelled", child, LibraryStatus.Cancelled), In("gone", child, LibraryStatus.Failed, "[VideoUnavailable] gone"),
                In("failed-now", child, LibraryStatus.Failed), In("failed-before", child, LibraryStatus.Failed));
            db.DownloadQueue.AddRange(
                new DownloadQueueItem { QueueId = Guid.NewGuid(), Url = Url("failed-now"), Status = LibraryStatus.Failed, QueuedDate = DateTime.UtcNow.AddDays(-9), CompletedDate = DateTime.UtcNow.AddHours(-1) },
                new DownloadQueueItem { QueueId = Guid.NewGuid(), Url = Url("failed-before"), Status = LibraryStatus.Failed, QueuedDate = DateTime.UtcNow.AddDays(-9), CompletedDate = DateTime.UtcNow.AddDays(-2) });
            await db.SaveChangesAsync();
        }

        await Runner().RunAsync(Set(CustomDownloadLivestreams.All), CustomDownloadTargets.Folder(parent), options: new CustomDownloadRunOptions { SkipDontCheck = scheduled });

        string[] expected = scheduled
            ? ["in-parent", "in-child", "failed-before"]
            : ["in-parent", "in-child", "failed-before", "failed-now", "cancelled", "gone"];
        _queue.QueueItems.Where(q => q.Status == DownloadStatus.Queued || q.Status == DownloadStatus.Paused).Select(q => q.Url)
            .Should().BeEquivalentTo(expected.Select(Url));
    }

    [Fact]
    public async Task All_ShouldTakeTheVideosOfNoChannelOrPlaylist_Once()
    {
        await AddVideoAsync("of-channel");
        await _videos.AddAsync(new Video { Url = Url("alone"), Title = "alone", Status = LibraryStatus.Queued, CreatedAt = DateTime.UtcNow });

        var outcome = await Runner().RunAsync(Set(CustomDownloadLivestreams.All), CustomDownloadTargets.All);

        outcome.Queued.Should().Be(2);
        outcome.Videos.Should().Be(1);
        _queue.QueueItems.Select(q => q.Url).Should().BeEquivalentTo([Url("of-channel"), Url("alone")]);
    }

    private async Task<int> AddProfileAsync()
    {
        await using var db = _factory.CreateDbContext();
        var profile = new DownloadProfile { Name = "Small" };
        db.DownloadProfiles.Add(profile);
        await db.SaveChangesAsync();
        return profile.Id;
    }

    // ===== Recordings =====

    [Fact]
    public async Task Recordings_ShouldUseTheSetsProfile_AndStopAtTheSchedulesLimits()
    {
        var first = await AddVideoAsync("livenow0001", VideoLiveStatus.Live);
        var second = await AddVideoAsync("livenow0002", VideoLiveStatus.Live);
        var set = Set(CustomDownloadLivestreams.OnlyBroadcasting);
        set.ProfileId = await AddProfileAsync();
        DownloadBatch? batch = null;

        var outcome = await RunAsync(set, new CustomDownloadRunOptions
        {
            Run = new LimitedRun(new BatchLimits(MaxVideos: 1, SpeedLimitKbps: 300, Priority: DownloadPriority.Low), downloads: true)
            {
                OnBatch = b => batch = b
            }
        });

        outcome.Queued.Should().Be(2);
        _queue.QueueItems.Should().HaveCount(2).And.OnlyContain(q => q.IsLiveRecording && q.ProfileId == set.ProfileId &&
            q.SpeedLimitKbps == 300 && q.Priority == DownloadPriority.Low && q.BatchId == batch!.Id);

        _queue.QueueItems[0].Status = DownloadStatus.Complete;
        await _queue.EnforceBatchLimitsAsync();

        batch!.Stop!.RemovedUrls.Should().ContainSingle();
        _queue.QueueItems.Should().ContainSingle("the schedule stops after one video");
        var left = batch.Stop.RemovedUrls[0] == first.Url ? first : second;
        (await _videos.GetByIdAsync(left.Id))!.LiveRecording.Should().Be(LiveRecordingState.None, "it will not be recorded");
    }

    [Fact]
    public async Task Recordings_AndVideosOfAChannel_ShouldShareTheSchedulesNumberOfVideos()
    {
        await AddVideoAsync("livenow0001", VideoLiveStatus.Live);
        await AddVideoAsync("ordinary001");

        await RunAsync(Set(CustomDownloadLivestreams.All), new CustomDownloadRunOptions { Run = new LimitedRun(new BatchLimits(MaxVideos: 1), downloads: true) });

        _queue.QueueItems.Select(q => (q.Url, q.IsLiveRecording)).Should().Equal((Url("livenow0001"), true), (Url("ordinary001"), false));
        _queue.QueueItems.Select(q => q.BatchId).Distinct().Should().ContainSingle().Which.Should().NotBeNull();
    }

    [Theory]
    [InlineData(CustomDownloadLivestreams.All, true)]
    [InlineData(CustomDownloadLivestreams.Only, true)]
    [InlineData(CustomDownloadLivestreams.SkipFinished, true)]
    [InlineData(CustomDownloadLivestreams.OnlyBroadcasting, true)]
    [InlineData(CustomDownloadLivestreams.Skip, false)]
    [InlineData(CustomDownloadLivestreams.SkipBroadcasting, false)]
    [InlineData(CustomDownloadLivestreams.OnlyFinished, false)]
    public async Task LiveStreams_ShouldBeRecordedOnce_ByEveryChoiceThatTakesThem(CustomDownloadLivestreams choice, bool recorded)
    {
        await AddVideoAsync("livenow0001", VideoLiveStatus.Live);
        var set = Set(choice);

        var first = await RunAsync(set);
        var second = await RunAsync(set);

        first.Queued.Should().Be(recorded ? 1 : 0);
        second.Queued.Should().Be(0);
        second.AlreadyQueued.Should().Be(recorded ? 1 : 0);
        _queue.QueueItems.Select(q => q.IsLiveRecording).Should().Equal(recorded ? [true] : Array.Empty<bool>());
    }

    // ===== A second run of a set with filters =====

    [Theory]
    [InlineData(CustomDownloadLivestreams.Skip, LiveStatus.WasLive, VideoLiveStatus.WasLive)]
    [InlineData(CustomDownloadLivestreams.Only, LiveStatus.NotLive, VideoLiveStatus.NotLive)]
    public async Task SecondRun_ShouldNotLookAgainAtWhatTheFiltersLeftOut(CustomDownloadLivestreams choice, LiveStatus onSite, VideoLiveStatus saved)
    {
        var video = await AddVideoAsync("leftout0001");
        _site[video.Url] = new VideoData { Title = "Left out", LiveStatus = onSite };
        var set = Set(choice);
        (await RunAsync(set)).Queued.Should().Be(1, "nothing is known of it yet");
        await DownloadQueuedAsync();
        _ytDlp.FetchCalls.Should().ContainSingle();

        var second = await RunAsync(set);
        await DownloadQueuedAsync();

        second.Queued.Should().Be(0);
        _ytDlp.FetchCalls.Should().ContainSingle("its details are known to fail the filter");
        (await _videos.GetByIdAsync(video.Id))!.LiveStatus.Should().Be(saved);
    }

    [Fact]
    public async Task AChosenVideoWithoutAnAddress_ShouldNotBeQueued()
    {
        var ordinary = await AddVideoAsync("ordinary001");

        var outcome = await Runner().RunAsync(Set(CustomDownloadLivestreams.All),
            CustomDownloadTargets.ForVideos([new Video { Url = string.Empty, Title = "Home video" }, ordinary]));

        outcome.Queued.Should().Be(1);
        _queue.QueueItems.Should().ContainSingle(q => q.Url == ordinary.Url);
    }

    [Fact]
    public async Task SecondRun_WithOtherFilters_ShouldLookAgain()
    {
        var video = await AddVideoAsync("leftout0001");
        _site[video.Url] = new VideoData { Title = "Left out", LiveStatus = LiveStatus.NotLive };
        var set = Set(CustomDownloadLivestreams.Only);
        await RunAsync(set);
        await DownloadQueuedAsync();

        set.Livestreams = CustomDownloadLivestreams.Skip;

        (await RunAsync(set)).Queued.Should().Be(1);
    }

    [Fact]
    public async Task AFilterThatOneSetHas_ShouldNotKeepTheVideoFromAnother()
    {
        var video = await AddVideoAsync("leftout0001");
        _site[video.Url] = new VideoData { Title = "Left out", LiveStatus = LiveStatus.NotLive };
        await RunAsync(Set(CustomDownloadLivestreams.Only));
        await DownloadQueuedAsync();

        (await RunAsync(Set(CustomDownloadLivestreams.OnlyFinished))).Queued.Should().Be(1, "this set has not looked at it");
    }

    [Fact]
    public async Task AVideoWithoutSubtitles_ShouldBeLookedAtAgain_ButNotBeforeADay()
    {
        var video = await AddVideoAsync("nosubs00001");
        _site[video.Url] = new VideoData { Title = "No subtitles", LiveStatus = LiveStatus.NotLive };
        var set = Set(CustomDownloadLivestreams.All, subtitles: true);
        await RunAsync(set);
        await DownloadQueuedAsync();

        var soon = await RunAsync(set);
        await AgeLeftOutAsync(TimeSpan.FromHours(25));
        var later = await RunAsync(set);

        soon.Queued.Should().Be(0);
        soon.LeftOut.Should().Be(1);
        soon.Describe(set).Should().Contain("1 left out by its subtitle or livestream choice");
        later.Queued.Should().Be(1, "subtitles can be added later");
    }

    [Fact]
    public async Task AStreamLeftOutWhileLive_ShouldBeTakenOnceItEnded()
    {
        var video = await AddVideoAsync("stream00001");
        _site[video.Url] = new VideoData { Title = "Stream", LiveStatus = LiveStatus.IsLive };
        var set = Set(CustomDownloadLivestreams.OnlyFinished);
        await RunAsync(set);
        await DownloadQueuedAsync();
        (await _videos.GetByIdAsync(video.Id))!.LiveStatus.Should().Be(VideoLiveStatus.Live);
        (await RunAsync(set)).Queued.Should().Be(0);

        await _videos.UpdateLiveStatusAsync(video.Id, VideoLiveStatus.WasLive, null);

        (await RunAsync(set)).Queued.Should().Be(1, "the livestream watcher saw its end");
    }

    [Fact]
    public async Task AStreamLeftOutWhileLive_ShouldBeLookedAtAgainAfterADay_AlsoWithoutTheWatcher()
    {
        var video = await AddVideoAsync("stream00001");
        _site[video.Url] = new VideoData { Title = "Stream", LiveStatus = LiveStatus.IsLive };
        var set = Set(CustomDownloadLivestreams.SkipBroadcasting);
        await RunAsync(set);
        await DownloadQueuedAsync();
        (await RunAsync(set)).Queued.Should().Be(0);

        await AgeLeftOutAsync(TimeSpan.FromHours(25));

        (await RunAsync(set)).Queued.Should().Be(1);
    }

    [Fact]
    public async Task NotALivestream_ChosenForAVideo_ShouldStay()
    {
        var video = await AddVideoAsync("stream00001");
        await _videos.CorrectLiveStatusAsync(video.Id, isStream: false);
        _site[video.Url] = new VideoData { Title = "Stream", LiveStatus = LiveStatus.IsLive };
        var set = Set(CustomDownloadLivestreams.Skip);
        await RunAsync(set);
        await DownloadQueuedAsync();

        (await _videos.GetByIdAsync(video.Id))!.LiveStatus.Should().Be(VideoLiveStatus.NotLive);
        (await RunAsync(set)).Queued.Should().Be(0);
    }

    [Fact]
    public async Task AnEndedStream_KnownInTheLibrary_ShouldBeLeftOutWithoutLooking()
    {
        await AddVideoAsync("waslive0001", VideoLiveStatus.WasLive);

        var outcome = await RunAsync(Set(CustomDownloadLivestreams.SkipFinished));

        outcome.Queued.Should().Be(0);
        outcome.LeftOut.Should().Be(1);
    }

    [Fact]
    public async Task APlaylist_ShouldLeaveOutWhatItLeftOutBefore()
    {
        var video = await AddVideoAsync("leftout0001");
        _site[video.Url] = new VideoData { Title = "Left out", LiveStatus = LiveStatus.NotLive };
        var playlists = new PlaylistRepository(_factory);
        var playlist = await playlists.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=p", Name = "List", IsSubscribed = true, CreatedAt = DateTime.UtcNow });
        await playlists.AddVideosAsync(playlist.Id, [video.Id]);
        var set = Set(CustomDownloadLivestreams.Only);
        await Runner().RunAsync(set, CustomDownloadTargets.Playlist(playlist.Id));
        await DownloadQueuedAsync();

        var second = await Runner().RunAsync(set, CustomDownloadTargets.Playlist(playlist.Id));

        second.Queued.Should().Be(0);
        second.LeftOut.Should().Be(1);
    }

    // ===== A channel that adds no videos to the library =====

    /// <summary>The channel lists an ordinary video, an ended stream and a stream that is live, none with a library row.</summary>
    private async Task<IChannelCheckRunner> AddNoVideosAsync()
    {
        await _subscriptions.SetChannelDontAddVideosAsync(_channel.Id, true);
        _site[_channel.Url] = new VideoData
        {
            Title = "One",
            Entries =
            [
                new VideoData { ID = "ordinary001", Title = "Ordinary" },
                new VideoData { ID = "waslive0001", Title = "Ended", LiveStatus = LiveStatus.WasLive },
                new VideoData { ID = "livenow0001", Title = "Live", LiveStatus = LiveStatus.IsLive }
            ]
        };
        _ytDlp.FetchHandler = (url, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], _site[url.StartsWith(_channel.Url) ? _channel.Url : url]));
        var checks = new Mock<IChannelCheckRunner>();
        checks.Setup(c => c.CheckChannelAsync(_channel.Id, CheckTrigger.UserDownload, It.IsAny<CancellationToken>())).Returns(async () =>
            new ChannelCheckRun(new OperationHistoryEntry { VpnRoute = VpnRoutes.Direct }, await _subscriptions.CheckChannelForNewVideosStreamingAsync(_channel.Id, _ => { })));
        checks.Setup(c => c.CheckChannelAsync(_channel.Id, CheckTrigger.UserDownload, It.IsAny<LimitedRun>(), It.IsAny<CancellationToken>())).Returns(async () =>
            new ChannelCheckRun(new OperationHistoryEntry { VpnRoute = VpnRoutes.Direct }, await _subscriptions.CheckChannelForNewVideosStreamingAsync(_channel.Id, _ => { })));
        return checks.Object;
    }

    [Theory]
    [InlineData(CustomDownloadLivestreams.All, "ordinary001,waslive0001", 0)]
    [InlineData(CustomDownloadLivestreams.Only, "waslive0001", 1)]
    [InlineData(CustomDownloadLivestreams.OnlyFinished, "waslive0001", 1)]
    [InlineData(CustomDownloadLivestreams.OnlyBroadcasting, "", 2)]
    [InlineData(CustomDownloadLivestreams.Skip, "ordinary001", 1)]
    [InlineData(CustomDownloadLivestreams.SkipFinished, "ordinary001", 1)]
    public async Task AChannelThatAddsNoVideos_ShouldQueueOnlyWhatTheFiltersTake(CustomDownloadLivestreams choice, string queued, int leftOut)
    {
        var checks = await AddNoVideosAsync();

        var outcome = await Runner(checks).RunAsync(Set(choice), CustomDownloadTargets.Channel(_channel.Id));

        _queue.QueueItems.Select(q => q.Url).Should().BeEquivalentTo(queued.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Url));
        _queue.QueueItems.Where(q => !q.SkipLibrary || q.Unlisted == null || q.CustomDownloadId == null).Should().BeEmpty();
        outcome.LeftOut.Should().Be(leftOut);
        (await _factory.CreateDbContext().Videos.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVideoWithoutALibraryRow_ShouldNotBeLookedAtAgain_BeforeADay(bool limited)
    {
        var checks = await AddNoVideosAsync();
        _site[Url("ordinary001")] = new VideoData { Title = "No subtitles", LiveStatus = LiveStatus.NotLive };
        var set = Set(CustomDownloadLivestreams.Skip, subtitles: true);
        async Task<CustomDownloadOutcome> Again(CustomDownload which)
        {
            var run = new LimitedRun(limited ? new BatchLimits(MaxVideos: 5) : BatchLimits.None, downloads: true);
            var outcome = await Runner(checks).RunAsync(which, CustomDownloadTargets.Channel(_channel.Id), options: new CustomDownloadRunOptions { Run = run });
            await run.CompleteAsync();
            return outcome;
        }

        (await Again(set)).Queued.Should().Be(1, "nothing is known of it yet");
        await DownloadQueuedAsync();

        var soon = await Again(set);
        soon.Queued.Should().Be(0);
        soon.LeftOut.Should().Be(2, "the ended stream, and the video without subtitles");
        (await Again(Set(CustomDownloadLivestreams.Skip, subtitles: true))).Queued.Should().Be(1, "another set has not looked at it");
        await _queue.RemoveEndedAsync(Url("ordinary001"));
        foreach (var item in _queue.QueueItems.ToList())
            await _queue.RemoveFromQueueAsync(item.QueueId);

        await using (var db = _factory.CreateDbContext())
        {
            var at = DateTime.UtcNow - TimeSpan.FromHours(25);
            (await db.UnlistedLeftOuts.ExecuteUpdateAsync(s => s.SetProperty(m => m.LeftOutAt, at))).Should().Be(1);
        }

        (await Again(set)).Queued.Should().Be(1, "subtitles can be added later");
    }

    private async Task AgeLeftOutAsync(TimeSpan age)
    {
        await using var db = _factory.CreateDbContext();
        var at = DateTime.UtcNow - age;
        (await db.CustomDownloadLeftOuts.ExecuteUpdateAsync(s => s.SetProperty(m => m.LeftOutAt, at))).Should().Be(1);
    }

    // ===== Chosen videos =====

    [Fact]
    public async Task ChosenVideos_ShouldRecordTheLiveOne_AndLeaveOutTheUpcomingOne()
    {
        var live = await AddVideoAsync("livenow0001", VideoLiveStatus.Live);
        var upcoming = await AddVideoAsync("upcoming001", VideoLiveStatus.Upcoming);
        var ordinary = await AddVideoAsync("ordinary001");
        var set = Set(CustomDownloadLivestreams.All);
        set.ProfileId = await AddProfileAsync();

        var outcome = await Runner().RunAsync(set, CustomDownloadTargets.ForVideos([live, upcoming, ordinary]));

        _queue.QueueItems.Select(q => (q.Url, q.IsLiveRecording, q.ProfileId)).Should().BeEquivalentTo(
            [(live.Url, true, set.ProfileId), (ordinary.Url, false, set.ProfileId)]);
        outcome.Queued.Should().Be(2);
        outcome.NotStarted.Should().Be(1);
        outcome.Describe(set).Should().Contain("1 left out because the stream has not started yet");
    }

    [Fact]
    public async Task AChosenLiveVideo_ShouldBeLeftOut_ByAChoiceThatTakesNoLiveStreams()
    {
        var live = await AddVideoAsync("livenow0001", VideoLiveStatus.Live);

        var outcome = await Runner().RunAsync(Set(CustomDownloadLivestreams.SkipBroadcasting), CustomDownloadTargets.ForVideos([live]));

        _queue.QueueItems.Should().BeEmpty();
        outcome.LeftOut.Should().Be(1);
    }

    // ===== The check's operation =====

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckedChannel_ShouldSayOnItsOperationWhatWasQueued(bool limited)
    {
        var first = await AddVideoAsync("ordinary001");
        var second = await AddVideoAsync("ordinary002");
        var ended = await AddVideoAsync("waslive0001", VideoLiveStatus.WasLive);
        var operation = new OperationHistoryEntry { Description = "Found 3 new video(s) - click Download All to queue" };
        operation.AddFoundVideos([first, second, ended]);
        var checks = new Mock<IChannelCheckRunner>();
        checks.Setup(c => c.CheckChannelAsync(_channel.Id, It.IsAny<CheckTrigger>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChannelCheckRun(operation, new ChannelCheckResult { Success = true }));
        var set = Set(CustomDownloadLivestreams.SkipFinished);
        set.CheckFirst = true;

        checks.Setup(c => c.CheckChannelAsync(_channel.Id, It.IsAny<CheckTrigger>(), It.IsAny<LimitedRun>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChannelCheckRun(operation, new ChannelCheckResult { Success = true }));
        var run = limited ? new LimitedRun(new BatchLimits(MaxVideos: 1), downloads: true) : null;
        await Runner(checks.Object).RunAsync(set, CustomDownloadTargets.Channel(_channel.Id), options: new CustomDownloadRunOptions { Run = run });
        await (run?.CompleteAsync() ?? Task.CompletedTask);

        operation.Description.Should().Be(limited ? "Queued 2 of 2 videos (stops after 1 videos)" : "Queued 2 of 2 videos");
        operation.FoundVideos.Select(v => v.Url).Should().Equal(ended.Url);
        if (!limited)
            return;

        _queue.QueueItems[0].Status = DownloadStatus.Complete;
        await _queue.EnforceBatchLimitsAsync();

        operation.Description.Should().Be("Stopped after 1 videos (limit); 1 not downloaded");
        operation.FoundVideos.Should().HaveCount(2, "Download All can queue the one the limit left out");
    }

    // ===== Stopping =====

    [Fact]
    public async Task AStoppedRun_ShouldQueueNothingMore()
    {
        await AddVideoAsync("ordinary001");
        using var stop = new CancellationTokenSource();
        var checks = new Mock<IChannelCheckRunner>();
        checks.Setup(c => c.CheckChannelAsync(_channel.Id, It.IsAny<CheckTrigger>(), It.IsAny<CancellationToken>()))
            .Callback(stop.Cancel)
            .ReturnsAsync(new ChannelCheckRun(new OperationHistoryEntry(), new ChannelCheckResult { Success = false, ErrorMessage = "Cancelled by user" }));
        var set = Set(CustomDownloadLivestreams.All);
        set.CheckFirst = true;

        var run = () => Runner(checks.Object).RunAsync(set, CustomDownloadTargets.Channel(_channel.Id), stop.Token);

        await run.Should().ThrowAsync<OperationCanceledException>();
        _queue.QueueItems.Should().BeEmpty();
    }
}
