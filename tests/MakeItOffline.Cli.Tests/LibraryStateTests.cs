using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// New, watch later and bookmarks in the Library, its system views, and Tartube marks kept on import.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class LibraryStateTests(AppFixture app) : IAsyncLifetime
{
    private const string List = "#VideoListBox";

    public async Task InitializeAsync()
    {
        await ClearMarksAsync();
        await app.RunAsync("home");
        await app.RunAsync("open", "library");
        await app.RunAsync("vm", "run", "Library.ClearChannelFilter");
        await app.RunAsync("set", "Show", "All Videos");
        await app.RunAsync("set", "Sort by", "Title");
        await app.RunAsync("set", "Toggle sort direction (Ascending/Descending)", "off");
        await app.RunAsync("set", "Per page", "25");
        await app.RunAsync("clear", "Search videos...");
        await app.RunAsync("click", "Refresh library");
        await WaitForFirstAsync("A seeded video 01");
    }

    public async Task DisposeAsync()
    {
        await ClearMarksAsync();
        await app.RunAsync("set", "Show", "All Videos");
    }

    /// <summary>Every test starts and ends with no new, watch-later or bookmarked video, and nothing watched.</summary>
    private async Task ClearMarksAsync()
    {
        await using var context = app.OpenDatabase();
        await context.Videos.ExecuteUpdateAsync(set => set
            .SetProperty(v => v.IsNew, false)
            .SetProperty(v => v.NewSince, (DateTime?)null)
            .SetProperty(v => v.IsWatchLater, false)
            .SetProperty(v => v.WatchLaterSince, (DateTime?)null)
            .SetProperty(v => v.IsBookmarked, false)
            .SetProperty(v => v.BookmarkedAt, (DateTime?)null));
        context.WatchHistories.RemoveRange(context.WatchHistories);
        await context.SaveChangesAsync();
    }

    private async Task WaitForFirstAsync(string title)
    {
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)).FirstOrDefault()?.Contains(title) == true,
            $"{title} is the first video");
    }

    private async Task MarkAsync(string title, Action<MakeItOffline.Avalonia.Models.Data.Video> mark)
    {
        await using var context = app.OpenDatabase();
        mark(context.Videos.Single(v => v.Title == title));
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task SystemView_ShouldSetShowAndCount()
    {
        await MarkAsync("A seeded video 07", v => { v.IsWatchLater = true; v.WatchLaterSince = DateTime.UtcNow.AddDays(-1); });
        await MarkAsync("A seeded video 08", v => { v.IsWatchLater = true; v.WatchLaterSince = DateTime.UtcNow.AddDays(-2); });
        await app.RunAsync("click", "Refresh library");
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("text", "button:Watch later view")).Contains('2'),
            "the watch later view counts two videos");

        await app.RunAsync("click", "button:Watch later view");

        (await app.RunAsync("get", "Show")).Should().Be("Watch later");
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)) is [var first, var second]
                        && first.Contains("A seeded video 08") && second.Contains("A seeded video 07"),
            "the oldest added comes first",
            explain: async () => string.Join(" / ", await app.RowsAsync(List)));

        // The view strip stays within the source selected in the sidebar.
        await app.RunAsync("select", "item:Seeded channel");
        await app.RunAsync("click", "button:All videos view");
        (await app.RunAsync("get", "Show")).Should().Be("All Videos");
        await WaitForFirstAsync("A seeded video 21");
        await using var context = app.OpenDatabase();
        var channelId = context.Channels.Single(c => c.Name == "Seeded channel").Id;
        var count = context.Videos.Count(v => v.ChannelId == channelId);
        (await app.RunAsync("text", "button:All videos view")).Should().Contain(count.ToString());
        await app.RunAsync("click", "button:All Videos");
        await WaitForFirstAsync("A seeded video 01");
        (await app.RunAsync("text", "button:All videos view")).Should().Contain(context.Videos.Count().ToString());
    }

    [Fact]
    public async Task WatchLaterAndBookmark_ShouldBeSetFromTheMenuAndListed()
    {
        await app.RunAsync("menu", $"{List} >> row:A seeded video 03", "Add to watch later");
        await app.RunAsync("menu", $"{List} >> row:A seeded video 04", "Bookmark");
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("Bookmarked \"A seeded video 04\""),
            "the result is shown");

        await app.RunAsync("set", "Show", "Watch later");
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)) is [var only] && only.Contains("A seeded video 03"),
            "only the watch-later video is shown");
        await app.RunAsync("set", "Show", "Bookmarks");
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)) is [var only] && only.Contains("A seeded video 04"),
            "only the bookmarked video is shown");

        await using (var context = app.OpenDatabase())
        {
            var later = context.Videos.Single(v => v.Title == "A seeded video 03");
            later.IsWatchLater.Should().BeTrue();
            later.Status.Should().Be(MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete, "watch later leaves the download status alone");
            context.Videos.Single(v => v.Title == "A seeded video 04").Status.Should().Be(MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete);
        }

        // Watching takes it out of watch later; the bookmark stays
        await app.RunAsync("set", "Show", "All Videos");
        await app.RunAsync("menu", $"{List} >> row:A seeded video 03", "Mark as watched");
        await app.RunAsync("menu", $"{List} >> row:A seeded video 04", "Mark as watched");
        await AppFixture.EventuallyAsync(async () =>
        {
            await using var context = app.OpenDatabase();
            return context.WatchHistories.Count(w => w.IsWatched) == 2;
        }, "both are watched");
        await app.RunAsync("set", "Show", "Watch later");
        await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == 0, "watch later is empty");
        await app.RunAsync("set", "Show", "Bookmarks");
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)) is [var only] && only.Contains("A seeded video 04"),
            "the bookmark stays");

        await app.RunAsync("menu", $"{List} >> row:A seeded video 04", "Remove bookmark");
        await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == 0, "no bookmark is left");
    }

    [Fact]
    public async Task Selection_ShouldGetMarksFromTheToolbar()
    {
        await app.RunAsync("type", "Search videos...", "A seeded video 1");
        await WaitForFirstAsync("A seeded video 10");
        await app.RunAsync("click", "toggle:Select");
        try
        {
            await app.RunAsync("click", $"{List} >> row:1 >> checkbox:*");
            await app.RunAsync("click", $"{List} >> row:2 >> checkbox:*");
            await app.RunAsync("click", "button:More marks…");
            await app.RunAsync("click", "menuitem:Add to watch later");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("Added 2 videos to watch later"),
                "the result is shown");

            await using var context = app.OpenDatabase();
            context.Videos.Count(v => v.IsWatchLater).Should().Be(2);
        }
        finally
        {
            await app.RunAsync("click", "toggle:Cancel");
        }
    }

    [Fact]
    public async Task FinishedDownload_ShouldBeNewUntilWatched()
    {
        // A video no other test searches for, put back as it was afterwards. The download may rename it.
        const string title = "A seeded video 37";
        const string id = "seed0000037";
        try
        {
            await app.RunAsync("type", "Search videos...", title);
            await WaitForFirstAsync(title);
            await app.RunAsync("click", $"{List} >> row:1 >> Add to download queue");
            await AppFixture.EventuallyAsync(async () =>
            {
                await using var context = app.OpenDatabase();
                return context.Videos.Any(v => v.Url.EndsWith(id) && v.IsNew);
            }, "the finished download is new", seconds: 60);

            await app.RunAsync("clear", "Search videos...");
            await app.RunAsync("click", "button:New view");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)) is [var only] && (only.Contains(title) || only.Contains(id)) && only.Contains("New"),
                "the New view shows it, marked new",
                explain: async () => string.Join(" / ", await app.RowsAsync(List)));

            await app.RunAsync("menu", $"{List} >> row:1", "Mark as watched");
            await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == 0, "watching ends new");
        }
        finally
        {
            await using var context = app.OpenDatabase();
            var video = context.Videos.Single(v => v.Url.EndsWith(id));
            video.Title = title;
            if (video.FilePath is { } file && file.StartsWith(app.Downloads, StringComparison.OrdinalIgnoreCase))
                File.Delete(file);
            video.FilePath = null;
            video.FileSizeBytes = null;
            video.DownloadedAt = null;
            video.Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued;
            await context.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task MarkAllNotNew_ShouldClearTheView()
    {
        // Videos of the seeded channel
        await MarkAsync("A seeded video 21", v => { v.IsNew = true; v.NewSince = DateTime.UtcNow; });
        await MarkAsync("A seeded video 22", v => { v.IsNew = true; v.NewSince = DateTime.UtcNow; });
        await app.RunAsync("click", "Refresh library");

        await app.RunAsync("set", "Show", "New");
        await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == 2, "two new videos");
        (await app.RunAsync("text", "item:Seeded channel")).Should().Contain("2", "the channel shows its new videos");

        await app.RunAsync("click", "button:Mark all as not new");

        await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == 0, "nothing is new");
        (await app.RunAsync("text", "#LibraryActionResult")).Should().Contain("Marked 2 videos as not new");
        await using var context = app.OpenDatabase();
        context.Videos.Count(v => v.IsNew).Should().Be(0);
    }

    [Fact]
    public async Task Import_ShouldKeepTartubeMarks()
    {
        var file = await Workflows.WriteTartubeExportAsync(app, "marks", "fav_flag", "bookmark_flag", "waiting_flag", "archive_flag", "new_flag");
        try
        {
            await app.RunAsync("click", "Import from Tartube");
            await app.RunAsync("pick", file);
            await app.RunAsync("click", "button:Browse...");
            await app.RunAsync("click", "button:Next →");
            await app.RunAsync("wait", "button:Start Import", "--enabled", "--timeout", "30");
            (await app.RunAsync("get", "Import favourites, bookmarks, watch-later and archive marks")).Should().Be("on");
            (await app.RunAsync("text")).Should().Contain("1 favourite, 1 bookmark, 1 watch later, 1 archived, 1 new");
            await app.RunAsync("click", "button:Start Import", "--timeout", "60");
            await app.RunAsync("wait", "text:Import Successful", "--timeout", "60");
            (await app.RunAsync("text")).Should().Contain("Marked videos:").And.Contain("1 favourite, 1 bookmark, 1 watch later, 1 archived, 1 new");
            await app.RunAsync("click", "button:Close");

            await using (var context = app.OpenDatabase())
            {
                context.Videos.Single(v => v.Title == "Video of marks fav_flag").IsFavorite.Should().BeTrue();
                context.Videos.Single(v => v.Title == "Video of marks bookmark_flag").IsBookmarked.Should().BeTrue();
                context.Videos.Single(v => v.Title == "Video of marks waiting_flag").IsWatchLater.Should().BeTrue();
                context.Videos.Single(v => v.Title == "Video of marks archive_flag").IsArchived.Should().BeTrue();
                context.Videos.Single(v => v.Title == "Video of marks new_flag").IsNew.Should().BeTrue();
                var plain = context.Videos.Single(v => v.Title == "Video of marks");
                plain.IsFavorite.Should().BeFalse();
                plain.IsWatchLater.Should().BeFalse();
                context.Videos.Single(v => v.Title == "Video of marks waiting_flag").Status.Should().Be(plain.Status, "waiting is not a download");
            }

            await app.RunAsync("open", "library");
            await app.RunAsync("click", "Refresh library");
            await app.RunAsync("set", "Show", "Favorites");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)).Any(r => r.Contains("Video of marks fav_flag")),
                "the favourite is listed");
            await app.RunAsync("set", "Show", "Watch later");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)) is [var only] && only.Contains("Video of marks waiting_flag"),
                "the waiting video is in watch later");
        }
        finally
        {
            await Workflows.RestoreDownloadFolderAsync(app);
            await app.ForgetChannelAsync("Channel of marks");
        }
    }
}
