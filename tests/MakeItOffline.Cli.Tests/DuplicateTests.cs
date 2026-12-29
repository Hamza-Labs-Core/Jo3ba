using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// The warning before adding a video that is already in the library or the queue, and Library → Find duplicates.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class DuplicateTests(AppFixture app) : IAsyncLifetime
{
    private const string Items = "#QueueItemsControl";

    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("click", "Stop queue");
        await app.RunAsync("vm", "run", "Queue.ClearAll");
    }

    public async Task DisposeAsync()
    {
        await app.RunAsync("vm", "run", "Queue.ClearAll");
        await app.TryRunAsync("vm", "run", "Queue.StartQueue");
        await app.RunAsync("home");
    }

    private async Task<string> SeedDownloadedAsync(string id, string title)
    {
        var folder = Path.Combine(app.Downloads, "Duplicates");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"{title}.mp4");
        await File.WriteAllBytesAsync(file, new byte[2048]);
        await using var context = app.OpenDatabase();
        var channel = await context.Channels.FirstAsync(c => c.Name == "Seeded channel");
        context.Videos.Add(new Video
        {
            Url = $"https://www.youtube.com/watch?v={id}",
            Title = title,
            ChannelId = channel.Id,
            FilePath = file,
            FileSizeBytes = 2048,
            Status = DownloadStatus.Complete,
            DownloadedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
        return folder;
    }

    private async Task AddUrlAsync(string url)
    {
        await app.RunAsync("click", "#AddUrlButton");
        await app.RunAsync("type", "textbox:URL", url);
        await app.RunAsync("click", "button:Add");
    }

    [Fact]
    public async Task LibraryFormats_CancellingFromGalleryShouldLeaveTheQueueAndNextDialogAlone()
    {
        const string title = "Gallery formats sample";
        const string id = "formats0012";
        await SeedDownloadedAsync(id, title);
        await app.RunAsync("open", "library");
        await app.RunAsync("click", "Toggle between list and gallery view");
        try
        {
            await app.RunAsync("fill", $"Search videos...={title}");
            await app.RunAsync("wait", $"#GalleryScrollViewer >> row:{title}");
            await app.RunAsync("menu", $"#GalleryScrollViewer >> row:{title}", "Formats and subtitles…");
            await app.RunAsync("wait", "combobox:Format for this download", "--timeout", "30");
            await app.RunAsync("check", "checkbox:Subtitles: English");
            await app.RunAsync("click", "button:Cancel");
            await app.RunAsync("click", "Add Download");
            await app.RunAsync("wait", "button:List available formats");
            await app.RunAsync("wait", "combobox:Format for this download", "--gone");
            await app.RunAsync("click", "button:Cancel");
            await using var read = app.OpenDatabase();
            (await read.DownloadQueue.AnyAsync(q => q.Url.Contains(id))).Should().BeFalse();
        }
        finally
        {
            await using var context = app.OpenDatabase();
            await context.Videos.Where(v => v.Title == title).ExecuteDeleteAsync();
            await app.RunAsync("click", "Toggle between list and gallery view");
            await app.RunAsync("home");
        }
    }

    [Fact]
    public async Task LibraryFormats_ShouldListAndKeepChoicesThroughDownloadAnyway()
    {
        const string title = "Library formats sample";
        const string id = "formats0011";
        var folder = await SeedDownloadedAsync(id, title);
        try
        {
            await app.RunAsync("open", "library");
            await app.RunAsync("fill", $"Search videos...={title}");
            await app.RunAsync("wait", "#VideoListBox", "--value", title);
            await app.RunAsync("menu", $"#VideoListBox >> row:{title}", "Formats and subtitles…");
            await app.RunAsync("wait", "combobox:Format for this download", "--timeout", "30");
            (await app.RunAsync("text")).Should().Contain("Found 3 formats and 2 subtitle languages");
            await app.RunAsync("set", "combobox:Format for this download", "1920x1080");
            await app.RunAsync("check", "checkbox:Subtitles: English");
            await app.RunAsync("check", "checkbox:Subtitles: French");
            await app.RunAsync("click", "button:Download");
            await app.RunAsync("wait", "button:Download anyway");
            await using var read = app.OpenDatabase();
            (await read.DownloadQueue.AnyAsync(q => q.Url.Contains(id))).Should().BeFalse();
            await app.RunAsync("click", "button:Download anyway");
            await app.RunAsync("wait", "button:Download anyway", "--gone");
            var queued = await read.DownloadQueue.SingleAsync(q => q.Url.Contains(id));
            queued.FormatSelector.Should().Be("137+bestaudio/137");
            queued.SubtitleLanguages.Should().Be("en,fr");
            queued.AutoSubtitles.Should().BeTrue();
            queued.SaveFolder.Should().BeNull();
            File.Exists(Path.Combine(folder, title + ".mp4")).Should().BeTrue();
        }
        finally
        {
            await using var context = app.OpenDatabase();
            await context.Videos.Where(v => v.Title == title).ExecuteDeleteAsync();
            await app.RunAsync("home");
        }
    }

    [Fact]
    public async Task AddingAVideoInTheLibrary_ShouldWarn_AndOfferDownloadAnywaySkipAndOpenFolder()
    {
        const string id = "dupewarn001";
        var folder = await SeedDownloadedAsync(id, "Duplicate warning video");

        // Another form of the same address is matched by its video ID
        await AddUrlAsync($"https://youtu.be/{id}");
        await app.RunAsync("wait", "text:Already downloaded or queued");
        var text = await app.RunAsync("text");
        text.Should().Contain("Duplicate warning video").And.Contain("Seeded channel").And.Contain(folder);
        (await app.RowsAsync(Items)).Should().NotContain(r => r.Contains(id), "nothing is queued before the user answers");

        await app.RunAsync("click", "button:Open folder of the duplicate");
        (await app.RunAsync("opened")).Should().Be(folder);

        await app.RunAsync("click", "button:Download anyway");
        await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(Items)).Any(r => r.Contains(id)), "it is queued anyway");

        // Now it is also in the queue: Skip adds nothing
        await AddUrlAsync($"https://www.youtube.com/watch?v={id}");
        await app.RunAsync("wait", "text:Already downloaded or queued");
        (await app.RunAsync("text")).Should().Contain("download queue");
        await app.RunAsync("click", "button:Skip");
        await app.RunAsync("wait", "text:Already downloaded or queued", "--gone");
        (await app.RowsAsync(Items)).Count(r => r.Contains(id)).Should().Be(1);
    }

    [Fact]
    public async Task FindDuplicates_ShouldListTheSameVideoTwice_AndRemoveOneFromTheLibrary()
    {
        await SeedDownloadedAsync("twinvideo01", "Twin video first");
        await using (var context = app.OpenDatabase())
        {
            context.Videos.Add(new Video
            {
                Url = "https://youtu.be/twinvideo01",
                Title = "Twin video second",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        await app.RunAsync("home");
        await app.RunAsync("click", "button:Tools");
        await app.RunAsync("click", "menuitem:Find Duplicates");
        await app.RunAsync("wait", "text:Twin video second", "--timeout", "30");
        (await app.RunAsync("text")).Should().Contain("Twin video first").And.Contain("Seeded channel");

        await app.RunAsync("click", "button:Remove Twin video second from the library");
        await app.RunAsync("wait", "button:Remove Twin video second from the library", "--gone");
        (await app.RunAsync("text")).Should().Contain("Removed Twin video second from the library. Its files are still on the disk.");
        await using (var context = app.OpenDatabase())
        {
            (await context.Videos.AnyAsync(v => v.Title == "Twin video second")).Should().BeFalse();
            (await context.Videos.AnyAsync(v => v.Title == "Twin video first")).Should().BeTrue();
        }

        File.Exists(Path.Combine(app.Downloads, "Duplicates", "Twin video first.mp4")).Should().BeTrue("files are only deleted when asked");
        await app.RunAsync("click", "button:Close");
        await app.RunAsync("wait", "button:Copy duplicates result", "--gone");

        await using (var context = app.OpenDatabase())
        {
            await context.Videos.Where(v => v.Title == "Twin video first").ExecuteDeleteAsync();
        }
    }
}
