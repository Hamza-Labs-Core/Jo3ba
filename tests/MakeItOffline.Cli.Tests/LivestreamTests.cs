using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Livestreams: told apart by a check, left out of normal downloads, watched, recorded and handled once finished.
/// Each test uses its own "/@livech…" channel, whose streams are named after it (see FakeYtDlp).
/// </summary>
[Collection(AppCollection.Name)]
public sealed class LivestreamTests(AppFixture app) : IAsyncLifetime
{
    private const string Items = "#QueueItemsControl";
    private const string List = "#VideoListBox";

    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
        await app.RunAsync("set", "Show", "All Videos");
        await app.RunAsync("clear", "Search videos...");
    }

    public async Task DisposeAsync()
    {
        // The app is shared with other tests: stop watching these streams, so no alert covers their screens later
        await LiveSeeds.StopWatchingAsync(app, "@livech");
        await app.RunAsync("home");
        await app.RunAsync("set", "Show", "All Videos");
        await app.RunAsync("clear", "Search videos...");
    }

    private static string Upcoming(string tag) => $"upcoming{tag}".PadRight(11, '0')[..11];
    private static string Live(string tag) => $"livenow{tag}".PadRight(11, '0')[..11];
    private static string WasLive(string tag) => $"waslive{tag}".PadRight(11, '0')[..11];
    private static string Normal(string tag) => $"{tag}normal".PadRight(11, '0')[..11];

    /// <summary>Subscribes to "/@livech{tag}" and checks it, so its streams are in the library.</summary>
    private async Task SubscribeAndCheckAsync(string tag)
    {
        var name = $"Fake livech{tag}";
        await app.RunAsync("open", "subscriptions");
        await app.RunAsync("click", "tab:Channels");
        await app.RunAsync("click", "+ Add");
        await app.RunAsync("type", "textbox:URL", $"https://www.youtube.com/@livech{tag}");
        await app.RunAsync("click", "button:Add Subscription");
        await app.RunAsync("wait", $"row:{name}", "--timeout", "30");
        await app.RunAsync("click", $"row:{name} >> Check for new videos");
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Operations");
        await app.RunAsync("wait", $"row:Check {name} >> Download All", "--timeout", "30");
    }

    private async Task CheckLivestreamsNowAsync()
    {
        await app.RunAsync("open", "queue");
        await app.RunAsync("vm", "run", "Queue.CheckLivestreamsNow");
    }

    private async Task ShowInLibraryAsync(string id)
    {
        await app.RunAsync("home");
        await app.RunAsync("set", "Show", "All Videos");
        await app.RunAsync("type", "Search videos...", id);
        await app.RunAsync("wait", $"{List} >> row:{id}", "--timeout", "30");
    }

    private async Task<IEnumerable<string>> DownloadsOfAsync(string id) =>
        (await app.ReadYtDlpLogAsync()).Where(l => l.Contains(id) && !l.Contains("-J") && !l.Contains("--dump"));

    [Fact]
    public async Task Check_ShouldMarkStreamsAndTheLivestreamsFilterShouldListTheUpcomingAndLiveOnes()
    {
        await SubscribeAndCheckAsync("a");

        var upcoming = await LiveSeeds.FindAsync(app, Upcoming("a"));
        upcoming!.LiveStatus.Should().Be(VideoLiveStatus.Upcoming);
        upcoming.LiveStartsAt.Should().NotBeNull();
        (await LiveSeeds.FindAsync(app, Live("a")))!.LiveStatus.Should().Be(VideoLiveStatus.Live);
        (await LiveSeeds.FindAsync(app, WasLive("a")))!.LiveStatus.Should().Be(VideoLiveStatus.WasLive);
        (await LiveSeeds.FindAsync(app, Normal("a")))!.LiveStatus.Should().Be(VideoLiveStatus.NotLive);

        await app.RunAsync("home");
        await app.RunAsync("set", "Show", "Livestreams");
        await AppFixture.EventuallyAsync(async () =>
        {
            var rows = await app.RowsAsync(List);
            return rows.Any(r => r.Contains(Upcoming("a")) && r.Contains("Upcoming · starts"))
                   && rows.Any(r => r.Contains(Live("a")) && r.Contains("● Live"))
                   && !rows.Any(r => r.Contains(WasLive("a")) || r.Contains(Normal("a")));
        }, "the Livestreams filter shows the upcoming and the live stream with their badges, and not the others",
            explain: async () => string.Join('\n', await app.RowsAsync(List)));
    }

    [Fact]
    public async Task DownloadAll_ShouldLeaveOutUpcomingAndLiveStreamsAndQueueingOneShouldAsk()
    {
        await SubscribeAndCheckAsync("b");

        await app.RunAsync("click", "row:Check Fake livechb >> Download All");
        await app.RunAsync("wait", "row:Check Fake livechb", "--value", "2 livestreams are waiting");
        await app.RunAsync("click", "tab:Downloads");
        await AppFixture.EventuallyAsync(async () =>
        {
            var rows = await app.RowsAsync(Items);
            return rows.Any(r => r.Contains(WasLive("b"))) && rows.Any(r => r.Contains(Normal("b")));
        }, "the finished stream and the ordinary video are queued");
        var queued = await app.RowsAsync(Items);
        queued.Should().NotContain(r => r.Contains(Upcoming("b")) || r.Contains(Live("b")));
        (await DownloadsOfAsync(Upcoming("b"))).Should().BeEmpty("an upcoming stream is not downloaded");

        // Queueing a stream by hand asks first
        await ShowInLibraryAsync(Upcoming("b"));
        await app.RunAsync("click", $"{List} >> row:{Upcoming("b")} >> Add to download queue");
        await app.RunAsync("wait", "#LivestreamQueueDialog >> button:Record when it starts");
        await app.RunAsync("click", "#LivestreamQueueDialog >> button:Cancel");
        await app.RunAsync("wait", "#LivestreamQueueDialog >> button:Queue anyway", "--gone");
        await using (var context = app.OpenDatabase())
            context.DownloadQueue.Count(q => q.Url.Contains(Upcoming("b"))).Should().Be(0);

        await app.RunAsync("open", "queue");
        await app.RunAsync("vm", "run", "Queue.ClearAll");
    }

    [Fact]
    public async Task UpcomingStream_ChoicesAndCorrectionInTheLibrary()
    {
        const string id = "upcomingalm";
        await LiveSeeds.AddLivestreamAsync(app, id, VideoLiveStatus.Upcoming);
        try
        {
            await ShowInLibraryAsync(id);
            await app.RunAsync("menu", $"{List} >> row:{id}", "Livestream", "Alerts and recording…");
            await app.RunAsync("set", "Sound an alarm when it starts", "On");
            await app.RunAsync("set", "Record it when it starts", "Off");
            await app.RunAsync("click", "#StreamChoicesDialog >> button:Save");
            await AppFixture.EventuallyAsync(async () => await LiveSeeds.FindAsync(app, id) is { LiveAlarmOverride: true, LiveRecordOverride: false },
                "the list saves this stream's choices");
            await app.RunAsync("click", "Toggle between list and gallery view");
            await app.RunAsync("wait", $"#GalleryScrollViewer >> row:{id}");
            await app.RunAsync("menu", $"#GalleryScrollViewer >> row:{id}", "Livestream", "Not a livestream");
            await AppFixture.EventuallyAsync(async () => await LiveSeeds.FindAsync(app, id) is { IsLiveStatusCorrected: true, LiveStatus: VideoLiveStatus.NotLive },
                "the gallery turns it into an ordinary video");
            await app.RunAsync("menu", $"#GalleryScrollViewer >> row:{id}", "Livestream", "It is a livestream after all");
            await AppFixture.EventuallyAsync(async () => await LiveSeeds.FindAsync(app, id) is { IsLiveStatusCorrected: false, LiveStatus: VideoLiveStatus.Upcoming },
                "and back");
        }
        finally
        {
            await app.RunAsync("vm", "set", "Library.CurrentViewMode", "List");
            await LiveSeeds.ForgetVideosAtAsync(app, id);
        }
    }

    [Fact]
    public async Task Watcher_ShouldTellWhenAStreamStartsAndEnds()
    {
        await app.RunAsync("open", "settings", "Subscriptions");
        await app.RunAsync("set", "Livestream check interval", "1");
        await app.RunAsync("set", "Open streams in the browser when they start", "on");
        await app.RunAsync("set", "Minutes without data before a recording ends", "2.4");
        await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        app.ReadSettings().Livestreams.InactivityMinutes.Should().Be(2.4);
        app.ReadSettings().Livestreams.CheckIntervalMinutes.Should().Be(1);
        app.ReadSettings().Livestreams.OpenInBrowserOnStart.Should().BeTrue();
        try
        {
            await SubscribeAndCheckAsync("c");

            await LiveSeeds.SetLiveStateAsync(app, Upcoming("c"), "is_live");
            await CheckLivestreamsNowAsync();
            await app.RunAsync("wait", $"text:Fake livechc is live: Fake video {Upcoming("c")}", "--timeout", "30");
            (await LiveSeeds.FindAsync(app, Upcoming("c")))!.LiveStatus.Should().Be(VideoLiveStatus.Live);
            (await app.RunAsync("opened")).Should().Contain(Upcoming("c"), "the stream opens before any click");
            // The alert stays until it is used or dismissed: open the stream from it
            await app.RunAsync("click", "button:Open in browser");
            await app.RunAsync("wait", $"text:Fake livechc is live: Fake video {Upcoming("c")}", "--gone");
            (await app.RunAsync("opened")).Should().Contain(Upcoming("c"));
            await app.RunAsync("click", "tab:Operations");
            await app.RunAsync("wait", "row:Livestream check", "--value", "went live");

            await LiveSeeds.SetLiveStateAsync(app, Upcoming("c"), "was_live");
            await CheckLivestreamsNowAsync();
            await app.RunAsync("wait", $"text:Fake video {Upcoming("c")} has ended", "--timeout", "30");
            (await LiveSeeds.FindAsync(app, Upcoming("c")))!.LiveStatus.Should().Be(VideoLiveStatus.WasLive);
            await app.RunAsync("click", "button:Dismiss");
            await app.RunAsync("wait", $"text:Fake video {Upcoming("c")} has ended", "--gone");
        }
        finally
        {
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Subscriptions");
            await app.RunAsync("set", "Livestream check interval", "5");
            await app.RunAsync("set", "Open streams in the browser when they start", "off");
            await app.RunAsync("set", "Minutes without data before a recording ends", "3");
            await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        }
    }

    [Fact]
    public async Task RecordAndStop_ShouldKeepTheRecordingInTheChannelsFolder()
    {
        await SubscribeAndCheckAsync("d");
        var id = Live("d");

        await ShowInLibraryAsync(id);
        await app.RunAsync("menu", $"{List} >> row:{id}", "Record livestream");
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("wait", $"{Items} >> row:{id} >> Stop recording", "--timeout", "60");
        await app.RunAsync("wait", $"{Items} >> row:{id}", "--value", "● Recording", "--timeout", "30");
        // The row says so before the first data arrives, and stopping then leaves nothing to keep
        await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(Items))
                .Any(r => r.Contains("● Recording") && !r.Contains("● Recording 00:00:00")),
            "some of the stream is recorded", explain: async () => string.Join("\n", await app.RowsAsync(Items)));
        await app.RunAsync("click", $"{Items} >> row:{id} >> Stop recording");
        await app.RunAsync("wait", $"{Items} >> row:{id} >> Show in library", "--timeout", "60");

        var video = await LiveSeeds.FindAsync(app, id);
        video!.Status.Should().Be(DownloadStatus.Complete);
        video.LiveRecording.Should().Be(LiveRecordingState.Interrupted);
        video.FilePath.Should().EndWith(".ts");
        File.Exists(video.FilePath).Should().BeTrue();
        if (video.Channel?.DownloadFolder is { } folder)
            Path.GetDirectoryName(video.FilePath).Should().Be(Path.GetFullPath(folder));
        (await DownloadsOfAsync(id)).Should().Contain(l => l.Contains("--live-from-start") && l.Contains("--hls-use-mpegts"));
        await app.RunAsync("vm", "run", "Queue.ClearAll");
    }

    [Fact]
    public async Task RecordingAnUpcomingStream_ShouldWaitAndRecordUntilItEnds()
    {
        await SubscribeAndCheckAsync("e");
        var id = Upcoming("e");

        await ShowInLibraryAsync(id);
        await app.RunAsync("click", $"{List} >> row:{id} >> Add to download queue");
        await app.RunAsync("click", "#LivestreamQueueDialog >> button:Record when it starts");
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("wait", $"{Items} >> row:{id}", "--value", "Waiting for stream", "--timeout", "60");
        await AppFixture.EventuallyAsync(async () => (await DownloadsOfAsync(id)).Any(l => l.Contains("--wait-for-video 60-300")),
            "yt-dlp waits for the stream");

        await LiveSeeds.SetLiveStateAsync(app, id, "is_live");
        await app.RunAsync("wait", $"{Items} >> row:{id}", "--value", "● Recording", "--timeout", "30");
        await LiveSeeds.SetLiveStateAsync(app, id, "was_live");
        await app.RunAsync("wait", $"{Items} >> row:{id} >> Show in library", "--timeout", "60");

        var video = await LiveSeeds.FindAsync(app, id);
        video!.Status.Should().Be(DownloadStatus.Complete);
        video.LiveRecording.Should().Be(LiveRecordingState.Complete);
        video.LiveStatus.Should().Be(VideoLiveStatus.WasLive);
        File.Exists(video.FilePath).Should().BeTrue();
        await app.RunAsync("vm", "run", "Queue.ClearAll");
    }

    [Fact]
    public async Task EndedStream_ShouldDownloadTheFinishedVideoWhenTheSettingSays()
    {
        await app.RunAsync("open", "settings", "Subscriptions");
        await app.RunAsync("set", "When a stream ends", "Download the finished video");
        await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        app.ReadSettings().Livestreams.WhenStreamEnds.Should().Be(StreamEndAction.DownloadFinished);
        try
        {
            await SubscribeAndCheckAsync("f");
            var id = Live("f");

            await LiveSeeds.SetLiveStateAsync(app, id, "was_live");
            await CheckLivestreamsNowAsync();
            await app.RunAsync("click", "tab:Downloads");
            await app.RunAsync("wait", $"{Items} >> row:{id} >> Show in library", "--timeout", "60");
            (await app.RowsAsync(Items)).Should().Contain(r => r.Contains(id) && r.Contains("Fake livechf"),
                "the download shows its channel like any other");

            var video = await LiveSeeds.FindAsync(app, id);
            video!.Status.Should().Be(DownloadStatus.Complete);
            video.LiveStatus.Should().Be(VideoLiveStatus.WasLive);
            File.Exists(video.FilePath).Should().BeTrue();
            if (video.Channel?.DownloadFolder is { } folder)
                Path.GetDirectoryName(video.FilePath).Should().Be(Path.GetFullPath(folder));
            await app.RunAsync("vm", "run", "Queue.ClearAll");
        }
        finally
        {
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Subscriptions");
            await app.RunAsync("set", "When a stream ends", "Download it for channels with auto-download on");
            await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        }
    }
}
