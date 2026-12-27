using System.Text.Json;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Hovering, dragging, menus, and features that happen by themselves.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class InteractionTests(AppFixture app) : IAsyncLifetime
{
    private const string List = "#VideoListBox";
    private const string Gallery = "#GalleryScrollViewer";

    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
        await app.DismissNoticesAsync();
        await app.RunAsync("vm", "set", "Library.CurrentViewMode", "List");
        await app.RunAsync("set", "Show", "All Videos");
        await app.RunAsync("set", "Sort by", "Title");
        await app.RunAsync("set", "Toggle sort direction (Ascending/Descending)", "off");
        await app.RunAsync("type", "Search videos...", "A seeded video 0");
        await app.RunAsync("wait", $"{List} >> row:A seeded video 01");

        // The search applies a moment after typing and redraws the rows; wait for that so a hover lands on the final row
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)) is { Length: > 0 } rows && rows.All(r => r.Contains("A seeded video 0")),
            "the list shows only the searched videos");
    }

    public async Task DisposeAsync()
    {
        await app.RunAsync("home");
        await app.RunAsync("clear", "Search videos...");
    }

    private async Task CheckExternalWatchAsync(string title, bool checkRow = true)
    {
        await AppFixture.EventuallyAsync(async () =>
        {
            await using var context = app.OpenDatabase();
            var video = context.Videos.Single(v => v.Title == title);
            return context.WatchHistories.Any(h => h.VideoId == video.Id && h.IsWatched) && !video.IsNew && !video.IsWatchLater;
        }, $"external playback marks {title} watched");
        if (checkRow)
            await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Any(r => r.Contains(title) && r.Contains("Watched")),
                "the library row refreshes after external playback");

        // The other tests share this library and expect the seeded videos to be unwatched.
        await app.RunAsync("menu", $"{(checkRow ? List : Gallery)} >> row:{title}", "Mark as unwatched");
        await AppFixture.EventuallyAsync(() =>
        {
            using var context = app.OpenDatabase();
            return Task.FromResult(!context.WatchHistories.Any(h => h.Video!.Title == title && h.IsWatched));
        }, "the seed is unwatched again");
    }

    [Fact]
    public async Task Play_ShouldAppearOnHoverInTheList()
    {
        // The search can redraw the rows once more after the setup saw them
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("tree", List)).Contains("\"Play video\" (on hover)"),
            "each row offers Play video on hover");

        await app.RunAsync("click", $"{List} >> row:A seeded video 01 >> Play video");
        (await app.RunAsync("windows")).Should().Contain("A seeded video 01");
        await app.RunAsync("close", "A seeded video 01");
        await app.RunAsync("menu", $"{List} >> row:A seeded video 01", "Open with default app");
        (await app.RunAsync("opened")).Should().EndWith("A seeded video 01.mp4");
        await CheckExternalWatchAsync("A seeded video 01");
    }

    [Fact]
    public async Task Play_ShouldUseThePlayerChosenInSettings()
    {
        // Any program that exists will do: the tests never start other programs, they only note what would run
        var program = Environment.ProcessPath!;
        await app.RunAsync("open", "settings", "General");
        try
        {
            await app.RunAsync("set", "Play videos with", "Another program");
            await app.RunAsync("type", "textbox:Player program", program);
            await app.RunAsync("type", "textbox:Player arguments", "--fs {file}");
            await AppFixture.EventuallyAsync(
                async () =>
                {
                    await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
                    var saved = app.ReadSettings();
                    return saved.VideoPlayer == VideoPlayerChoice.External && saved.ExternalPlayerPath == program &&
                           saved.ExternalPlayerArguments == "--fs {file}";
                },
                "the player program is saved");

            await ShowSeededVideosAsync();
            await app.RunAsync("click", $"{List} >> row:A seeded video 01 >> Play video");
            var opened = await app.RunAsync("opened");
            opened.Should().StartWith($"{program} --fs ").And.EndWith("A seeded video 01.mp4");
            (await app.RunAsync("windows")).Should().NotContain("A seeded video 01", "the built-in player stays closed");
            await CheckExternalWatchAsync("A seeded video 01");

            // The built-in player is still in the video's menu
            await app.RunAsync("menu", $"{List} >> row:A seeded video 01", "Open in built-in player");
            (await app.RunAsync("windows")).Should().Contain("A seeded video 01");
            await app.RunAsync("close", "A seeded video 01");

            await app.RunAsync("open", "settings", "General");
            await app.RunAsync("set", "Play videos with", "System default app");
            await ShowSeededVideosAsync();
            await app.RunAsync("menu", $"{List} >> row:A seeded video 01", "Play");
            (await app.RunAsync("opened")).Should().NotStartWith(program).And.EndWith("A seeded video 01.mp4");
            await CheckExternalWatchAsync("A seeded video 01");
        }
        finally
        {
            await app.RunAsync("open", "settings", "General");
            await app.RunAsync("set", "Play videos with", "Built-in player");
            await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
            await app.RunAsync("home");
        }
    }

    private async Task ShowSeededVideosAsync()
    {
        await app.RunAsync("home");
        await app.RunAsync("type", "Search videos...", "A seeded video 0");
        await app.RunAsync("wait", $"{List} >> row:A seeded video 01");
    }

    [Fact]
    public async Task ListPlayButton_ReplacesPlaybackInOneWindow()
    {
        const string first = "Switch playback one";
        const string second = "Switch playback two";
        const string onlineId = "switchweb01";
        var online = await LiveSeeds.AddLivestreamAsync(app, onlineId, VideoLiveStatus.NotLive);
        await using (var db = app.OpenDatabase())
        {
            foreach (var (title, id) in new[] { (first, 1), (second, 2) })
            {
                var sound = await Workflows.WriteSoundAsync(app, seconds: 60 * id);
                var path = Path.Combine(app.Downloads, title + ".wav");
                File.Copy(sound, path);
                db.Videos.Add(new Video
                {
                    Url = "https://example.org/switch-playback/" + id,
                    Title = title,
                    FilePath = path,
                    Status = DownloadStatus.Complete,
                    CreatedAt = DateTime.UtcNow
                });
            }
            await db.SaveChangesAsync();
        }

        try
        {
            await app.RunAsync("type", "Search videos...", "Switch playback");
            foreach (var title in new[] { first, second })
            {
                var button = $"{List} >> row:{title} >> #ListRowPlayButton";
                await app.RunAsync("wait", button, "--window", "Jo3ba");
                await app.RunAsync("click", button, "--window", "Jo3ba");
                await AppFixture.EventuallyAsync(async () => (await app.RunAsync("windows")).Contains(title),
                    "the player shows the selected title");
                var duration = title == first ? "60" : "120";
                await AppFixture.EventuallyAsync(async () =>
                    await app.RunAsync("vm", "get", "VideoPlayer.Duration") == duration && await PositionAsync() > 0,
                    "the selected file plays with its own duration");
            }
            (await app.RunAsync("windows")).Should().Contain(second).And.NotContain(first);

            // A failed online selection replaces the local file, and another row recovers without closing the player.
            await app.RunAsync("type", "Search videos...", onlineId, "--window", "Jo3ba");
            var webButton = $"{List} >> row:{online} >> #ListRowPlayButton";
            await app.RunAsync("wait", webButton, "--window", "Jo3ba");
            await app.RunAsync("click", webButton, "--window", "Jo3ba");
            await AppFixture.EventuallyAsync(async () => (await app.RunAsync("windows")).Contains(online),
                "the same player switches to the online video");
            await app.RunAsync("wait", "button:Copy details", "--window", online);
            (await app.RunAsync("windows")).Should().NotContain(second);
            await app.RunAsync("type", "Search videos...", first, "--window", "Jo3ba");
            var localButton = $"{List} >> row:{first} >> #ListRowPlayButton";
            await app.RunAsync("wait", localButton, "--window", "Jo3ba");
            await app.RunAsync("click", localButton, "--window", "Jo3ba");
            await AppFixture.EventuallyAsync(async () => (await app.RunAsync("windows")).Contains(first)
                && await PositionAsync() > 0, "local playback resumes after the lookup error");
            (await app.RunAsync("windows")).Should().NotContain(online);
        }
        finally
        {
            foreach (var title in new[] { first, second, online })
                if ((await app.RunAsync("windows")).Contains(title))
                    await app.RunAsync("close", title);
            await LiveSeeds.ForgetVideosAtAsync(app, onlineId);
            // The fixture removes files after VLC releases its handles on shutdown.
            await using var db = app.OpenDatabase();
            db.Videos.RemoveRange(db.Videos.Where(v => v.Url.StartsWith("https://example.org/switch-playback/")));
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task PlayOnline_ResolvesWithoutQueueingFromTheListAndGallery()
    {
        const string id = "online00001";
        var title = await LiveSeeds.AddLivestreamAsync(app, id, VideoLiveStatus.NotLive);
        try
        {
            await app.RunAsync("type", "Search videos...", id);
            await app.RunAsync("wait", $"{List} >> row:{title}");
            await app.RunAsync("menu", $"{List} >> row:{title}", "Play online");
            await AppFixture.EventuallyAsync(async () =>
                (await app.ReadYtDlpLogAsync()).Any(l => l.Contains(id) && l.Contains("--get-url")),
                "the menu requests a stream address");
            if (!AppFixture.IsVisible)
            {
                // Only use the isolated headless clipboard.
                await app.RunAsync("wait", "button:Copy details", "--window", title);
                await app.RunAsync("click", "button:Copy details", "--window", title);
                (await app.RunAsync("clipboard")).Should().Contain(id).And.Contain("exit code 1")
                    .And.Contain("Requested format is not available").And.NotContain("sig=private");
            }
            await app.RunAsync("close", title);
            await app.RunAsync("click", "Toggle between list and gallery view");
            await app.RunAsync("wait", $"{Gallery} >> row:{title}");
            await app.RunAsync("click", $"{Gallery} >> row:{title} >> Play online");
            await AppFixture.EventuallyAsync(async () =>
                (await app.ReadYtDlpLogAsync()).Count(l => l.Contains(id) && l.Contains("--get-url")) == 2,
                "the gallery play button requests a stream address");
            await app.RunAsync("close", title);
            await using var db = app.OpenDatabase();
            db.DownloadQueue.Any(q => q.Url.Contains(id)).Should().BeFalse();
            db.Videos.Single(v => v.Url.Contains(id)).FilePath.Should().BeNull();
        }
        finally
        {
            if ((await app.RunAsync("windows")).Contains(title))
                await app.RunAsync("close", title);
            await app.RunAsync("vm", "set", "Library.CurrentViewMode", "List");
            await LiveSeeds.ForgetVideosAtAsync(app, id);
        }
    }

    [Fact]
    public async Task Gallery_ShouldOfferAllActionsOnHover()
    {
        await app.RunAsync("click", "Toggle between list and gallery view");
        try
        {
            await app.RunAsync("click", $"{Gallery} >> row:A seeded video 02 >> Play video");
            (await app.RunAsync("windows")).Should().Contain("A seeded video 02");
            await app.RunAsync("close", "A seeded video 02");
            await app.RunAsync("menu", $"{Gallery} >> row:A seeded video 02", "Open with default app");
            (await app.RunAsync("opened")).Should().EndWith("A seeded video 02.mp4");
            await CheckExternalWatchAsync("A seeded video 02", checkRow: false);
            await app.RunAsync("click", $"{Gallery} >> row:A seeded video 02 >> Open in browser");
            (await app.RunAsync("opened")).Should().Contain("seed0000002");
            await app.RunAsync("click", $"{Gallery} >> row:A seeded video 02 >> Open folder");
            (await app.RunAsync("opened")).Should().Contain(app.Downloads);
            await app.RunAsync("click", $"{Gallery} >> row:A seeded video 02 >> Remove from library");
            await app.RunAsync("click", "button:Cancel");

            // Only what has not been downloaded can be queued
            await app.RunAsync("type", "Search videos...", "A seeded video 33");
            await app.RunAsync("wait", $"{Gallery} >> row:A seeded video 33");
            await app.RunAsync("click", $"{Gallery} >> row:A seeded video 33 >> Add to download queue");
        }
        finally
        {
            await app.RunAsync("click", "Toggle between list and gallery view");
        }

        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("wait", "#QueueItemsControl", "--value", "seed0000033");
    }

    [Fact]
    public async Task HoverAndLeave_ShouldShowAndHide()
    {
        // The pointer state reaches the row on a later layout pass; on slow machines the first look can be early
        var row = string.Empty;
        await AppFixture.EventuallyAsync(async () =>
        {
            // A row that is being redrawn is gone for a moment: try again rather than fail on the first look
            var hover = await app.TryRunAsync("hover", $"{List} >> row:A seeded video 01 >> #ListThumbnailPanel");
            if (hover.Code != 0)
            {
                row = hover.Error;
                return false;
            }

            row = await app.RunAsync("tree", $"{List} >> row:A seeded video 01", "--all");
            return row.Contains("\"Play video\"") && !row.Contains("on hover");
        }, "hovering the thumbnail shows its buttons", seconds: 10, explain: () => Task.FromResult(row));

        await app.RunAsync("leave");
        (await app.RunAsync("tree", $"{List} >> row:A seeded video 01")).Should().Contain("on hover");
    }

    [Fact]
    public async Task Panel_ShouldBeResizedByDragging()
    {
        var before = await PanelWidthAsync();

        await app.RunAsync("drag", "Resize channels panel", "60", "0");
        (await PanelWidthAsync()).Should().BeApproximately(before + 60, 8);
        await app.RunAsync("drag", "Resize channels panel", "900", "0");
        (await PanelWidthAsync()).Should().BeLessThanOrEqualTo(400);
        await app.RunAsync("drag", "Resize channels panel", "-900", "0");
        (await PanelWidthAsync()).Should().BeGreaterThanOrEqualTo(150);
    }

    private async Task<double> PanelWidthAsync()
    {
        var picture = Path.Combine(app.Root, "panel.png");
        var said = await app.RunAsync("screenshot", picture, "#SidebarPanel");
        return double.Parse(said.Split('(')[1].Split('x')[0]);
    }

    [Fact]
    public async Task Menus_ShouldWorkClickByClick()
    {
        await app.RunAsync("click", "More options");
        (await app.RunAsync("tree")).Should().Contain("menuitem \"View Logs\"").And.Contain("menuitem \"Exit\"");
        await app.RunAsync("click", "menuitem:About");
        (await app.RunAsync("windows")).Should().Contain("About");
        await app.RunAsync("close");

        await app.RunAsync("click", "combobox:Sort by");
        await app.RunAsync("click", "item:Title");
        (await app.RunAsync("get", "Sort by")).Should().Be("Title");

        // A click next to an open menu closes it first
        await app.RunAsync("click", "More options");
        await app.RunAsync("click", "button:Queue");
        (await app.RunAsync("tree")).Should().NotContain("menuitem");
    }

    [Fact]
    public async Task Player_ShouldPlayAndFollowTheKeyboard()
    {
        var sound = await Workflows.WriteSoundAsync(app, seconds: 60);
        await using (var context = app.OpenDatabase())
        {
            context.Videos.Add(new Video
            {
                Url = "https://example.com/sound",
                Title = "Sound for the player",
                FilePath = sound,
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        await app.RunAsync("open", "player", "Sound for the player");
        (await app.RunAsync("text")).Should().Contain("Sound for the player");
        (await app.RunAsync("vm", "get", "VideoPlayer.HasError")).Should().Be("False");
        await app.RunAsync("click", "Play/Pause (Space)");
        await AppFixture.EventuallyAsync(async () => await PositionAsync() > 0, "it plays");

        const string playerControl = "button:Playback speed";
        await app.RunAsync("press", "Space", playerControl);
        var paused = await PositionAsync();
        await app.RunAsync("sleep", "1");
        (await PositionAsync()).Should().BeApproximately(paused, 0.6, "it is paused");
        await app.RunAsync("press", "Space", playerControl);

        await app.RunAsync("press", "Right", playerControl);
        await AppFixture.EventuallyAsync(async () => await PositionAsync() > 9, "it skips forward");
        await app.RunAsync("click", "⏪");
        await app.RunAsync("click", "⏩");
        var volume = double.Parse(await app.RunAsync("vm", "get", "VideoPlayer.Volume"), System.Globalization.CultureInfo.InvariantCulture);
        await app.RunAsync("press", "Down", playerControl);
        double.Parse(await app.RunAsync("vm", "get", "VideoPlayer.Volume"), System.Globalization.CultureInfo.InvariantCulture)
            .Should().BeApproximately(volume - 0.05, 0.01);
        await app.RunAsync("press", "M", playerControl);
        await app.RunAsync("click", "Stop");
        await app.RunAsync("close");
    }

    [Fact]
    public async Task Player_ClicksOnTheVideo_ShouldPlayPauseAndGoFullscreen()
    {
        var sound = await Workflows.WriteSoundAsync(app, seconds: 60);
        await using (var context = app.OpenDatabase())
        {
            context.Videos.Add(new Video
            {
                Url = "https://example.com/clicks",
                Title = "Clicks on the video",
                FilePath = sound,
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        await app.RunAsync("open", "player", "Clicks on the video");
        await app.RunAsync("click", "Play/Pause (Space)");
        await AppFixture.EventuallyAsync(async () => await app.RunAsync("vm", "get", "VideoPlayer.IsPlaying") == "True", "it plays");

        // One click pauses once the wait for a second click is over, and another plays again
        await app.RunAsync("click", "Video");
        await AppFixture.EventuallyAsync(async () => await app.RunAsync("vm", "get", "VideoPlayer.IsPlaying") == "False", "a click pauses");
        await app.RunAsync("click", "Video");
        await AppFixture.EventuallyAsync(async () => await app.RunAsync("vm", "get", "VideoPlayer.IsPlaying") == "True", "a click plays");

        // A double click goes fullscreen and back, and leaves playing alone
        await app.RunAsync("doubleclick", "Video");
        await AppFixture.EventuallyAsync(async () => await app.RunAsync("vm", "get", "VideoPlayer.IsFullscreen") == "True", "a double click goes fullscreen");
        await app.RunAsync("sleep", "1");
        (await app.RunAsync("vm", "get", "VideoPlayer.IsPlaying")).Should().Be("True");
        await app.RunAsync("doubleclick", "Video");
        await AppFixture.EventuallyAsync(async () => await app.RunAsync("vm", "get", "VideoPlayer.IsFullscreen") == "False", "a double click leaves fullscreen");

        await app.RunAsync("click", "Stop");
        await app.RunAsync("close");
    }

    private async Task<double> PositionAsync()
    {
        return double.Parse(await app.RunAsync("vm", "get", "VideoPlayer.Position"), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Notifications_ShouldRunTheirActionAndBeDismissed()
    {
        await app.RunAsync("open", "notification");
        await app.RunAsync("click", "button:Do it");
        await app.RunAsync("wait", "button:Do it", "--gone");

        await app.RunAsync("open", "notification");
        await app.RunAsync("click", "button:Dismiss");
        await app.RunAsync("wait", "button:Do it", "--gone");
    }

    [Fact]
    public async Task Jobs_ShouldBeShownAndCancelled()
    {
        await app.RunAsync("open", "job");
        await app.RunAsync("click", "button:Example job");
        await app.RunAsync("wait", "text:Example job");

        await app.RunAsync("click", "button:Cancel all downloads");
        await app.RunAsync("wait", "button:Ready");
        await app.RunAsync("click", "button:Clear Completed");
        await app.RunAsync("wait", "button:Clear Completed", "--gone");
        await app.RunAsync("vm", "set", "StatusBar.IsExpanded", "false");
    }

    [Fact]
    public async Task Import_ShouldBringInChannelsAndVideos()
    {
        var file = await Workflows.WriteTartubeExportAsync(app, "imported");
        await app.RunAsync("home");
        await app.RunAsync("set", "Show", "All Videos");
        await app.RunAsync("type", "Search videos...", "Video of imported");
        await app.RunAsync("wait", "#VideoListBox >> row:1", "--gone", "--timeout", "30");
        await app.RunAsync("click", "Import from Tartube");
        await app.RunAsync("pick", file);
        await app.RunAsync("click", "button:Browse...");
        await app.RunAsync("click", "button:Next →");
        await app.RunAsync("wait", "button:Start Import", "--enabled", "--timeout", "30");
        await app.RunAsync("click", "button:← Back");
        await app.RunAsync("click", "button:Next →");
        await app.RunAsync("wait", "button:Start Import", "--enabled", "--timeout", "30");
        await app.RunAsync("check", "Mark all channels as subscribed");
        await app.RunAsync("click", "button:Start Import", "--timeout", "60");
        await app.RunAsync("wait", "text:Import Successful", "--timeout", "60");
        await app.RunAsync("click", "button:Close");
        // The library was open all the while and shows it without being asked again
        await app.RunAsync("wait", "#VideoListBox >> row:Video of imported", "--timeout", "30");
        await app.RunAsync("clear", "Search videos...");
        await Workflows.RestoreDownloadFolderAsync(app);
        app.ReadSettings().DownloadFolder.Should().Be(app.Downloads);

        await using var context = app.OpenDatabase();
        context.Channels.Should().ContainSingle(c => c.Name == "Channel of imported" && c.IsSubscribed);
        context.Videos.Should().ContainSingle(v => v.Title == "Video of imported");

        var channel = context.Channels.Single(c => c.Name == "Channel of imported");
        channel.IsSubscribed = false;
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task Update_ShouldRunYtDlp()
    {
        await app.RunAsync("open", "settings", "Tools");
        var before = await app.CountYtDlpRunsAsync("-U");
        await app.RunAsync("click", "button:Update yt-dlp", "--timeout", "60");
        await AppFixture.EventuallyAsync(async () => await app.CountYtDlpRunsAsync("-U") > before, "yt-dlp is updated");
        // The result is said on the page, not only in the log
        await AppFixture.EventuallyAsync(async () =>
        {
            var text = await app.RunAsync("text");
            return text.Contains("is the latest version") || text.Contains("Updated yt-dlp from");
        }, "the result is shown");
        await app.RunAsync("home");
    }

    [Fact]
    public async Task FailedUpdate_ShouldOpenTheTerminalOutput()
    {
        await using var other = await app.StartOtherAsync(settings =>
        {
            settings.YtDlpPath = Path.Combine(app.Root, "missing-yt-dlp");
            // Its line would open "Library changes" beside the terminal that is closed below
            settings.Backup.Mode = BackupMode.Off;
        });
        await other.RunAsync("open", "settings", "Tools");
        await other.RunAsync("click", "button:Update yt-dlp");
        await other.RunAsync("wait", "text:yt-dlp update failed");
        await other.RunAsync("click", "button:Close");

        await other.RunAsync("click", "button:View update output");
        var text = await other.RunAsync("text");
        text.Should().Contain("yt-dlp update").And.Contain("missing-yt-dlp").And.Contain("Update failed.");
        await other.RunAsync("click", "button:Close terminal");
        await other.RunAsync("wait", "text:No tool output yet");
    }

    [Fact]
    public async Task Downloads_ShouldBeShownInTheStatusBar()
    {
        await app.RunAsync("open", "queue");
        await app.RunAsync("vm", "run", "Queue.ClearAll");
        await app.RunAsync("click", "#AddUrlButton");
        await app.RunAsync("type", "textbox:URL", "https://www.youtube.com/watch?v=slow0000081");
        await app.RunAsync("click", "button:Add");
        await app.RunAsync("click", "Start queue", "--no-wait");

        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("vm", "get", "StatusBar.ActiveJobs")).Contains("slow0000081"), "the download is a job");
        await app.RunAsync("click", "button:Cancel all downloads");
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("rows", "#QueueItemsControl")).Contains("Cancelled"), "the download is cancelled");
        await app.RunAsync("vm", "run", "Queue.ClearAll");
    }

    [Fact]
    public async Task Closing_ShouldStopDownloadsAndContinueThemLater()
    {
        await app.RunAsync("vm", "run", "Queue.ClearAll");
        var begin = DateTime.Now;
        bool IsRunning() => System.Diagnostics.Process.GetProcessesByName("fake-yt-dlp").Any(p =>
        {
            try
            {
                return p.StartTime >= begin;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
        });

        var file = Path.Combine(app.Downloads, "Fake video resume00061.mp4");
        var partial = file + ".part";
        await using var other = await app.StartOtherAsync(settings =>
            settings.VpnGateways = "Resume=socks5h://127.0.0.1:18101");
        await other.RunAsync("open", "queue");
        await other.RunAsync("click", "#AddUrlButton");
        await other.RunAsync("type", "textbox:URL", "https://www.youtube.com/watch?v=resume00061");
        await other.RunAsync("set", "VPN route", "Resume");
        await other.RunAsync("click", "button:Add");
        await other.RunAsync("click", "Start queue", "--no-wait");
        await AppFixture.EventuallyAsync(() => Task.FromResult(IsRunning()), "yt-dlp is started", explain: other.ExplainAsync);
        await AppFixture.EventuallyAsync(() => Task.FromResult(File.Exists(partial) && new FileInfo(partial).Length > 0),
            "the download has written a partial file", explain: other.ExplainAsync);

        await other.RunAsync("stop");
        await AppFixture.EventuallyAsync(() => Task.FromResult(!IsRunning()), "yt-dlp is stopped");
        var saved = await File.ReadAllBytesAsync(partial);
        saved.Length.Should().BeInRange(1, 80 * 1024 - 1);

        string[] start = AppFixture.IsVisible ? ["start"] : ["start", "--headless"];
        await other.RunAsync(start);
        await AppFixture.EventuallyAsync(() => Task.FromResult(File.Exists(file)), "the restarted download finishes", explain: other.ExplainAsync);
        var completed = await File.ReadAllBytesAsync(file);
        completed.Length.Should().Be(80 * 1024);
        completed.Take(saved.Length).Should().Equal(saved);
        File.Exists(partial).Should().BeFalse();

        var invocations = (await File.ReadAllLinesAsync(app.YtDlpLog)).Where(line => line.Contains("resume00061")).ToList();
        invocations.Should().HaveCountGreaterThanOrEqualTo(4)
            .And.OnlyContain(line => line.Contains("socks5h://127.0.0.1:18101"));
    }

    [Fact]
    public async Task VpnRoute_ShouldCycleWhenYouTubeBlocksTheFirstServer()
    {
        const string url = "https://www.youtube.com/watch?v=cycle0001";
        const string gateways = "One=socks5h://127.0.0.1:18101\nTwo=socks5h://127.0.0.1:18102";
        var blockedProxyFile = Path.Combine(app.Root, $"blocked-proxy-{Guid.NewGuid():N}.txt");
        await using var other = await app.StartOtherAsync(
            settings => settings.VpnGateways = gateways,
            new Dictionary<string, string?> { ["FAKE_YTDLP_BLOCK_PROXY_FILE"] = blockedProxyFile });
        await other.RunAsync("open", "queue");
        await other.RunAsync("click", "#AddUrlButton");
        await other.RunAsync("type", "textbox:URL", url);
        await other.RunAsync("click", "button:Add");

        IReadOnlyList<VpnRouteEndpoint> routes;
        await using (var database = other.OpenDatabase())
        {
            var queued = database.DownloadQueue.Single(item => item.Url == url);
            queued.VpnRoute.Should().BeNull("App default should use the automatic pool");
            routes = VpnRoutes.Automatic(gateways, queued.QueueId);
        }
        await File.WriteAllTextAsync(blockedProxyFile, routes[0].Endpoint);

        await other.RunAsync("click", "Start queue", "--no-wait");
        await AppFixture.EventuallyAsync(async () =>
        {
            var rows = await other.RunAsync("rows", "#QueueItemsControl");
            return rows.Split('\n').Any(row => row.Contains("cycle0001") && row.Contains("Complete"));
        }, "the queued download completes through another VPN server", explain: other.ExplainAsync);

        var invocations = (await app.ReadYtDlpLogAsync()).Where(line => line.Contains("cycle0001") && line.Contains("--proxy")).ToList();
        invocations.Should().Contain(line => line.Contains(routes[0].Endpoint));
        invocations.Should().Contain(line => line.Contains(routes[1].Endpoint));
        (await other.RunAsync("rows", "#QueueItemsControl")).Should().Contain($"VPN: {routes[1].Name}");
        File.Exists(Path.Combine(app.Downloads, "Fake video cycle0001.mp4")).Should().BeTrue();
    }

    [Fact]
    public async Task ProxyList_ShouldMoveToTheNextProxyWhenTheFirstIsBlocked()
    {
        const string url = "https://www.youtube.com/watch?v=cycle0001";
        const string first = "http://user:secret@one.invalid:8001";
        const string second = "http://two.invalid:8002";
        var blockedProxyFile = Path.Combine(app.Root, $"blocked-proxy-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(blockedProxyFile, first);
        // Its own folder, so the file it downloads is not already there for the VPN route test
        var downloads = Directory.CreateDirectory(Path.Combine(app.Root, $"proxy-list-downloads-{Guid.NewGuid():N}")).FullName;
        await using var other = await app.StartOtherAsync(
            settings =>
            {
                settings.Proxy = new ProxySettings { IsEnabled = true, UseList = true, ProxyList = $"{first}\n{second}" };
                settings.DownloadFolder = downloads;
            },
            new Dictionary<string, string?> { ["FAKE_YTDLP_BLOCK_PROXY_FILE"] = blockedProxyFile });
        await other.RunAsync("open", "queue");
        await other.RunAsync("click", "#AddUrlButton");
        await other.RunAsync("type", "textbox:URL", url);
        await other.RunAsync("click", "button:Add");
        await other.RunAsync("click", "Start queue", "--no-wait");
        await AppFixture.EventuallyAsync(async () =>
        {
            var rows = await other.RunAsync("rows", "#QueueItemsControl");
            return rows.Split('\n').Any(row => row.Contains("cycle0001") && row.Contains("Complete"));
        }, "the queued download completes through the second proxy");

        var invocations = (await app.ReadYtDlpLogAsync()).Where(line => line.Contains("cycle0001") && line.Contains("--proxy")).ToList();
        invocations.Should().Contain(line => line.Contains(first));
        invocations.Should().Contain(line => line.Contains(second));
        (await other.RunAsync("text")).Should().NotContain("secret", "proxy passwords are never shown");
    }

    [Fact]
    public async Task Exit_ShouldCloseTheApplication()
    {
        await using var other = await app.StartOtherAsync();
        await other.TryRunAsync("menu", "More options", "Exit");
        await AppFixture.EventuallyAsync(async () => (await other.TryRunAsync("status")).Code == 2, "it is closed");
    }

    [Fact]
    public async Task Clipboard_ShouldOfferVideosThatAreCopied()
    {
        if (AppFixture.IsVisible)
        {
            // A visible application shares the clipboard with whoever is watching
            return;
        }

        await using var other = await app.StartOtherAsync(settings =>
        {
            settings.ClipboardMonitor.Enabled = true;
            settings.ClipboardMonitor.ContinuousMonitoring = true;
            settings.ClipboardMonitor.PollingIntervalSeconds = 1;
            settings.ClipboardMonitor.NotificationTimeoutSeconds = 0;
        });

        await other.RunAsync("clipboard", "https://www.youtube.com/watch?v=dQw4w9WgXcQ");
        await other.RunAsync("wait", "button:Add to Queue", "--timeout", "30");
        await other.RunAsync("click", "button:Add to Queue");
        await other.RunAsync("open", "queue");
        await other.RunAsync("wait", "#QueueItemsControl", "--value", "dQw4w9WgXcQ", "--timeout", "30");

        await other.RunAsync("clipboard", "https://www.youtube.com/watch?v=aaaaaaaaaaa");
        await other.RunAsync("wait", "button:Add to Queue", "--timeout", "30");
        await other.RunAsync("click", "button:Dismiss");
        await other.RunAsync("wait", "button:Add to Queue", "--gone");
    }

    [Fact]
    public async Task Clipboard_ShouldOfferACopiedVideo_WhenTheAppComesToTheFront()
    {
        if (AppFixture.IsVisible)
            return;

        // Watched, but not all the time
        await using var other = await app.StartOtherAsync(settings =>
        {
            settings.ClipboardMonitor.Enabled = true;
            settings.ClipboardMonitor.ContinuousMonitoring = false;
            settings.ClipboardMonitor.NotificationTimeoutSeconds = 0;
        });

        await other.RunAsync("clipboard", "https://www.youtube.com/watch?v=dQw4w9WgXcQ");
        await other.RunAsync("open", "subscriptions");
        await other.RunAsync("click", "Import from Tartube");
        await other.RunAsync("close", "Import from Tartube");
        await other.RunAsync("wait", "button:Add to Queue", "--timeout", "30");
    }

    [Fact]
    public async Task Clipboard_ShouldOnlyBeReadWhenAddDownloadIsOpened()
    {
        if (AppFixture.IsVisible)
            return;

        await using var other = await app.StartOtherAsync();
        await other.RunAsync("clipboard", "https://www.youtube.com/watch?v=onlyopen001");
        // The window comes to the front again: nothing is offered or looked up
        await other.RunAsync("open", "subscriptions");
        await other.RunAsync("click", "Import from Tartube");
        await other.RunAsync("close", "Import from Tartube");
        await Task.Delay(TimeSpan.FromSeconds(3));
        (await other.RunAsync("text")).Should().NotContain("Add to Queue");
        (await app.ReadYtDlpLogAsync()).Should().NotContain(line => line.Contains("onlyopen001"));

        await other.RunAsync("click", "Add Download");
        await other.RunAsync("wait", "#AddDownloadPreviewTitle", "--value", "Fake video onlyopen001", "--timeout", "30");
        (await other.RunAsync("get", "textbox:URL")).Should().Contain("onlyopen001");

        await other.RunAsync("fill", "textbox:URL=https://www.youtube.com/watch?v=another0001");
        await other.RunAsync("wait", "#AddDownloadPreviewTitle", "--gone");
        await other.RunAsync("click", "button:Cancel");
    }

    [Fact]
    public async Task NewInstallation_ShouldWelcomeAndWork()
    {
        await using var other = await app.StartOtherAsync(settings => settings.HasShownWelcomeScreen = false);
        (await other.RunAsync("windows")).Should().Contain("Welcome");
        await other.RunAsync("click", "button:Skip");
        await other.RunAsync("wait", "#VideoListBox");
        await other.RunAsync("click", "button:Queue");
        await other.RunAsync("click", "button:Subscriptions");
        await other.RunAsync("wait", "+ Add");
    }

    [Fact]
    public async Task NewInstallation_GetStarted_ShouldOpenDownloadSettings()
    {
        await using var other = await app.StartOtherAsync(settings => settings.HasShownWelcomeScreen = false);
        (await other.RunAsync("windows")).Should().Contain("Welcome");

        // "Open download settings" is ticked by default
        await other.RunAsync("click", "button:Get Started");
        await other.RunAsync("wait", "Downloads at the same time");
        (await other.RunAsync("windows")).Should().NotContain("Welcome");
    }
}
