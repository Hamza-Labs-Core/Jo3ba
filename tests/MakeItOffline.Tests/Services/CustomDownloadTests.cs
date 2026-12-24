using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;
using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;
using UiDownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// DL58: named custom downloads (Tartube's custom downloads): their filters on subtitles and livestreams, their waits,
/// a mirror to download from first, and running one on channels, playlists and library folders.
/// </summary>
public sealed class CustomDownloadTests : IDisposable
{
    private const string VideoUrl = "https://www.youtube.com/watch?v=abc";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "CustomDownloads", Guid.NewGuid().ToString("N"));

    public CustomDownloadTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    // ===== Filters =====

    [Fact]
    public void WhyLeftOut_WithoutFilters_ShouldKeepEveryVideo()
    {
        var set = new CustomDownload { Name = "Plain" };

        set.HasFilters.Should().BeFalse();
        CustomDownloads.WhyLeftOut(set, new VideoData { LiveStatus = LiveStatus.WasLive }).Should().BeNull();
        CustomDownloads.WhyLeftOut(set, new VideoData()).Should().BeNull();
    }

    [Fact]
    public void WhyLeftOut_ShouldLeaveOutLivestreams_WhenTheSetSkipsThem()
    {
        var set = new CustomDownload { Name = "No streams", Livestreams = CustomDownloadLivestreams.Skip };

        CustomDownloads.WhyLeftOut(set, new VideoData { LiveStatus = LiveStatus.WasLive }).Should().Contain("No streams");
        CustomDownloads.WhyLeftOut(set, new VideoData { WasLive = true }).Should().NotBeNull("the older was_live field counts too");
        CustomDownloads.WhyLeftOut(set, new VideoData { LiveStatus = LiveStatus.NotLive }).Should().BeNull();
    }

    [Fact]
    public void WhyLeftOut_ShouldKeepOnlyLivestreams_WhenTheSetWantsOnlyThem()
    {
        var set = new CustomDownload { Name = "Streams", Livestreams = CustomDownloadLivestreams.Only };

        CustomDownloads.WhyLeftOut(set, new VideoData { LiveStatus = LiveStatus.WasLive }).Should().BeNull();
        CustomDownloads.WhyLeftOut(set, new VideoData { LiveStatus = LiveStatus.NotLive }).Should().Contain("Streams");
    }

    [Theory]
    [InlineData(CustomDownloadLivestreams.All, true, true, true, true, true)]
    [InlineData(CustomDownloadLivestreams.Skip, true, false, false, false, false)]
    [InlineData(CustomDownloadLivestreams.Only, false, true, true, true, true)]
    [InlineData(CustomDownloadLivestreams.SkipBroadcasting, true, false, false, true, true)]
    [InlineData(CustomDownloadLivestreams.SkipFinished, true, true, true, false, false)]
    [InlineData(CustomDownloadLivestreams.OnlyBroadcasting, false, true, true, false, false)]
    [InlineData(CustomDownloadLivestreams.OnlyFinished, false, false, false, true, true)]
    public void WhyLeftOut_ShouldTellBroadcastingFromFinishedLivestreams(CustomDownloadLivestreams choice,
        bool ordinary, bool upcoming, bool live, bool postLive, bool wasLive)
    {
        var set = new CustomDownload { Name = "S", Livestreams = choice };
        bool Keeps(LiveStatus status) => CustomDownloads.WhyLeftOut(set, new VideoData { LiveStatus = status }) == null;

        new[] { Keeps(LiveStatus.NotLive), Keeps(LiveStatus.IsUpcoming), Keeps(LiveStatus.IsLive), Keeps(LiveStatus.PostLive), Keeps(LiveStatus.WasLive) }
            .Should().Equal(ordinary, upcoming, live, postLive, wasLive);
    }

    [Theory]
    [InlineData(0, CustomDownloadLivestreams.All)]
    [InlineData(1, CustomDownloadLivestreams.Skip)]
    [InlineData(2, CustomDownloadLivestreams.Only)]
    public void SavedLivestreamChoices_ShouldKeepTheirMeaning(int saved, CustomDownloadLivestreams meaning)
    {
        System.Text.Json.JsonSerializer.Deserialize<CustomDownload>($$"""{"Name":"Old","Livestreams":{{saved}}}""")!
            .Livestreams.Should().Be(meaning);
    }

    [Fact]
    public async Task Run_OnlyBroadcasting_ShouldRecordTheLiveStreams_AndQueueNoOtherVideo()
    {
        var world = new World();
        world.Channels.Add(Channel(1, "One"));
        world.Pending[(1, null)] = [new PendingDownload("https://y/ordinary", null, null)];
        world.LiveNow[(1, null)] = [new Video { Url = "https://y/live", Title = "Live" }, new Video { Url = "https://y/recording", Title = "Recording" }];
        world.QueueItems.Add(new DownloadItem { Url = "https://y/recording", Status = UiDownloadStatus.Downloading });
        var set = new CustomDownload { Name = "Live only", Livestreams = CustomDownloadLivestreams.OnlyBroadcasting };

        var outcome = await world.Runner().RunAsync(set, CustomDownloadTargets.Channel(1));

        outcome.Should().Be(new CustomDownloadOutcome(1, 1, 1, 1, 0));
        world.Recorder.Verify(r => r.RecordAsync(It.Is<Video>(v => v.Url == "https://y/live"), new RecordingChoices(null, null)), Times.Once);
        world.Recorder.VerifyNoOtherCalls();
        world.Queue.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>(),
            It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<DownloadChoices>()), Times.Never);
    }

    [Fact]
    public void WhyLeftOut_ShouldNeedCreatorSubtitles_NotTheChatOfALivestream()
    {
        var set = new CustomDownload { Name = "Subs", OnlyWithSubtitles = true };

        CustomDownloads.WhyLeftOut(set, new VideoData()).Should().Contain("Subs");
        CustomDownloads.WhyLeftOut(set, WithSubtitles("live_chat")).Should().NotBeNull("the chat of a stream is not a subtitle");
        CustomDownloads.WhyLeftOut(set, WithSubtitles("de")).Should().BeNull();
    }

    [Fact]
    public void WhyLeftOut_ShouldMatchTheChosenLanguages_AndTheirRegions()
    {
        var set = new CustomDownload { Name = "English", OnlyWithSubtitles = true, SubtitleLanguages = "EN, fr" };

        CustomDownloads.WhyLeftOut(set, WithSubtitles("en-US")).Should().BeNull();
        CustomDownloads.WhyLeftOut(set, WithSubtitles("fr")).Should().BeNull();
        CustomDownloads.WhyLeftOut(set, WithSubtitles("de", "es")).Should().Contain("en, fr");
        CustomDownloads.WhyLeftOut(set, WithSubtitles("eng")).Should().NotBeNull("\"eng\" is not \"en\" or one of its regions");
    }

    [Fact]
    public void WhyLeftOut_WithoutDetails_ShouldDownload()
    {
        var set = new CustomDownload { Name = "Subs", OnlyWithSubtitles = true, Livestreams = CustomDownloadLivestreams.Only };

        CustomDownloads.WhyLeftOut(set, null).Should().BeNull("yt-dlp reports what is wrong with a video it cannot read");
    }

    [Fact]
    public void Languages_ShouldBeTrimmedLowerCaseAndOnce()
    {
        CustomDownloads.Languages(" en, FR;en  de ").Should().Equal("en", "fr", "de");
        CustomDownloads.Languages(null).Should().BeEmpty();
    }

    // ===== Waits and problems =====

    [Fact]
    public void ApplyWaits_ShouldPutTheSetsWaitsOverThoseOfSettings()
    {
        var options = new OptionSet { SleepInterval = 2, MaxSleepInterval = 3 };
        var set = new CustomDownload { Name = "Slow", MinWaitSeconds = 30, MaxWaitSeconds = 90 };

        var applied = CustomDownloads.ApplyWaits(options, set, null);

        options.SleepInterval.Should().Be(30);
        options.MaxSleepInterval.Should().Be(90);
        applied.Should().Contain("--sleep-interval 30");
    }

    [Fact]
    public void ApplyWaits_ShouldLeaveTheProfilesOwnWaitsAlone_AndAddNothingWithoutAWait()
    {
        var options = new OptionSet { SleepInterval = 2 };

        CustomDownloads.ApplyWaits(options, new CustomDownload { MinWaitSeconds = 30 }, "--sleep-interval 5").Should().BeEmpty();
        CustomDownloads.ApplyWaits(options, new CustomDownload(), null).Should().BeEmpty();
        options.SleepInterval.Should().Be(2);
    }

    [Fact]
    public void Problem_ShouldNameAMissingNameAndWrongWaits()
    {
        CustomDownloads.Problem(new CustomDownload { Name = " " }).Should().NotBeNull();
        CustomDownloads.Problem(new CustomDownload { Name = "A", MinWaitSeconds = 60, MaxWaitSeconds = 10 }).Should().NotBeNull();
        CustomDownloads.Problem(new CustomDownload { Name = "A", MaxWaitSeconds = 10 }).Should().NotBeNull("the longest wait needs a shortest one");
        CustomDownloads.Problem(new CustomDownload { Name = "A", MinWaitSeconds = 10, MaxWaitSeconds = 60 }).Should().BeNull();
    }

    [Fact]
    public void Find_ShouldReturnTheSetWithTheId_OrNullWhenItWasRemoved()
    {
        var settings = new AppSettings();
        var set = new CustomDownload { Name = "A" };
        settings.CustomDownloads.Add(set);

        CustomDownloads.Find(settings, set.Id).Should().BeSameAs(set);
        CustomDownloads.Find(settings, "gone").Should().BeNull();
        CustomDownloads.Find(settings, null).Should().BeNull();
    }

    [Fact]
    public void Clone_ShouldCopyEveryOption()
    {
        var set = new CustomDownload
        {
            Name = "All",
            ProfileId = 4,
            CheckFirst = false,
            FromMirror = true,
            MirrorId = "m",
            MinWaitSeconds = 5,
            MaxWaitSeconds = 9,
            OnlyWithSubtitles = true,
            SubtitleLanguages = "en",
            Livestreams = CustomDownloadLivestreams.Only
        };

        set.Clone().Should().BeEquivalentTo(set);
    }

    [Fact]
    public void DownloadChoices_WithACustomDownload_ShouldNotBeEmpty()
    {
        new DownloadChoices(CustomDownloadId: "x").IsEmpty.Should().BeFalse();
    }

    [Fact]
    public void SettingsReset_ShouldKeepTheCustomDownloads()
    {
        var settings = new AppSettings();
        settings.CustomDownloads.Add(new CustomDownload { Name = "Kept" });

        SettingsDefaults.Reset(settings, SettingsSection.Downloads);

        settings.CustomDownloads.Should().ContainSingle(c => c.Name == "Kept", "custom downloads are made, not settings to reset");
    }

    // ===== When the video downloads =====

    [Fact]
    public async Task Download_FromAMirrorFirst_ShouldUseTheMirrorWithoutCookies()
    {
        var settings = Settings(new CustomDownload { Name = "Mirror", FromMirror = true });
        settings.Download.CookiesFromBrowser = "firefox";
        var runner = new FakeYtDlpRunner { DownloadHandler = Succeed() };

        var ok = await CreateService(settings, runner).DownloadVideoAsync(Item(settings.CustomDownloads[0]), null);

        ok.Should().BeTrue();
        runner.DownloadCalls.Should().ContainSingle();
        runner.DownloadCalls[0].Url.Should().Be("https://yewtu.be/watch?v=abc");
        runner.DownloadCalls[0].Options!.CookiesFromBrowser.Should().BeNull("logins and cookies never go to a mirror");
        runner.FetchCalls.Should().OnlyContain(call => call.Url.StartsWith("https://yewtu.be/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Download_WhenTheMirrorFails_ShouldTryYouTubeWithTheCookies()
    {
        var settings = Settings(new CustomDownload { Name = "Mirror", FromMirror = true });
        settings.Download.CookiesFromBrowser = "firefox";
        var succeed = Succeed();
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (url, progress, output, ct, options) => url.StartsWith("https://yewtu.be/", StringComparison.Ordinal)
                ? Task.FromResult(new RunResult<string>(false, ["ERROR: the mirror is down"], null!))
                : succeed(url, progress, output, ct, options)
        };

        var ok = await CreateService(settings, runner).DownloadVideoAsync(Item(settings.CustomDownloads[0]), null);

        ok.Should().BeTrue();
        runner.DownloadCalls.Select(c => c.Url).Should().Equal("https://yewtu.be/watch?v=abc", VideoUrl);
        runner.DownloadCalls[1].Options!.CookiesFromBrowser.Should().Be("firefox");
    }

    [Fact]
    public async Task Download_FromAMirrorThatIsNotSetUp_ShouldUseTheVideosOwnAddress()
    {
        var settings = Settings(new CustomDownload { Name = "Mirror", FromMirror = true, MirrorId = "gone" });
        var runner = new FakeYtDlpRunner { DownloadHandler = Succeed() };

        await CreateService(settings, runner).DownloadVideoAsync(Item(settings.CustomDownloads[0]), null);

        runner.DownloadCalls.Should().ContainSingle(c => c.Url == VideoUrl);
    }

    [Fact]
    public async Task Download_OfAVideoTheFiltersLeaveOut_ShouldBeSkippedWithoutDownloading()
    {
        var settings = Settings(new CustomDownload { Name = "No streams", Livestreams = CustomDownloadLivestreams.Skip });
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData { Title = "Stream", LiveStatus = LiveStatus.WasLive })),
            DownloadHandler = Succeed()
        };
        var item = Item(settings.CustomDownloads[0]);

        var ok = await CreateService(settings, runner).DownloadVideoAsync(item, null);

        ok.Should().BeFalse();
        runner.DownloadCalls.Should().BeEmpty();
        item.Status.Should().Be(UiDownloadStatus.Cancelled);
        item.IgnoredError.Should().Contain("No streams", "the queue skips it instead of retrying");
    }

    [Fact]
    public async Task Download_WithTheSetsWaits_ShouldPassThemToYtDlp()
    {
        var settings = Settings(new CustomDownload { Name = "Slow", MinWaitSeconds = 20, MaxWaitSeconds = 40 });
        var runner = new FakeYtDlpRunner { DownloadHandler = Succeed() };

        await CreateService(settings, runner).DownloadVideoAsync(Item(settings.CustomDownloads[0]), null);

        var options = runner.DownloadCalls.Single().Options!;
        options.SleepInterval.Should().Be(20);
        options.MaxSleepInterval.Should().Be(40);
    }

    private FakeYtDlpRunner WithChapters() => new()
    {
        FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
        {
            Title = "Show",
            Chapters = [new ChapterData { StartTime = 0, EndTime = 60, Title = "Intro" }, new ChapterData { StartTime = 60, EndTime = 90, Title = "End" }]
        })),
        DownloadHandler = Succeed()
    };

    [Fact]
    public async Task Download_ThatSplits_ShouldCutTheFinishedVideoAtItsChapters_AndStillBeComplete()
    {
        var settings = Settings(new CustomDownload { Name = "Clips", SplitIntoClips = true });
        IReadOnlyList<VideoTimestamp>? chapters = null;
        var cutter = new Mock<IVideoCutService>();
        cutter.Setup(c => c.SplitDownloadAsync(It.IsAny<Video>(), It.IsAny<IReadOnlyList<VideoTimestamp>>(), It.IsAny<CancellationToken>()))
            .Callback((Video _, IReadOnlyList<VideoTimestamp> found, CancellationToken _) => chapters = found)
            .ReturnsAsync(new ClipsResult([], [new CutProblem("End", "broken input")], "clips"));
        var service = CreateService(settings, WithChapters());
        service.CutService = cutter.Object;
        var item = Item(settings.CustomDownloads[0]);

        (await service.DownloadVideoAsync(item, null)).Should().BeTrue();

        chapters.Should().Equal(new VideoTimestamp(TimeSpan.Zero, TimeSpan.FromSeconds(60), "Intro"),
            new VideoTimestamp(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(90), "End"));
        item.Status.Should().Be(UiDownloadStatus.Complete);
        item.Warnings.Should().Contain("End: broken input");
    }

    [Fact]
    public async Task Download_ThatSplits_ShouldBeComplete_EvenWhenCuttingThrows()
    {
        var settings = Settings(new CustomDownload { Name = "Clips", SplitIntoClips = true });
        var cutter = new Mock<IVideoCutService>();
        cutter.Setup(c => c.SplitDownloadAsync(It.IsAny<Video>(), It.IsAny<IReadOnlyList<VideoTimestamp>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("disk full"));
        var service = CreateService(settings, WithChapters());
        service.CutService = cutter.Object;
        var item = Item(settings.CustomDownloads[0]);

        (await service.DownloadVideoAsync(item, null)).Should().BeTrue();
        item.Status.Should().Be(UiDownloadStatus.Complete);
        item.Warnings.Should().Contain("disk full");
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "*10-20")]
    public async Task Download_ShouldNotCut_WhenNotAskedTo_OrOnlyAPartWasDownloaded(bool split, string? sections)
    {
        var settings = Settings(new CustomDownload { Name = "Clips", SplitIntoClips = split });
        var cutter = new Mock<IVideoCutService>(MockBehavior.Strict);
        var service = CreateService(settings, WithChapters());
        service.CutService = cutter.Object;
        var item = new DownloadItem { Url = VideoUrl, VpnRoute = VpnRoutes.Direct, CustomDownloadId = settings.CustomDownloads[0].Id, DownloadSections = sections };

        (await service.DownloadVideoAsync(item, null)).Should().BeTrue();
        item.Warnings.Should().NotContain("clips");
    }

    [Fact]
    public void RemovesParts_ShouldSeeSponsorBlockAndChapterRules()
    {
        var options = new OptionSet();
        DownloadService.RemovesParts(options).Should().BeFalse();
        options.AddCustomOption("--sponsorblock-mark", "sponsor");
        DownloadService.RemovesParts(options).Should().BeFalse();
        options.AddCustomOption("--sponsorblock-remove", "sponsor");
        DownloadService.RemovesParts(options).Should().BeTrue();
        DownloadService.RemovesParts(new OptionSet { RemoveChapters = "intro" }).Should().BeTrue();
    }

    [Fact]
    public async Task Download_OfARemovedSet_ShouldDownloadAsUsual()
    {
        var settings = Settings();
        var runner = new FakeYtDlpRunner { DownloadHandler = Succeed() };
        var item = new DownloadItem { Url = VideoUrl, VpnRoute = VpnRoutes.Direct, CustomDownloadId = "removed" };

        (await CreateService(settings, runner).DownloadVideoAsync(item, null)).Should().BeTrue();
        runner.DownloadCalls.Should().ContainSingle(c => c.Url == VideoUrl);
    }

    // ===== Running one =====

    [Fact]
    public async Task Run_OnASourceThatAddsNoVideos_ShouldListItEvenWithoutCheckFirst()
    {
        var world = new World();
        var channel = Channel(1, "One");
        channel.DontAddVideos = true;
        world.Channels.Add(channel);
        var source = new UnlistedSource(1, null, 1);
        var runner = world.Runner();
        world.Checks.Setup(c => c.CheckChannelAsync(1, CheckTrigger.UserDownload, It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync(
            new ChannelCheckRun(new OperationHistoryEntry { VpnRoute = "route" }, new ChannelCheckResult
            {
                Success = true,
                NewVideos = [new Video { Url = "https://y/1", Title = "1", Unlisted = source }]
            }));
        var set = new CustomDownload { Name = "Mine", CheckFirst = false };

        var outcome = await runner.RunAsync(set, CustomDownloadTargets.Channel(1));

        outcome.Queued.Should().Be(1);
        world.Queue.Verify(q => q.AddToQueueAsync("https://y/1", DownloadPriority.Normal, "route", null, null, true, null,
            It.Is<DownloadChoices>(c => c.CustomDownloadId == set.Id && c.Unlisted == source)), Times.Once);
    }

    [Fact]
    public async Task Run_ShouldCheckFirst_ThenQueueEachVideoWithTheSetsProfileAndTheSet()
    {
        var world = new World();
        world.Channels.Add(Channel(1, "One"));
        world.Pending[(1, null)] = [new PendingDownload("https://y/1", "route", 7), new PendingDownload("https://y/2", null, null)];
        var set = new CustomDownload { Name = "Mine", ProfileId = 3 };

        var outcome = await world.Runner().RunAsync(set, CustomDownloadTargets.Channel(1));

        outcome.Should().Be(new CustomDownloadOutcome(1, 1, 2, 0, 0));
        world.Checks.Verify(c => c.CheckChannelAsync(1, CheckTrigger.User, It.IsAny<CancellationToken>()), Times.Once);
        world.Queue.Verify(q => q.AddToQueueAsync("https://y/1", DownloadPriority.Normal, "route", 3, null, false, null,
            It.Is<DownloadChoices>(c => c.CustomDownloadId == set.Id)), Times.Once);
        world.Queue.Verify(q => q.AddToQueueAsync("https://y/2", DownloadPriority.Normal, null, 3, null, false, null,
            It.Is<DownloadChoices>(c => c.CustomDownloadId == set.Id)), Times.Once);
    }

    [Fact]
    public async Task Run_WithoutAProfile_ShouldKeepEachSourcesOwn_AndWithoutCheckFirstNotCheck()
    {
        var world = new World();
        world.Playlists.Add(Playlist(5, "List"));
        world.Pending[(null, 5)] = [new PendingDownload("https://y/5", null, 9)];
        var set = new CustomDownload { Name = "Known only", CheckFirst = false };

        var outcome = await world.Runner().RunAsync(set, CustomDownloadTargets.Playlist(5));

        outcome.Queued.Should().Be(1);
        outcome.Checked.Should().Be(0);
        world.Checks.Verify(c => c.CheckPlaylistAsync(It.IsAny<int>(), It.IsAny<CheckTrigger>(), It.IsAny<CancellationToken>()), Times.Never);
        world.Queue.Verify(q => q.AddToQueueAsync("https://y/5", DownloadPriority.Normal, null, 9, null, false, null, It.IsAny<DownloadChoices>()), Times.Once);
    }

    [Fact]
    public async Task Run_ShouldLeaveOutDontDownload_AndNotCheckDontCheck()
    {
        var world = new World();
        var noDownload = Channel(1, "No download");
        noDownload.DontDownload = true;
        var noCheck = Channel(2, "No check");
        noCheck.DontCheck = true;
        world.Channels.AddRange([noDownload, noCheck]);
        world.Pending[(1, null)] = [new PendingDownload("https://y/1", null, null)];
        world.Pending[(2, null)] = [new PendingDownload("https://y/2", null, null)];

        var outcome = await world.Runner().RunAsync(new CustomDownload { Name = "S" }, new CustomDownloadTargets([1, 2], [], []));

        outcome.Should().Be(new CustomDownloadOutcome(2, 0, 1, 0, 1));
        world.Checks.Verify(c => c.CheckChannelAsync(It.IsAny<int>(), It.IsAny<CheckTrigger>(), It.IsAny<CancellationToken>()), Times.Never);
        world.Queue.Verify(q => q.AddToQueueAsync("https://y/2", It.IsAny<DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>(),
            It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<DownloadChoices>()), Times.Once);
    }

    [Fact]
    public async Task Run_OnAll_ShouldTakeEverySubscription_AndRespectTheSwitchesAsCheckAllAndDownloadPendingDo()
    {
        var world = new World();
        var noDownload = Channel(2, "No download");
        noDownload.DontDownload = true;
        var noCheck = Channel(3, "No check");
        noCheck.DontCheck = true;
        var neither = Channel(4, "Neither");
        neither.DontCheck = neither.DontDownload = true;
        var unsubscribed = Channel(5, "Unsubscribed");
        unsubscribed.IsSubscribed = false;
        var inFolder = Playlist(7, "In a folder that does not download");
        inFolder.LibraryFolderId = 10;
        world.Folders.Add(new Folder { Id = 10, Name = "Quiet", DontDownload = true });
        world.Channels.AddRange([Channel(1, "One"), noDownload, noCheck, neither, unsubscribed]);
        world.Playlists.AddRange([Playlist(6, "List"), inFolder]);
        foreach (var id in new[] { 1, 2, 3, 4, 5 })
            world.Pending[(id, null)] = [new PendingDownload($"https://y/c{id}", null, null)];
        foreach (var id in new[] { 6, 7 })
            world.Pending[(null, id)] = [new PendingDownload($"https://y/p{id}", null, null)];
        var queued = new List<string>();
        world.Queue.Setup(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>(),
                It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<DownloadChoices>()))
            .Callback((string url, DownloadPriority _, string? _, int? _, string? _, bool _, string? _, DownloadChoices _) => queued.Add(url))
            .Returns(Task.CompletedTask);

        var runner = world.Runner();
        var outcome = await runner.RunAsync(new CustomDownload { Name = "S" }, CustomDownloadTargets.All);

        CustomDownloadTargets.All.IsEmpty.Should().BeFalse();
        world.Checks.Invocations.Select(i => $"{i.Method.Name} {i.Arguments[0]}").Should().BeEquivalentTo(
            "CheckChannelAsync 1", "CheckChannelAsync 2", "CheckPlaylistAsync 6", "CheckPlaylistAsync 7");
        queued.Should().BeEquivalentTo("https://y/c1", "https://y/c3", "https://y/p6");
        outcome.Should().Be(new CustomDownloadOutcome(6, 4, 3, 0, 3));
    }

    [Fact]
    public async Task Run_ShouldSayWhichChecksFailed_AndStillQueueTheKnownVideos()
    {
        var world = new World();
        world.Channels.Add(Channel(1, "One"));
        world.Pending[(1, null)] = [new PendingDownload("https://y/1", null, null)];
        var runner = world.Runner();
        world.Checks.Setup(c => c.CheckChannelAsync(1, CheckTrigger.User, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChannelCheckRun(new OperationHistoryEntry(), new ChannelCheckResult { Success = false, ErrorMessage = "HTTP 404" }));
        var set = new CustomDownload { Name = "S" };

        var outcome = await runner.RunAsync(set, CustomDownloadTargets.Channel(1));

        outcome.Queued.Should().Be(1);
        outcome.Describe(set).Should().EndWith("1 check(s) failed (HTTP 404).");
    }

    [Fact]
    public async Task Run_OnALibraryFolder_ShouldTakeItsSubfoldersToo_AndQueueEachVideoOnce()
    {
        var world = new World();
        var top = Channel(1, "Top");
        top.LibraryFolderId = 10;
        var nested = Playlist(2, "Nested");
        nested.LibraryFolderId = 11;
        var elsewhere = Channel(3, "Elsewhere");
        elsewhere.LibraryFolderId = 12;
        world.Channels.AddRange([top, elsewhere]);
        world.Playlists.Add(nested);
        world.Folders.AddRange([Folder(10, null), Folder(11, 10), Folder(12, null)]);
        world.Pending[(1, null)] = [new PendingDownload("https://y/shared", null, null)];
        world.Pending[(null, 2)] = [new PendingDownload("https://y/shared", null, null), new PendingDownload("https://y/own", null, null)];

        var outcome = await world.Runner().RunAsync(new CustomDownload { Name = "Folder", CheckFirst = false }, CustomDownloadTargets.Folder(10));

        outcome.Sources.Should().Be(2);
        outcome.Queued.Should().Be(2);
        world.Queue.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>(),
            It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<DownloadChoices>()), Times.Exactly(2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_ShouldNotQueueAVideoThatIsAlreadyQueued_UnlessItIsOnlyAddedToTheLibrary(bool checkOnly)
    {
        var world = new World();
        world.Channels.Add(Channel(1, "One"));
        world.Pending[(1, null)] = [new PendingDownload("https://y/1", null, null)];
        world.QueueItems.Add(new DownloadItem { Url = "https://y/1", Status = UiDownloadStatus.Queued, CheckOnly = checkOnly });

        var outcome = await world.Runner().RunAsync(new CustomDownload { Name = "S", CheckFirst = false }, CustomDownloadTargets.Channel(1));

        outcome.Queued.Should().Be(checkOnly ? 1 : 0);
        outcome.AlreadyQueued.Should().Be(checkOnly ? 0 : 1);
    }

    // ===== Helpers =====

    private static VideoData WithSubtitles(params string[] languages) => new()
    {
        Subtitles = languages.ToDictionary(l => l, _ => new[] { new SubtitleData() })
    };

    private AppSettings Settings(params CustomDownload[] sets)
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Download.DownloadDubs = false;
        settings.CustomDownloads.AddRange(sets);
        return settings;
    }

    private static DownloadItem Item(CustomDownload set) =>
        new() { Url = VideoUrl, VpnRoute = VpnRoutes.Direct, CustomDownloadId = set.Id };

    private Func<string, IProgress<DownloadProgress>?, IProgress<string>?, CancellationToken, OptionSet?, Task<RunResult<string>>> Succeed() =>
        (_, _, _, _, _) =>
        {
            var path = Path.Combine(_folder, "Video.webm");
            File.WriteAllBytes(path, new byte[16]);
            return Task.FromResult(new RunResult<string>(true, [], path));
        };

    private static DownloadService CreateService(AppSettings settings, FakeYtDlpRunner runner)
    {
        var videos = new Mock<IVideoRepository>();
        videos.Setup(repository => repository.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video video) => { video.Id = 1; return video; });
        videos.Setup(repository => repository.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video video) => video);
        return new DownloadService(settings, videos.Object, new Mock<ILoggerService>().Object, null, runner, null);
    }

    private static Channel Channel(int id, string name) => new() { Id = id, Name = name, Url = $"https://www.youtube.com/@c{id}", IsSubscribed = true };

    private static Playlist Playlist(int id, string name) => new() { Id = id, Name = name, Url = $"https://www.youtube.com/playlist?list=p{id}", IsSubscribed = true };

    private static Folder Folder(int id, int? parent) => new() { Id = id, Name = $"Folder {id}", ParentFolderId = parent };

    /// <summary>The subscriptions, checks, queue and library folders a run sees.</summary>
    private sealed class World
    {
        public List<Channel> Channels { get; } = [];
        public List<Playlist> Playlists { get; } = [];
        public List<Folder> Folders { get; } = [];
        public Dictionary<(int?, int?), IReadOnlyList<PendingDownload>> Pending { get; } = [];
        public Dictionary<(int?, int?), IReadOnlyList<Video>> LiveNow { get; } = [];
        public Mock<ILivestreamRecorder> Recorder { get; } = new();
        public ObservableCollection<DownloadItem> QueueItems { get; } = [];
        public Mock<IChannelCheckRunner> Checks { get; } = new();
        public Mock<IDownloadQueueManager> Queue { get; } = new();

        public CustomDownloadRunner Runner()
        {
            var subscriptions = new Mock<ISubscriptionService>();
            subscriptions.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(() => Channels);
            subscriptions.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(() => Playlists);
            subscriptions.Setup(s => s.GetPendingDownloadsAsync(It.IsAny<int?>(), It.IsAny<int?>()))
                .ReturnsAsync((int? channel, int? playlist) => Pending.TryGetValue((channel, playlist), out var items) ? items : Array.Empty<PendingDownload>());
            subscriptions.Setup(s => s.GetPendingDownloadsAsync(It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<CustomDownload>()))
                .ReturnsAsync((int? channel, int? playlist, CustomDownload _) => Pending.TryGetValue((channel, playlist), out var items) ? items : Array.Empty<PendingDownload>());
            subscriptions.Setup(s => s.GetLiveNowAsync(It.IsAny<int?>(), It.IsAny<int?>()))
                .ReturnsAsync((int? channel, int? playlist) => LiveNow.TryGetValue((channel, playlist), out var items) ? items : []);
            Recorder.Setup(r => r.RecordAsync(It.IsAny<Video>(), It.IsAny<RecordingChoices>())).ReturnsAsync(true);
            var done = new ChannelCheckRun(new OperationHistoryEntry(), new ChannelCheckResult { Success = true });
            Checks.Setup(c => c.CheckChannelAsync(It.IsAny<int>(), It.IsAny<CheckTrigger>(), It.IsAny<CancellationToken>())).ReturnsAsync(done);
            Checks.Setup(c => c.CheckPlaylistAsync(It.IsAny<int>(), It.IsAny<CheckTrigger>(), It.IsAny<CancellationToken>())).ReturnsAsync(done);
            Queue.SetupGet(q => q.QueueItems).Returns(QueueItems);
            var folders = new Mock<IFolderRepository>();
            folders.Setup(f => f.GetAllAsync()).ReturnsAsync(() => Folders);
            return new CustomDownloadRunner(subscriptions.Object, Checks.Object, Queue.Object, folders.Object, new Mock<ILoggerService>().Object, Recorder.Object);
        }
    }
}
