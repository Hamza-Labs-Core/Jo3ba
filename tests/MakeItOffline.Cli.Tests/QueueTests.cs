using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Cli.Tests;

[Collection(AppCollection.Name)]
public sealed class QueueTests(AppFixture app) : IAsyncLifetime
{
    private const string Items = "#QueueItemsControl";

    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("click", "Stop queue");
        await app.RunAsync("vm", "run", "Queue.ClearAll");
        await AppFixture.EventuallyAsync(async () => (await app.TryRunAsync("rows", Items)).Output is "(no rows)" or "", "the queue is empty");
    }

    public async Task DisposeAsync()
    {
        // Stop queue holds everything added later, also in the tests that come next
        await app.TryRunAsync("vm", "run", "Queue.ClearAll");
        await app.TryRunAsync("vm", "run", "Queue.StartQueue");
    }

    private static string Url(string id) => $"https://www.youtube.com/watch?v={id}";

    [Fact]
    public async Task DownloaderLog_ShouldRecordOnlySelectedSummariesForAQueuedDownload()
    {
        const string id = "logcheck001";
        const string commands = "Command summaries";
        const string stages = "Output stages";
        var folder = Path.Combine(app.Root, "Local", "Jo3ba", "logs");
        await app.RunAsync("open", "settings", "Advanced");
        try
        {
            await app.RunAsync("set", commands, "on");
            await app.RunAsync("set", stages, "on");
            await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
            app.ReadSettings().LogDownloaderCommands.Should().BeTrue();
            await app.RunAsync("open", "queue");
            await app.RunAsync("click", "tab:Downloads");
            await AddAsync(id);
            await app.RunAsync("click", "Start queue");
            await WaitForStatusAsync(id, "Complete");
            var text = Avalonia.Services.AppLog.ReadLatest(kind: Avalonia.Services.LogKind.Downloader, folder: folder);
            text.Should().Contain("[command summary] yt-dlp").And.Contain("[output] Completed")
                .And.NotContain(id).And.NotContain("https://").And.NotContain("[metadata]").And.NotContain("[progress]");
        }
        finally
        {
            await app.RunAsync("open", "settings", "Advanced");
            await app.RunAsync("set", commands, "off");
            await app.RunAsync("set", stages, "off");
            await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
            await app.RunAsync("home");
        }

        // After the summaries: the log is one file for the whole app, and the full text has addresses
        await CheckFullTextAsync();
    }

    /// <summary>The downloader log keeps the full command while the terminal leaves commands out.</summary>
    private async Task CheckFullTextAsync()
    {
        const string id = "logfull0001";
        const string commands = "Full commands";
        const string shown = "Show commands";
        await InitializeAsync();
        await app.RunAsync("open", "settings", "Advanced");
        try
        {
            await app.RunAsync("set", commands, "on");
            await app.RunAsync("set", shown, "off");
            await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
            app.ReadSettings().LogDownloaderFullCommands.Should().BeTrue();
            app.ReadSettings().TerminalCommands.Should().BeFalse();
            await app.RunAsync("open", "queue");
            await app.RunAsync("click", "tab:Downloads");
            await AddAsync(id);
            await app.RunAsync("click", "Start queue");
            await WaitForStatusAsync(id, "Complete");
            Avalonia.Services.AppLog.ReadLatest(kind: Avalonia.Services.LogKind.Downloader, folder: Path.Combine(app.Root, "Local", "Jo3ba", "logs"))
                .Should().Contain("[command] > yt-dlp").And.Contain(id);
        }
        finally
        {
            await app.RunAsync("open", "settings", "Advanced");
            await app.RunAsync("set", commands, "off");
            await app.RunAsync("set", shown, "on");
            await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
            await app.RunAsync("home");
        }
    }

    private async Task AddAsync(params string[] ids)
    {
        await app.RunAsync("click", "Add multiple URLs");
        await app.RunAsync("type", "textbox:URLs", string.Join('\n', ids.Select(Url)));
        await app.RunAsync("click", "button:Add All");
        await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(Items)).Count(r => r.Contains("youtube")) == ids.Length, "all are added");
    }

    private async Task WaitForStatusAsync(string id, string status, int seconds = 30)
    {
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("rows", Items)).Split("\n").Any(l => l.Contains(id) && l.Contains(status)),
            $"{id} is {status}",
            seconds,
            async () => $"{await app.RunAsync("rows", Items)}\n{app.ReadLog(id)}");
    }

    [Fact]
    public async Task AddUrl_ShouldDownloadTheVideo()
    {
        await app.RunAsync("click", "#AddUrlButton");
        await app.RunAsync("type", "textbox:URL", Url("addurl00001"));
        await app.RunAsync("click", "button:Add");
        await app.RunAsync("click", "Start queue");

        await WaitForStatusAsync("addurl00001", "Complete");
        (await app.RunAsync("rows", Items)).Should().Contain("Fake video addurl00001");
        Directory.GetFiles(app.Downloads, "*addurl00001*", SearchOption.AllDirectories).Should().ContainSingle(
            "it went to {0}; log: {1}",
            string.Join(", ", Directory.GetFiles(app.Root, "*addurl00001*", SearchOption.AllDirectories)),
            app.ReadLog("addurl00001"));
    }

    [Fact]
    public async Task AlwaysSimulate_ShouldOnlyCheckTheVideoAndSaySo()
    {
        const string id = "simulate001";
        await using (var context = app.OpenDatabase())
        {
            context.Videos.Add(new Video { Url = Url(id), Title = "Listed title", AlwaysSimulate = true, Status = DownloadStatus.Queued });
            await context.SaveChangesAsync();
        }

        try
        {
            await AddAsync(id);
            await app.RunAsync("click", "Start queue");

            await WaitForStatusAsync(id, "Checked only");
            (await app.RunAsync("rows", Items)).Should().Contain("Always simulate").And.NotContain("Failed").And.NotContain("Complete");
            Directory.GetFiles(app.Root, $"*{id}*", SearchOption.AllDirectories).Should().BeEmpty();
            await using var context = app.OpenDatabase();
            (await context.Videos.SingleAsync(v => v.Url == Url(id))).Title.Should().Be($"Fake video {id}");
        }
        finally
        {
            await using var context = app.OpenDatabase();
            await context.Videos.Where(v => v.Url == Url(id)).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task StoredComments_ShouldBeReadableAndFoundWithoutAnyFile()
    {
        const string id = "comments001";
        await using (var context = app.OpenDatabase())
        {
            context.Videos.Add(new Video { Url = Url(id), Title = "Commented", AlwaysSimulate = true, Status = DownloadStatus.Queued });
            await context.SaveChangesAsync();
        }

        try
        {
            await SetCommentsAsync("on");
            app.ReadSettings().Download.StoreComments.Should().BeTrue();
            app.ReadSettings().Download.CheckComments.Should().BeTrue();
            await app.RunAsync("open", "queue");
            await app.RunAsync("click", "tab:Downloads");
            await AddAsync(id);
            await app.RunAsync("click", "Start queue");
            await WaitForStatusAsync(id, "Checked only");
            Directory.GetFiles(app.Root, $"*{id}*", SearchOption.AllDirectories).Should().BeEmpty();

            await app.RunAsync("open", "library");
            // The library keeps what it showed last, and this video has no file
            await app.RunAsync("set", "Show", "All Videos");
            await app.RunAsync("type", "#SearchBox", "comments:\"fake comment\"");
            await app.RunAsync("wait", $"row:Fake video {id}");
            await app.RunAsync("menu", $"row:Fake video {id}", "Comments…");
            await app.RunAsync("wait", "button:Close comments");
            await AppFixture.EventuallyAsync(async () => (await app.RunAsync("text", "--window", $"Comments: Fake video {id}")).Contains("A fake comment"), "the comment is shown");
            await app.RunAsync("click", "button:Close comments");
        }
        finally
        {
            await app.RunAsync("home");
            await app.RunAsync("clear", "#SearchBox");
            await SetCommentsAsync("off");
            await app.RunAsync("home");
            await using var context = app.OpenDatabase();
            await context.Videos.Where(v => v.Url == Url(id)).ExecuteDeleteAsync();
        }

        async Task SetCommentsAsync(string value)
        {
            await app.RunAsync("open", "settings", "Downloads");
            // The switch of checks shows only while comments are kept
            if (value == "off")
                await app.RunAsync("set", "Get comments with checks", value);
            await app.RunAsync("set", "Keep comments in the database too", value);
            if (value == "on")
                await app.RunAsync("set", "Get comments with checks", value);
            await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        }
    }

    [Fact]
    public async Task FailedMerge_ShouldMergeIntoMkvInstead()
    {
        // FFmpeg cannot merge this video and audio into WebM ("Conversion failed!"); MKV takes any mix
        await AddAsync("mergebad001");
        await app.RunAsync("click", "Start queue");

        await WaitForStatusAsync("mergebad001", "Complete");
        Directory.GetFiles(app.Downloads, "*mergebad001*.mkv", SearchOption.AllDirectories).Should().ContainSingle();
    }

    [Fact]
    public async Task FailedMerge_WithDamagedLeftoverPart_ShouldDownloadThePartAgain()
    {
        // An earlier, unfinished download left a cut-short video part; yt-dlp reuses it and FFmpeg
        // fails in WebM and MKV alike, so the part is deleted and downloaded again
        Directory.CreateDirectory(app.Downloads);
        var damaged = Path.Combine(app.Downloads, "Fake video brokenpart1.f401.mp4");
        await File.WriteAllBytesAsync(damaged, new byte[16]);

        await AddAsync("brokenpart1");
        await app.RunAsync("click", "Start queue");

        await WaitForStatusAsync("brokenpart1", "Complete");
        File.Exists(damaged).Should().BeFalse("the damaged part is deleted before downloading it again");
        Directory.GetFiles(app.Downloads, "*brokenpart1*.mkv", SearchOption.AllDirectories).Should().ContainSingle(
            "log: {0}", app.ReadLog("brokenpart1"));
    }

    [Fact]
    public async Task DownloadFailures_ShouldShowDistinctCauses()
    {
        await AddAsync("deleted0001", "blocked0001", "offline0001", "provider001");
        await app.RunAsync("click", "Start queue");

        await WaitForStatusAsync("deleted0001", "Video unavailable");
        await WaitForStatusAsync("blocked0001", "Access blocked");
        await WaitForStatusAsync("offline0001", "Network error", seconds: 60);
        await WaitForStatusAsync("provider001", "YouTube download error", seconds: 60);
    }

    [Fact]
    public async Task AddUrl_ShouldRecognizePlaylists()
    {
        await app.RunAsync("click", "#AddUrlButton");
        await app.RunAsync("type", "textbox:URL", "https://www.youtube.com/playlist?list=queuelist");
        await app.RunAsync("click", "button:Add");
        await app.RunAsync("wait", "text:Playlist Detected");
        await app.RunAsync("click", "button:Download All");

        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(Items)).Count(r => r.Contains("queuelist")) == 3,
            "all videos of the playlist are added");
    }

    [Fact]
    public async Task AddUrl_ShouldTakeOnlyWhatTheProfileTakesOfAPlaylist()
    {
        await using (var context = app.OpenDatabase())
        {
            context.DownloadProfiles.Add(new DownloadProfile
            {
                Name = "Part of a list",
                VideoQuality = "720",
                PlaylistEnd = 2,
                PlaylistOrder = Avalonia.Models.PlaylistOrder.Reverse,
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        await app.RunAsync("click", "#AddUrlButton");
        await app.RunAsync("set", "Download profile", "Part of a list");
        await app.RunAsync("type", "textbox:URL", "https://www.youtube.com/playlist?list=ranged");
        await app.RunAsync("click", "button:Add");
        await app.RunAsync("wait", "text:Only what the profile Part of a list takes is added: items 1 to 2, Reversed (oldest first)");
        await app.RunAsync("click", "button:Download All");

        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(Items)).Count(r => r.Contains("ranged")) == 2,
            "two of the three videos are added");
        (await File.ReadAllTextAsync(app.YtDlpLog)).Should().Contain("--playlist-end").And.Contain("--playlist-reverse");
    }

    [Fact]
    public async Task ImportFromFile_ShouldAddTheUrls()
    {
        var file = Path.Combine(app.Root, "urls.txt");
        await File.WriteAllLinesAsync(file, [Url("import00001"), Url("import00002")]);

        await app.RunAsync("pick", file);
        await app.RunAsync("click", "Import URLs from file");
        // The addresses are shown first, with the library folder and "Add to the library without downloading" to choose
        await app.RunAsync("click", "button:Add All");

        await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(Items)).Count(r => r.Contains("import0000")) == 2, "both are added");
    }

    [Fact]
    public async Task PauseResumeCancel_ShouldControlADownload()
    {
        await AddAsync("slow0000001");
        await app.RunAsync("click", "Start queue");
        await WaitForStatusAsync("slow0000001", "Downloading");

        await app.RunAsync("click", $"{Items} >> row:1 >> Pause");
        await WaitForStatusAsync("slow0000001", "Paused");
        await app.RunAsync("click", $"{Items} >> row:1 >> Resume");
        await WaitForStatusAsync("slow0000001", "Downloading");
        await app.RunAsync("click", $"{Items} >> row:1 >> Cancel");
        await WaitForStatusAsync("slow0000001", "Cancelled");
    }

    [Fact]
    public async Task PauseAllAndResumeAll_ShouldControlEveryDownload()
    {
        await AddAsync("slow0000002");
        await app.RunAsync("click", "Start queue");
        await WaitForStatusAsync("slow0000002", "Downloading");

        await app.RunAsync("click", "Pause all");
        await WaitForStatusAsync("slow0000002", "Paused");
        await app.RunAsync("click", "Resume all");
        await WaitForStatusAsync("slow0000002", "Downloading");
    }

    [Fact]
    public async Task Failure_ShouldShowWhyAndCanBeRetried()
    {
        await AddAsync("fail0000001");
        await app.RunAsync("click", "Start queue");
        await WaitForStatusAsync("fail0000001", "Failed", seconds: 90);
        (await app.RunAsync("text", Items)).Should().Contain("always fails");

        // Details show the full error and the download's own output; the page opens in the browser
        await app.RunAsync("click", $"{Items} >> row:1 >> Download details");
        (await app.RunAsync("text")).Should().Contain("fail0000001").And.Contain("always fails");
        await app.RunAsync("click", "button:Open in browser");
        (await app.RunAsync("opened")).Should().Contain("fail0000001");
        await app.RunAsync("click", "button:Close");
        await app.RunAsync("wait", "Download output", "--gone");

        var tries = await app.CountYtDlpRunsAsync("fail0000001");
        await app.RunAsync("click", $"{Items} >> row:1 >> Retry");
        await AppFixture.EventuallyAsync(async () => await app.CountYtDlpRunsAsync("fail0000001") > tries, "it is tried again");
        await WaitForStatusAsync("fail0000001", "Failed", seconds: 90);

        tries = await app.CountYtDlpRunsAsync("fail0000001");
        await app.RunAsync("click", "Retry all failed");
        await AppFixture.EventuallyAsync(async () => await app.CountYtDlpRunsAsync("fail0000001") > tries, "all are tried again");
    }

    [Fact]
    public async Task Order_ShouldFollowTheMoveCommands()
    {
        await AddAsync("order000001", "order000002", "order000003");
        await ExpectOrderAsync("1", "2", "3");

        await app.RunAsync("click", $"{Items} >> row:order000001 >> Move Down");
        await ExpectOrderAsync("2", "1", "3");
        await app.RunAsync("click", $"{Items} >> row:order000001 >> Move Up");
        await ExpectOrderAsync("1", "2", "3");
        await app.RunAsync("menu", $"{Items} >> row:order000003", "Move to Top");
        await ExpectOrderAsync("3", "1", "2");
        await app.RunAsync("menu", $"{Items} >> row:order000003", "Move to Bottom");
        await ExpectOrderAsync("1", "2", "3");
    }

    private async Task ExpectOrderAsync(params string[] ends)
    {
        await AppFixture.EventuallyAsync(
            async () =>
            {
                var rows = (await app.RowsAsync(Items)).Where(r => r.Contains("order")).ToArray();
                return rows.Length == ends.Length && rows.Zip(ends).All(p => p.First.Contains($"order00000{p.Second}"));
            },
            $"the order is {string.Join(", ", ends)}");
    }

    [Theory]
    [InlineData("High")]
    [InlineData("Normal")]
    [InlineData("Low")]
    public async Task Priority_ShouldBeSetFromTheMenu(string priority)
    {
        await AddAsync("prior000001");

        await app.RunAsync("menu", $"{Items} >> row:prior000001", "Set Priority", priority);

        await AppFixture.EventuallyAsync(
            () => Task.FromResult(PriorityOf("prior000001") == priority),
            $"the priority is {priority}");
    }

    private string? PriorityOf(string id)
    {
        using var context = app.OpenDatabase();
        return context.DownloadQueue.AsEnumerable().FirstOrDefault(q => q.Url.Contains(id))?.Priority.ToString();
    }

    [Fact]
    public async Task Row_ShouldShowWhichChannelTheVideoBelongsTo()
    {
        // Seeded videos 21 to 40 belong to the seeded channel; 11 to 20 to none
        await AddAsync("seed0000021", "seed0000011");

        (await app.RowsAsync(Items)).Single(r => r.Contains("seed0000021")).Should().Contain("Channel: Seeded channel");
        (await app.RowsAsync(Items)).Single(r => r.Contains("seed0000011")).Should().NotContain("Channel:");
    }

    /// <summary>The last download command for a video; reading its details first (-J) asks for the same format.</summary>
    private async Task<string> WaitForYtDlpAsync(string id, string expected)
    {
        string? line = null;
        await AppFixture.EventuallyAsync(
            async () => (line = (await app.ReadYtDlpLogAsync()).LastOrDefault(l => l.Contains(id) && l.Contains(expected) && !l.Contains(" -J "))) != null,
            $"yt-dlp is asked for {expected} for {id}",
            60,
            async () => string.Join(Environment.NewLine, (await app.ReadYtDlpLogAsync()).Where(l => l.Contains(id))) + Environment.NewLine + app.ReadLog(id));
        return line!;
    }

    [Fact]
    public async Task ChannelProfile_ShouldBeUsedForItsVideosAndKeepTheChannelsFolder()
    {
        // Seeded in the database: choosing a channel's profile on screen is a later story
        await using (var context = app.OpenDatabase())
        {
            var profile = await context.DownloadProfiles.SingleAsync(p => p.Name == "Audio Only (MP3)" && p.IsBuiltIn);
            var channel = new Channel
            {
                Url = "https://www.youtube.com/@profiled",
                Name = "Profiled channel",
                IsSubscribed = true,
                LastChecked = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow,
                DownloadProfileId = profile.Id
            };
            context.Channels.Add(channel);
            context.Videos.Add(new Video
            {
                Url = Url("chanprof001"),
                Title = "Profiled video",
                Channel = channel,
                Status = DownloadStatus.Queued,
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        try
        {
            await AddAsync("chanprof001");
            await app.RunAsync("click", "Start queue");

            var line = await WaitForYtDlpAsync("chanprof001", "--audio-format mp3");
            line.Should().Contain("-x");
            await WaitForStatusAsync("chanprof001", "Complete");
            var file = Directory.GetFiles(app.Root, "*chanprof001*", SearchOption.AllDirectories)
                .Should().ContainSingle(f => !f.EndsWith(".json", StringComparison.Ordinal) && !f.EndsWith(".log", StringComparison.Ordinal)).Subject;
            Path.GetFileName(Path.GetDirectoryName(file)).Should().Be("Profiled channel", "a profile never changes the folder");
        }
        finally
        {
            await app.ForgetChannelAsync("Profiled channel");
        }
    }

    [Fact]
    public async Task AddUrl_WithAProfile_ShouldDownloadWithItAndShowIt()
    {
        await app.RunAsync("click", "#AddUrlButton");
        await app.RunAsync("type", "textbox:URL", Url("addprof0001"));
        (await app.RunAsync("get", "Download profile")).Should().Be("Use settings (no profile)");
        await app.RunAsync("set", "Download profile", "Audio Only (MP3)");
        await app.RunAsync("click", "button:Add");

        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(Items)).Any(r => r.Contains("addprof0001") && r.Contains("Profile: Audio Only (MP3)")),
            "the row shows the profile");
        await app.RunAsync("click", "Start queue");
        (await WaitForYtDlpAsync("addprof0001", "--audio-format mp3")).Should().Contain("-x");
    }

    [Fact]
    public async Task AddUrl_WithSettings_ShouldUseTheSettingsQuality()
    {
        await app.RunAsync("click", "#AddUrlButton");
        await app.RunAsync("type", "textbox:URL", Url("noprof00001"));
        await app.RunAsync("click", "button:Add");
        await app.RunAsync("click", "Start queue");

        var line = await WaitForYtDlpAsync("noprof00001", "bestvideo");
        line.Should().NotContain("--audio-format").And.NotContain("--merge-output-format");
        (await app.RowsAsync(Items)).Single(r => r.Contains("noprof00001")).Should().NotContain("Profile:");
    }

    [Fact]
    public async Task AddDownload_WithAProfile_ShouldDownloadWithIt()
    {
        await app.RunAsync("open", "add-download");
        await app.RunAsync("type", "textbox:URL", Url("mainprof001"));
        await app.RunAsync("set", "Download profile", "480p");
        await app.RunAsync("click", "button:Download");
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("click", "Start queue");

        (await WaitForYtDlpAsync("mainprof001", "height<=480")).Should().Contain("--merge-output-format mp4");
        (await app.RowsAsync(Items)).Single(r => r.Contains("mainprof001")).Should().Contain("Profile: 480p");
    }

    [Fact]
    public async Task AddDownload_WithAFormatAndAFileName_ShouldDownloadWithThem()
    {
        await app.RunAsync("open", "add-download");
        await app.RunAsync("type", "textbox:URL", Url("chosenname1"));
        await app.RunAsync("type", "Format (optional)", "137+140");
        await app.RunAsync("type", "File name (optional)", "My chosen name.mp4");
        await app.RunAsync("click", "button:Download");
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("click", "Start queue");

        (await WaitForYtDlpAsync("chosenname1", "137+140")).Should().Contain("My chosen name.%(ext)s")
            .And.NotContain("My chosen name.mp4.");
    }

    [Fact]
    public async Task Remove_ShouldTakeItemsOut()
    {
        await AddAsync("remove00001", "remove00002");

        await app.RunAsync("click", $"{Items} >> row:remove00001 >> Remove from queue");
        await AppFixture.EventuallyAsync(async () => !(await app.RunAsync("rows", Items)).Contains("remove00001"), "the first is gone");
        await app.RunAsync("menu", $"{Items} >> row:remove00002", "Remove");
        await AppFixture.EventuallyAsync(async () => await app.RunAsync("rows", "#QueueItemsControl") == "(no rows)", "both are gone");
    }

    [Fact]
    public async Task ClearCompleted_ShouldKeepTheRest()
    {
        await AddAsync("clear000001", "slow0000003");
        await app.RunAsync("click", "Start queue");
        await WaitForStatusAsync("clear000001", "Complete");

        await app.RunAsync("click", "Clear completed");

        await AppFixture.EventuallyAsync(async () => !(await app.RunAsync("rows", Items)).Contains("clear000001"), "the completed one is gone");
        (await app.RunAsync("rows", Items)).Should().Contain("slow0000003");
    }

    [Fact]
    public async Task ClearQueue_ShouldAskFirst()
    {
        await AddAsync("keep0000001");

        await app.RunAsync("click", "Clear entire queue");
        await app.RunAsync("click", "button:Cancel");
        (await app.RunAsync("rows", Items)).Should().Contain("keep0000001");

        await app.RunAsync("click", "Clear entire queue");
        await app.RunAsync("click", "button:Clear Queue");
        await AppFixture.EventuallyAsync(async () => await app.RunAsync("rows", Items) == "(no rows)", "the queue is empty");
    }

    [Fact]
    public async Task StopQueue_ShouldHoldWhatIsAddedLaterAndSayWhyOnEveryPage()
    {
        const string notice = "The queue is stopped. Waiting downloads begin when you click Start in the Queue.";
        (await app.RunAsync("text")).Should().NotContain(notice, "nothing waits yet");

        await AddAsync("held0000001");
        (await app.RunAsync("text")).Should().Contain(notice);
        await app.RunAsync("open", "library");
        (await app.RunAsync("text")).Should().Contain(notice);
        await app.RunAsync("open", "queue");
        (await app.RunAsync("rows", Items)).Should().Contain("Queued").And.NotContain("Complete");

        await app.RunAsync("click", "Start queue");
        await WaitForStatusAsync("held0000001", "Complete");
        (await app.RunAsync("text")).Should().NotContain(notice);
    }

    [Fact]
    public async Task ClearQueue_ShouldStopWhatIsDownloading()
    {
        await AddAsync("slow0000071", "slow0000072", "slow0000073");
        await app.RunAsync("click", "Start queue", "--no-wait");
        await WaitForStatusAsync("slow0000071", "Downloading");

        await app.RunAsync("click", "Clear entire queue");
        await app.RunAsync("click", "button:Clear Queue");
        await AppFixture.EventuallyAsync(async () => await app.RunAsync("rows", Items) == "(no rows)", "the queue is empty");

        // The slots are free again
        await AddAsync("after000001");
        await app.RunAsync("click", "Start queue", "--no-wait");
        await WaitForStatusAsync("after000001", "Complete");
    }

    [Fact]
    public async Task Checks_ShouldNotUseUpTheDownloadSlots()
    {
        await app.RunAsync("open", "subscriptions");
        await app.RunAsync("click", "tab:Channels");
        for (var i = 0; i < 5; i++)
        {
            await app.RunAsync("click", "row:Seeded channel >> Check for new videos");
        }

        await app.RunAsync("open", "queue");
        await AddAsync("checks00001");
        await app.RunAsync("click", "Start queue", "--no-wait");
        await WaitForStatusAsync("checks00001", "Complete");
    }

    [Fact]
    public async Task ConcurrentDownloads_ShouldAcceptOnlySensibleNumbers()
    {
        await app.RunAsync("set", "Concurrent downloads", "5");
        (await app.RunAsync("get", "Concurrent downloads")).Should().Be("5");
        (await app.FailAsync("set", "Concurrent downloads", "50")).Should().Contain("outside 1 to 32");
        await app.RunAsync("set", "Concurrent downloads", "3");
    }

    [Fact]
    public async Task Dialogs_ShouldCloseWithCancel()
    {
        await app.RunAsync("click", "#AddUrlButton");
        await app.RunAsync("type", "textbox:URL", "nothing");
        await app.RunAsync("click", "button:Cancel");
        await app.RunAsync("click", "Add multiple URLs");
        await app.RunAsync("click", "button:Cancel");
        (await app.RunAsync("rows", Items)).Should().Be("(no rows)");
    }

    [Fact]
    public async Task OperationsAndTerminal_ShouldShowAndForgetWhatHappened()
    {
        await AddAsync("term0000001");
        await app.RunAsync("click", "Start queue");
        await WaitForStatusAsync("term0000001", "Complete");

        await app.RunAsync("click", "tab:Terminal");
        (await app.RunAsync("text")).Should().Contain("Tool Output Terminals");
        await app.RunAsync("wait", "button:Close terminal[1]");
        await app.RunAsync("click", "button:Close terminal[1]");
        await app.RunAsync("click", "button:Clear finished");
        await app.RunAsync("wait", "text:No tool output yet");

        await app.RunAsync("open", "subscriptions");
        await app.RunAsync("click", "row:Seeded channel >> Check for new videos");
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Operations");
        await app.RunAsync("wait", "text:Seeded channel", "--timeout", "30");
        await app.RunAsync("click", "button:Clear Done");
        await app.TryRunAsync("click", "button:Clear All");
        await app.RunAsync("wait", "text:No operations yet");
    }

    [Fact]
    public async Task ShowTerminal_ShouldOpenTheTerminalOfADownloadAndOfAnOperationAndLeadBack()
    {
        // Before a download starts the button is off with the reason as its tooltip: see QueueTerminalNavigationTests
        await AddAsync("termshow001");
        await app.RunAsync("click", "Start queue");
        await WaitForStatusAsync("termshow001", "Complete");

        // From the download's row to its terminal, which starts with whose run it is, and back
        await app.RunAsync("click", $"{Items} >> row:termshow001 >> Show terminal");
        (await app.RunAsync("vm", "get", "Queue.SelectedTabIndex")).Should().Be("2");
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("text")).Contains("[termshow001] · attempt 1 · route"),
            "the terminal of the download is shown");
        await app.RunAsync("click", "button:Go to download");
        (await app.RunAsync("vm", "get", "Queue.SelectedTabIndex")).Should().Be("0");
        (await app.RunAsync("vm", "get", "Queue.SelectedItem.Url")).Should().Contain("termshow001");

        // From its details dialog too
        await app.RunAsync("click", $"{Items} >> row:termshow001 >> Download details");
        await app.RunAsync("click", "button:Show terminal of this download");
        await app.RunAsync("wait", "Download output", "--gone");
        (await app.RunAsync("vm", "get", "Queue.SelectedTabIndex")).Should().Be("2");

        // From an operation's row to its terminal, and back
        await app.RunAsync("open", "subscriptions");
        await app.RunAsync("click", "row:Seeded channel >> Check for new videos");
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Operations");
        await app.RunAsync("wait", "#OperationsHistoryControl >> row:Seeded channel >> Show terminal", "--timeout", "30");
        await app.RunAsync("click", "#OperationsHistoryControl >> row:Seeded channel >> Show terminal");
        (await app.RunAsync("vm", "get", "Queue.SelectedTabIndex")).Should().Be("2");
        (await app.RunAsync("vm", "get", "Queue.TerminalState.SelectedTerminal.Title")).Should().Contain("Seeded channel");
        await app.RunAsync("click", "button:Go to operation");
        (await app.RunAsync("vm", "get", "Queue.SelectedTabIndex")).Should().Be("1");
        (await app.RunAsync("vm", "get", "Queue.SelectedOperation.Title")).Should().Contain("Seeded channel");
    }

    [Fact]
    public async Task FoundVideos_ShouldBeDownloadableFromOperations()
    {
        await app.RunAsync("click", "tab:Operations");
        var clear = await app.TryRunAsync("click", "button:Clear All");
        clear.Code.Should().BeOneOf(0, 1);

        await app.RunAsync("open", "subscriptions");
        await app.RunAsync("click", "row:Seeded channel >> Check for new videos");
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Operations");
        await app.RunAsync("wait", "button:Download All", "--timeout", "30");
        await app.RunAsync("click", "button:Download All[1]");
        await app.RunAsync("click", "tab:Downloads");

        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(Items)).Count(r => r.Contains("seeded")) == 3,
            "the found videos are in the queue");
    }
}
