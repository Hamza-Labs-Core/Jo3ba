using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Settings > Storage: drives, Analyze, pausing downloads before a drive fills up, and auto-delete of old downloads
/// (issue plan 02, stories 10 and 12). Every file it deletes is in the test's scratch data root.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class StorageTests(AppFixture app) : IAsyncLifetime
{
    private const string Items = "#QueueItemsControl";

    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
        await app.RunAsync("open", "settings", "Library");
    }

    public async Task DisposeAsync()
    {
        await app.RunAsync("home");
    }

    private async Task<string> ScreenAsync() => await app.RunAsync("text");

    [Fact]
    public async Task Drives_ShouldListTheDriveOfTheDownloadFolder_AndAnalyzeShouldFillTheTotals()
    {
        var root = Path.GetPathRoot(app.Downloads)!;
        await app.RunAsync("click", "button:Refresh drives");
        await AppFixture.EventuallyAsync(async () => (await ScreenAsync()).Contains("used by the library"), "the drives are read");
        var screen = await ScreenAsync();
        screen.Should().Contain(root).And.Contain($"{AppFixture.FakeFreeSpaceGb}.0 GB free");

        await app.RunAsync("click", "button:Analyze");
        await AppFixture.EventuallyAsync(async () => (await ScreenAsync()).Contains("downloaded video"), "the totals are shown");
        screen = await ScreenAsync();
        screen.Should().Contain("Largest videos").And.Contain("A seeded video 10").And.Contain("No channel");
    }

    [Fact]
    public async Task DriveBelowTheLimit_ShouldPauseTheQueueWithTheDiskMessage_AndResumeAllShouldDownloadIt()
    {
        const string id = "diskfull001";
        await app.RunAsync("set", "Pause below free GB", (AppFixture.FakeFreeSpaceGb * 2).ToString());
        try
        {
            await app.RunAsync("open", "queue");
            await app.RunAsync("click", "tab:Downloads");
            await app.RunAsync("click", "Stop queue");
            await app.RunAsync("vm", "run", "Queue.ClearAll");
            await app.RunAsync("click", "#AddUrlButton");
            await app.RunAsync("type", "textbox:URL", $"https://www.youtube.com/watch?v={id}");
            await app.RunAsync("click", "button:Add");
            await app.RunAsync("click", "Start queue");

            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("rows", Items)).Split("\n").Any(l => l.Contains(id) && l.Contains("Low disk space")),
                "the download stops for disk space", explain: async () => await app.RunAsync("rows", Items));
            (await ScreenAsync()).Should().Contain("Downloads paused: low disk space").And.Contain("Not enough free space on");
            (await app.ReadYtDlpLogAsync()).Should().NotContain(l => l.Contains(id), "yt-dlp never ran for it");
            await app.RunAsync("click", "button:Dismiss");

            // Room again: Resume all checks it again and it downloads
            await app.RunAsync("open", "settings", "Library");
            await app.RunAsync("set", "Pause below free GB", "2");
            await app.RunAsync("open", "queue");
            await app.RunAsync("click", "Resume all");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("rows", Items)).Split("\n").Any(l => l.Contains(id) && l.Contains("Complete")),
                "it downloads after Resume all", seconds: 60, explain: async () => await app.RunAsync("rows", Items));
        }
        finally
        {
            await app.RunAsync("open", "settings", "Library");
            await app.RunAsync("set", "Pause below free GB", "2");
            await app.RunAsync("open", "queue");
            await app.TryRunAsync("click", "Stop queue");
            await app.TryRunAsync("vm", "run", "Queue.ClearAll");
            await app.TryRunAsync("vm", "run", "Queue.StartQueue");
        }
    }

    [Fact]
    public async Task AutoDeleteSwitch_ShouldAskFirst_CancelShouldSaveNothing_AndTurnOnShouldSaveIt()
    {
        app.ReadSettings().AutoDeleteEnabled.Should().BeFalse("auto-delete is off by default");
        try
        {
            await app.RunAsync("click", "Auto-delete old downloads");
            await app.RunAsync("wait", "button:Turn on auto-delete", "--enabled", "--timeout", "30");
            var question = await ScreenAsync();
            question.Should().Contain("permanently deleted from disk every day").And.Contain("Archived videos are never deleted")
                .And.Contain("Right now");
            await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
            app.ReadSettings().AutoDeleteEnabled.Should().BeFalse("nothing is saved while the question is open");

            await app.RunAsync("click", "button:Cancel auto-delete");
            await app.RunAsync("wait", "button:Turn on auto-delete", "--gone");
            await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
            app.ReadSettings().AutoDeleteEnabled.Should().BeFalse("Cancel leaves it off");

            await app.RunAsync("click", "Auto-delete old downloads");
            await app.RunAsync("wait", "button:Turn on auto-delete", "--enabled", "--timeout", "30");
            await app.RunAsync("click", "button:Turn on auto-delete");
            await app.RunAsync("wait", "button:Turn on auto-delete", "--gone");
            await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
            app.ReadSettings().AutoDeleteEnabled.Should().BeTrue();

            app.ReadSettings().AutoDeleteAfterDownloads.Should().BeFalse("it runs once a day unless asked for");
            await app.RunAsync("set", "Auto-delete also runs after downloads", "on");
            await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
            app.ReadSettings().AutoDeleteAfterDownloads.Should().BeTrue();
            await app.RunAsync("set", "Auto-delete also runs after downloads", "off");
        }
        finally
        {
            await TurnOffMasterAsync();
        }
    }

    private async Task TurnOffMasterAsync()
    {
        await app.RunAsync("open", "settings", "Library");
        await app.RunAsync("vm", "set", "StorageSettings.AutoDeleteSwitch", "false");
        await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
    }

    [Fact]
    public async Task AutoDelete_OfAChannel_ShouldAskForThatChannel_ThenDeleteNowRemovesOnlyItsOldFiles_AndTheLibraryCanDownloadItAgain()
    {
        // Scratch videos downloaded 400 days ago: two in a channel (one archived, never deleted), one in no channel
        var folder = Path.Combine(app.Downloads, "Auto-delete test");
        Directory.CreateDirectory(folder);
        var oldFile = Path.Combine(folder, "Old auto-delete video.mp4");
        var oldThumb = Path.Combine(folder, "Old auto-delete video.jpg");
        var archivedFile = Path.Combine(folder, "Archived auto-delete video.mp4");
        var otherFile = Path.Combine(folder, "Other auto-delete video.mp4");
        await File.WriteAllBytesAsync(oldFile, new byte[4096]);
        await File.WriteAllBytesAsync(oldThumb, new byte[64]);
        await File.WriteAllBytesAsync(archivedFile, new byte[2048]);
        await File.WriteAllBytesAsync(otherFile, new byte[1024]);
        const string channelUrl = "https://www.youtube.com/@autodeletechannel";
        const string channelName = "Auto-delete channel";
        const string oldUrl = "https://www.youtube.com/watch?v=autodel0001";
        const string archivedUrl = "https://www.youtube.com/watch?v=autodel0002";
        const string otherUrl = "https://www.youtube.com/watch?v=autodel0003";
        await using (var context = app.OpenDatabase())
        {
            var longAgo = DateTime.UtcNow.AddDays(-400);
            var channel = new Channel { Url = channelUrl, Name = channelName, IsSubscribed = true, CreatedAt = longAgo };
            Video Old(string url, string title, string file, long size) => new()
            {
                Url = url,
                Title = title,
                FilePath = file,
                FileSizeBytes = size,
                Status = DownloadStatus.Complete,
                DownloadedAt = longAgo,
                CreatedAt = longAgo
            };
            var old = Old(oldUrl, "Old auto-delete video", oldFile, 4096);
            old.Channel = channel;
            var archived = Old(archivedUrl, "Archived auto-delete video", archivedFile, 2048);
            archived.Channel = channel;
            archived.IsArchived = true;
            archived.ArchivedAt = longAgo;
            context.AddRange(channel, old, archived, Old(otherUrl, "Other auto-delete video", otherFile, 1024));
            await context.SaveChangesAsync();
        }

        try
        {
            // The channel's Auto-deleteâ€¦ in Subscriptions: it says the master switch is off; Cancel leaves it off
            await app.RunAsync("open", "subscriptions");
            await app.RunAsync("click", "tab:Channels");
            await app.RunAsync("vm", "run", "Subscriptions.Reload");
            await app.RunAsync("wait", $"row:{channelName}", "--timeout", "30");
            await app.RunAsync("menu", $"row:{channelName} >> More actions for {channelName}", "Auto-delete…");
            await app.RunAsync("wait", "Auto-delete this item");
            (await ScreenAsync()).Should().Contain("Auto-delete is off in Settings");
            await app.RunAsync("set", "Auto-delete this item", "on");
            await app.RunAsync("type", "Auto-delete days of this item", "300");
            await app.RunAsync("click", "button:Save auto-delete");
            await app.RunAsync("wait", "button:Turn on auto-delete", "--enabled", "--timeout", "30");
            var question = await ScreenAsync();
            question.Should().Contain($"Turn on auto-delete for {channelName}?").And.Contain("older than 300 days")
                .And.Contain("Right now 1 video");
            await app.RunAsync("click", "button:Cancel auto-delete");
            await app.RunAsync("wait", "text:Auto-delete was not turned on.");
            await using (var context = app.OpenDatabase())
                (await context.Channels.AsNoTracking().SingleAsync(c => c.Url == channelUrl)).AutoDelete.Should().BeFalse("Cancel saves nothing");

            await app.RunAsync("set", "Auto-delete this item", "on");
            await app.RunAsync("click", "button:Save auto-delete");
            await app.RunAsync("wait", "button:Turn on auto-delete", "--enabled", "--timeout", "30");
            await app.RunAsync("click", "button:Turn on auto-delete");
            await app.RunAsync("wait", "Auto-delete this item", "--gone");
            await AppFixture.EventuallyAsync(async () => (await app.RunAsync("text", $"row:{channelName}")).Contains("Auto-delete"),
                "the row shows auto-delete is on");
            await using (var context = app.OpenDatabase())
            {
                var channel = await context.Channels.AsNoTracking().SingleAsync(c => c.Url == channelUrl);
                (channel.AutoDelete, channel.AutoDeleteOlderThanDays).Should().Be((true, (int?)300));
            }

            // Settings: while the master switch is off, Preview lists it but Delete now deletes nothing
            await app.RunAsync("open", "settings", "Library");
            await app.RunAsync("click", "button:Preview auto-delete");
            await AppFixture.EventuallyAsync(async () => (await ScreenAsync()).Contains("1 video would be deleted"), "Preview lists one video",
                explain: ScreenAsync);
            var preview = await ScreenAsync();
            preview.Should().Contain($"Channel {channelName} (older than 300 days): 1 video").And.Contain("Old auto-delete video")
                .And.NotContain("Archived auto-delete video").And.NotContain("Other auto-delete video");
            await app.RunAsync("click", "button:Delete now");
            await app.RunAsync("wait", "text:Auto-delete is off. Turn it on first");
            File.Exists(oldFile).Should().BeTrue("nothing is deleted while auto-delete is off");

            await app.RunAsync("click", "Auto-delete old downloads");
            await app.RunAsync("wait", "button:Turn on auto-delete", "--enabled", "--timeout", "30");
            (await ScreenAsync()).Should().Contain("Right now 1 video");
            await app.RunAsync("wait", "button:Turn on auto-delete", "--enabled", "--timeout", "30");
            await app.RunAsync("click", "button:Turn on auto-delete");
            await app.RunAsync("wait", "button:Turn on auto-delete", "--gone");

            // Delete now asks first; Cancel keeps everything
            await app.RunAsync("click", "button:Delete now");
            await app.RunAsync("click", "button:Cancel delete");
            File.Exists(oldFile).Should().BeTrue();

            await app.RunAsync("click", "button:Delete now");
            await app.RunAsync("click", "button:Confirm delete");
            await AppFixture.EventuallyAsync(async () => (await ScreenAsync()).Contains("Auto-delete: 1 video"), "Delete now reports",
                explain: ScreenAsync);
            (await ScreenAsync()).Should().Contain($"Channel {channelName}, older than 300 days");
            File.Exists(oldFile).Should().BeFalse();
            File.Exists(oldThumb).Should().BeFalse("its side files go with it");
            File.Exists(archivedFile).Should().BeTrue("archived videos are never deleted");
            File.Exists(otherFile).Should().BeTrue("it is in no channel, playlist or folder with auto-delete on");

            await using (var context = app.OpenDatabase())
            {
                var row = await context.Videos.AsNoTracking().SingleAsync(v => v.Url == oldUrl);
                row.FilePath.Should().BeNull();
                row.FileRemovedAt.Should().NotBeNull();
                row.Status.Should().Be(DownloadStatus.Complete, "the next check must not find it again");
            }

            // The Library shows it as removed and can download it again
            await app.RunAsync("open", "library");
            await app.RunAsync("vm", "run", "Library.ClearChannelFilter");
            await app.RunAsync("vm", "set", "Library.IncludeSubfolders", "true");
            await app.RunAsync("set", "Show", "All Videos");
            await app.RunAsync("vm", "run", "Library.GoToPage", "1");
            await app.RunAsync("type", "Search videos...", "Old auto-delete");
            await app.RunAsync("wait", "#VideoListBox >> row:Old auto-delete video", "--timeout", "30");
            (await app.RunAsync("text", "#VideoListBox >> row:Old auto-delete video")).Should().Contain("File deleted");
            await app.RunAsync("menu", "#VideoListBox >> row:Old auto-delete video", "Download again");
            await AppFixture.EventuallyAsync(async () =>
            {
                await using var context = app.OpenDatabase();
                return await context.DownloadQueue.AnyAsync(q => q.Url == oldUrl);
            }, "Download again queues it");
        }
        finally
        {
            await TurnOffMasterAsync();
            await app.RunAsync("open", "library");
            await app.TryRunAsync("clear", "Search videos...");
            await app.RunAsync("open", "queue");
            await app.TryRunAsync("click", "Stop queue");
            await app.TryRunAsync("vm", "run", "Queue.ClearAll");
            await app.TryRunAsync("vm", "run", "Queue.StartQueue");
            await using var context = app.OpenDatabase();
            await context.Videos.Where(v => v.Url == oldUrl || v.Url == archivedUrl || v.Url == otherUrl).ExecuteDeleteAsync();
            await context.Channels.Where(c => c.Url == channelUrl).ExecuteDeleteAsync();
            await app.TryRunAsync("vm", "run", "Subscriptions.Reload");
            Directory.Delete(folder, recursive: true);
        }
    }
}
