using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Cli.Tests;

[Collection(AppCollection.Name)]
public sealed class LibraryTests(AppFixture app) : IAsyncLifetime
{
    private const string List = "#VideoListBox";

    /// <summary>Copied over a link a test left: the app offers to download one, over the list the next test uses.</summary>
    private const string NoLink = "no link";

    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
        await app.RunAsync("open", "library");
        await app.RunAsync("vm", "run", "Library.ClearChannelFilter");
        await app.RunAsync("vm", "set", "Library.IncludeSubfolders", "true");
        await app.RunAsync("set", "Show", "All Videos");
        await app.RunAsync("set", "Sort by", "Title");
        await app.RunAsync("set", "Toggle sort direction (Ascending/Descending)", "off");
        await app.RunAsync("set", "Per page", "25");
        await app.RunAsync("clear", "Search videos...");
        await app.RunAsync("vm", "run", "Library.GoToPage", "1");
        await WaitForFirstAsync("A seeded video 01");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task WaitForFirstAsync(string title)
    {
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)).FirstOrDefault()?.Contains(title) == true,
            $"{title} is the first video");
    }

    private async Task WaitForCountAsync(int count)
    {
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("text")).Contains($"{count} videos") || (await app.RunAsync("text")).Contains($"{count}videos"),
            $"there are {count} videos",
            explain: async () => string.Join(" / ", (await app.RunAsync("text")).Split('\n').Where(l => l.Contains("videos"))));
    }

    /// <summary>The videos with the text, also inside a word, in their title, description or uploader.</summary>
    private async Task<int> CountMatchingAsync(string text)
    {
        await using var context = app.OpenDatabase();
        var videos = context.Videos.Select(v => new { v.Title, v.Description, v.Uploader }).ToList();
        return videos.Count(v => new[] { v.Title, v.Description, v.Uploader }
            .Any(field => field?.Contains(text, StringComparison.OrdinalIgnoreCase) == true));
    }

    private async Task<int> CountAsync()
    {
        await using var context = app.OpenDatabase();
        return context.Videos.Count();
    }

    [Fact]
    public async Task Search_ShouldShowOnlyMatchingVideos()
    {
        await app.RunAsync("type", "Search videos...", "A seeded video 07");
        await WaitForFirstAsync("A seeded video 07");
        (await app.RowsAsync(List)).Should().ContainSingle();

        await app.RunAsync("clear", "Search videos...");
        await WaitForFirstAsync("A seeded video 01");
    }

    [Fact]
    public async Task Search_ShouldFindPartialWordsAndPhrases()
    {
        // A word finds longer words
        await app.RunAsync("type", "Search videos...", "seed");
        await WaitForCountAsync(await CountMatchingAsync("seed"));

        // A phrase keeps its words together
        await app.RunAsync("clear", "Search videos...");
        await app.RunAsync("type", "Search videos...", "\"seeded video 07\"");
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)) is [var only] && only.Contains("A seeded video 07"), "only the phrase is found");

        // One field, and a word that leaves videos out
        await app.RunAsync("clear", "Search videos...");
        await app.RunAsync("type", "Search videos...", "uploader:even -\"video 02\"");
        await using (var context = app.OpenDatabase())
        {
            await WaitForCountAsync(context.Videos.Count(v => v.Uploader != null && v.Uploader.ToLower().Contains("even")
                                                             && !v.Title.Contains("video 02")));
        }

        await app.RunAsync("clear", "Search videos...");
        await WaitForFirstAsync("A seeded video 01");
    }

    [Fact]
    public async Task Search_ShouldSortByRelevance()
    {
        await app.RunAsync("type", "Search videos...", "seeded");
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("vm", "get", "Library.SelectedSort")).Trim() == "Relevance", "a search sorts by relevance");
        await WaitForCountAsync(await CountMatchingAsync("seeded"));
        (await app.RunAsync("get", "Sort by")).Should().Contain("Relevance");

        await app.RunAsync("clear", "Search videos...");
        (await app.RunAsync("vm", "get", "Library.SelectedSort")).Trim().Should().Be("Title", "the sort chosen before comes back");
        await WaitForFirstAsync("A seeded video 01");
    }

    [Fact]
    public async Task AdvancedFilters_ShouldNarrowTheList()
    {
        var after = DateTime.Today.AddDays(-5);
        await app.RunAsync("click", "button:Filters");
        try
        {
            await app.RunAsync("type", "textbox:Uploader", "Even uploader");
            await app.RunAsync("set", "number:Longest (minutes)", "10");
            await app.RunAsync("set", "Downloaded after", after.ToString("yyyy-MM-dd"));
            await app.RunAsync("click", "button:Apply");

            await using var context = app.OpenDatabase();
            var expected = context.Videos.Count(v => v.Uploader == "Even uploader" && v.DurationSeconds <= 600 && v.DownloadedAt >= after);
            expected.Should().BeGreaterThan(0);
            await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == expected, $"{expected} videos match");
            (await app.RowsAsync(List)).Should().OnlyContain(r => r.Contains("Even uploader"));
            (await app.RunAsync("vm", "get", "Library.Filters.ActiveCount")).Trim().Should().Be("3");
        }
        finally
        {
            await app.RunAsync("click", "button:Reset filters");
            await app.RunAsync("click", "button:Filters");
        }

        await WaitForCountAsync(await CountAsync());
    }

    [Fact]
    public async Task ResetFilters_ShouldShowAll()
    {
        await app.RunAsync("click", "button:Filters");
        await app.RunAsync("type", "textbox:Uploader", "Odd uploader");
        await app.RunAsync("set", "number:Longest (minutes)", "3");
        await app.RunAsync("click", "button:Apply");
        await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == 2, "videos 01 and 03 match");

        await app.RunAsync("click", "button:Reset filters");
        await app.RunAsync("click", "button:Filters");

        await WaitForCountAsync(await CountAsync());
        (await app.RunAsync("vm", "get", "Library.Filters.ActiveCount")).Trim().Should().Be("0");
    }

    [Fact]
    public async Task SavedSearch_ShouldReapplyFilters()
    {
        await app.RunAsync("type", "Search videos...", "seeded");
        await app.RunAsync("click", "button:Filters");
        await app.RunAsync("type", "textbox:Uploader", "Even uploader");
        await app.RunAsync("click", "button:Save search…");
        await app.RunAsync("type", "Saved search name", "Even seeded");
        await app.RunAsync("click", "#SavedSearchDialog >> button:Save");
        await app.RunAsync("wait", "button:Even seeded");
        try
        {
            await using (var context = app.OpenDatabase())
            {
                context.SavedSearches.Should().ContainSingle(s => s.Name == "Even seeded" && s.FiltersJson!.Contains("Even uploader"));
            }

            await app.RunAsync("click", "button:Reset filters");
            await app.RunAsync("clear", "Search videos...");
            await WaitForCountAsync(await CountAsync());

            await app.RunAsync("click", "button:Even seeded");

            await using (var context = app.OpenDatabase())
            {
                await WaitForCountAsync(context.Videos.Count(v => v.Uploader == "Even uploader" && v.Title.ToLower().Contains("seeded")));
            }

            (await app.RunAsync("get", "Search videos...")).Should().Contain("seeded");
            (await app.RunAsync("vm", "get", "Library.Filters.Uploader")).Should().Contain("Even uploader");
        }
        finally
        {
            await app.RunAsync("click", "button:Reset filters");
            await app.RunAsync("click", "button:Filters");
            await app.RunAsync("clear", "Search videos...");
            await app.RunAsync("menu", "button:Even seeded", "Delete");
            await app.RunAsync("wait", "button:Even seeded", "--gone");
            await app.RunAsync("vm", "set", "Library.IsOrganizerOpen", "false");
        }

        await WaitForCountAsync(await CountAsync());
    }

    [Theory]
    [InlineData("Favorites", "A seeded video 05")]
    [InlineData("Failed", "A seeded video 40")]
    public async Task Filter_ShouldShowOnlyThoseVideos(string filter, string expected)
    {
        await app.RunAsync("set", "Show", filter);

        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)).Any(r => r.Contains(expected)),
            $"{filter} shows {expected}");
        await using var context = app.OpenDatabase();
        (await app.RowsAsync(List)).Length.Should().BeLessThan(6);
    }

    [Fact]
    public async Task Filters_ShouldWorkTogether()
    {
        await app.RunAsync("set", "Show", "Downloaded");
        await app.RunAsync("type", "Search videos...", "A seeded video 1");
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)) is { Length: 2 } rows
                        && rows.Any(r => r.Contains("A seeded video 01")) && rows.Any(r => r.Contains("A seeded video 10")),
            "only the downloaded videos with a 1 in their title are shown",
            explain: async () => string.Join(" / ", await app.RowsAsync(List)));
    }

    [Theory]
    [InlineData("Downloaded")]
    [InlineData("Not Downloaded")]
    [InlineData("Complete")]
    [InlineData("Downloading")]
    [InlineData("Queued")]
    public async Task Filter_ShouldMatchTheDatabase(string filter)
    {
        await app.RunAsync("set", "Show", filter);

        int expected;
        await using (var context = app.OpenDatabase())
        {
            expected = filter switch
            {
                "Downloaded" => context.Videos.Count(v => v.FilePath != null),
                "Not Downloaded" => context.Videos.Count(v => v.FilePath == null),
                _ => context.Videos.AsEnumerable().Count(v => v.Status.ToString() == filter)
            };
        }

        await WaitForCountAsync(expected);
    }

    [Theory]
    [InlineData("Title", "A seeded video 01")]
    [InlineData("Database order", "A seeded video 01")]
    [InlineData("Date Created", "A seeded video 40")]
    [InlineData("Uploader", null)]
    [InlineData("File Size", null)]
    [InlineData("Date Downloaded", null)]
    [InlineData("Has Thumbnail", null)]
    [InlineData("Upload Date", null)]
    public async Task Sort_ShouldReorder(string sort, string? first)
    {
        await app.RunAsync("set", "Sort by", sort);
        (await app.RunAsync("get", "Sort by")).Should().Be(sort);

        if (first != null)
        {
            await WaitForFirstAsync(first);
        }
        else
        {
            await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length > 0, "videos are shown");
        }
    }

    [Fact]
    public async Task SortByDuration_ShouldPutShorterVideosFirst()
    {
        // Videos whose duration is not known come before all others
        await app.RunAsync("type", "Search videos...", "A seeded video");
        await app.RunAsync("set", "Sort by", "Duration");
        await WaitForFirstAsync("A seeded video 01");
    }

    [Fact]
    public async Task SortDirection_ShouldReverse()
    {
        await app.RunAsync("click", "Toggle sort direction (Ascending/Descending)");
        await AppFixture.EventuallyAsync(
            async () => !(await app.RowsAsync(List))[0].Contains("A seeded video 01"),
            "the order is reversed");
    }

    [Fact]
    public async Task Paging_ShouldMoveThroughThePages()
    {
        await app.RunAsync("set", "Per page", "10");
        await WaitForFirstAsync("A seeded video 01");
        (await app.RunAsync("get", "First page", "enabled")).Should().Be("no");

        await app.RunAsync("click", "Next page");
        await WaitForFirstAsync("A seeded video 1");
        await app.RunAsync("click", "Last page");
        await AppFixture.EventuallyAsync(async () => await app.RunAsync("get", "Next page", "enabled") == "no", "this is the last page");
        await app.RunAsync("click", "Previous page");
        await AppFixture.EventuallyAsync(async () => await app.RunAsync("get", "Next page", "enabled") == "yes", "there is a next page");
        await app.RunAsync("click", "First page");
        await WaitForFirstAsync("A seeded video 01");
    }

    [Fact]
    public async Task Channel_ShouldFilterUntilAllVideosIsClicked()
    {
        await app.RunAsync("select", "item:Seeded channel");
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)).Any(r => r.Contains("A seeded video 21"))
                     && (await app.RowsAsync(List)).All(r => !r.Contains("A seeded video 01")),
            "only the videos of the channel are shown");

        await app.RunAsync("click", "button:All Videos");
        await WaitForFirstAsync("A seeded video 01");
    }

    [Fact]
    public async Task RemoveChannel_ShouldAskFirstAndKeepTheChannelWhenCancelled()
    {
        await app.RunAsync("menu", "item:Seeded channel", "Remove from library…");
        (await app.RunAsync("text")).Should().Contain("Remove channel from library?").And.Contain("files stay on disk");
        await app.RunAsync("wait", "button:Remove");
        await app.RunAsync("click", "button:Cancel");
        await app.RunAsync("wait", "item:Seeded channel");
    }

    [Fact]
    public async Task ChannelDetails_ShouldCloseBackToTheLibraryWithTextToCopy()
    {
        await app.RunAsync("select", "item:Seeded channel");
        await app.RunAsync("menu", "item:Seeded channel", "Details…");
        (await app.RunAsync("text")).Should().Contain("in the library");
        (await app.RunAsync("vm", "get", "MainWindow.CurrentView")).Trim().Should().Be("Library", "the details open over the Library");

        // Every value can be selected and copied
        (await app.RunAsync("get", "#DetailsChannelName")).Should().Be("Seeded channel");
        (await app.RunAsync("get", "#DetailsChannelName", "selectable")).Should().Be("yes");
        (await app.RunAsync("get", "#DetailsChannelUrl", "selectable")).Should().Be("yes");
        (await app.RunAsync("get", "#DetailsChannelFolder", "selectable")).Should().Be("yes");
        if (!AppFixture.IsVisible)
        {
            await app.RunAsync("click", "Copy channel address");
            await AppFixture.EventuallyAsync(async () => (await app.RunAsync("clipboard")).Contains("https://www.youtube.com/@seeded"), "the address is copied");
            await app.RunAsync("clipboard", NoLink);
        }

        await app.RunAsync("click", "button:Close");
        await app.RunAsync("wait", "button:Check for Videos", "--gone");
        (await app.RunAsync("vm", "get", "MainWindow.CurrentView")).Trim().Should().Be("Library", "closing returns to where they were");
        await app.RunAsync("wait", List);
        (await app.RunAsync("get", "item:Seeded channel")).Should().Be("selected");
    }

    [Fact]
    public async Task ChannelsPanel_ShouldToggle()
    {
        await app.RunAsync("click", "Toggle channels panel");
        (await app.RunAsync("text")).Should().NotContain("Seeded channel\n");
        await app.FailAsync("get", "item:Seeded channel");
        await app.RunAsync("click", "Toggle channels panel");
        await app.RunAsync("wait", "item:Seeded channel");
    }

    [Fact]
    public async Task Gallery_ShouldShowTheSameVideos()
    {
        await app.RunAsync("click", "Toggle between list and gallery view");
        try
        {
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#GalleryScrollViewer")).Contains("A seeded video 01"),
                "the gallery shows the videos");
            await app.RunAsync("click", "#GalleryScrollViewer >> row:A seeded video 02 >> Toggle favorite");
            await AppFixture.EventuallyAsync(() => Task.FromResult(IsFavorite("A seeded video 02")), "it is a favorite");
            await app.RunAsync("click", "#GalleryScrollViewer >> row:A seeded video 02 >> Toggle favorite");
            await AppFixture.EventuallyAsync(() => Task.FromResult(!IsFavorite("A seeded video 02")), "it is no favorite");
        }
        finally
        {
            await app.RunAsync("click", "Toggle between list and gallery view");
        }
    }

    private bool IsFavorite(string title)
    {
        using var context = app.OpenDatabase();
        return context.Videos.Single(v => v.Title == title).IsFavorite;
    }

    [Fact]
    public async Task Favorite_ShouldBeRemembered()
    {
        await app.RunAsync("click", $"{List} >> row:A seeded video 01 >> Toggle favorite");
        await AppFixture.EventuallyAsync(() => Task.FromResult(IsFavorite("A seeded video 01")), "it is a favorite");
        await app.RunAsync("click", $"{List} >> row:A seeded video 01 >> Toggle favorite");
        await AppFixture.EventuallyAsync(() => Task.FromResult(!IsFavorite("A seeded video 01")), "it is no favorite");
    }

    [Fact]
    public async Task OpenInBrowserAndFolder_ShouldOpenTheRightThing()
    {
        await app.RunAsync("click", $"{List} >> row:A seeded video 03 >> Open in browser");
        (await app.RunAsync("opened")).Should().Contain("seed0000003");

        await app.RunAsync("click", $"{List} >> row:A seeded video 03 >> Open folder");
        (await app.RunAsync("opened")).Should().Contain(app.Downloads);

        // It has not been downloaded
        (await app.RunAsync("get", $"{List} >> row:A seeded video 03 >> Open folder", "enabled")).Should().Be("yes");
    }

    [Fact]
    public async Task VideoInfo_ShouldShowDetailsAndCopyTheUrl()
    {
        await app.RunAsync("click", $"{List} >> row:A seeded video 04 >> Video info");
        (await app.RunAsync("text")).Should().Contain("A seeded video 04").And.Contain("Even uploader");

        if (!AppFixture.IsVisible)
        {
            var copy = (await app.RunAsync("tree")).Split('\n').First(l => l.Contains("Copy"));
            await app.RunAsync("click", copy.Split('"')[1]);
            await AppFixture.EventuallyAsync(async () => (await app.RunAsync("clipboard")).Contains("seed0000004"), "the URL is copied");
            await app.RunAsync("clipboard", NoLink);
        }

        await app.RunAsync("click", "button:Close");
        (await app.RunAsync("windows")).Split('\n').Should().ContainSingle();
    }

    [Fact]
    public async Task Remove_ShouldAskFirst()
    {
        var before = await CountAsync();
        var row = $"{List} >> row:A seeded video 06 >> Remove from library";

        await app.RunAsync("click", row);
        await app.RunAsync("wait", "#DeleteFilesSummary", "--value", "1 file on disk");
        (await app.RunAsync("text", "#DeleteConfirmDialog")).Should().Contain("A seeded video 06").And.Contain("can't be undone")
            .And.Contain("1 file on disk");
        (await app.FailAsync("click", "Refresh library")).Should().Contain("covered by");
        await app.RunAsync("click", "button:Cancel");
        (await CountAsync()).Should().Be(before);

        await app.RunAsync("click", row);
        await app.RunAsync("click", "button:Remove from library only");
        await AppFixture.EventuallyAsync(async () => await CountAsync() == before - 1, "the video is gone");
        File.Exists(Path.Combine(app.Downloads, "A seeded video 06.mp4")).Should().BeTrue("only the entry is removed");
    }

    [Fact]
    public async Task RemoveAndDeleteFiles_ShouldDeleteOnlyThatVideosFiles()
    {
        const string title = "Zz remove with files";
        var folder = Path.Combine(app.Downloads, "RemoveWithFiles");
        Directory.CreateDirectory(folder);
        string Write(string name)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllBytes(path, new byte[1024]);
            return path;
        }

        var video = Write($"{title}.mp4");
        var own = new[] { video, Write($"{title}.info.json"), Write($"{title}.en.vtt"), Write($"{title}.jpg") };
        // Another video's files that start with the same name, and a file of the user's
        var others = new[] { Write($"{title} part 2.mp4"), Write($"{title} part 2.jpg"), Write("notes.txt") };
        await using (var context = app.OpenDatabase())
        {
            context.Videos.Add(new MakeItOffline.Avalonia.Models.Data.Video
            {
                Url = "https://www.youtube.com/watch?v=removefiles1",
                Title = title,
                FilePath = video,
                FileSizeBytes = 1024,
                Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete,
                DownloadedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        await app.RunAsync("click", "Refresh library");
        await app.RunAsync("type", "Search videos...", title);
        await WaitForFirstAsync(title);

        await app.RunAsync("click", $"{List} >> row:1 >> Remove from library");
        await app.RunAsync("wait", "#DeleteFilesSummary", "--value", "4 files on disk");
        await app.RunAsync("click", "button:Remove and delete files");

        await AppFixture.EventuallyAsync(async () =>
        {
            await using var context = app.OpenDatabase();
            return !context.Videos.Any(v => v.Title == title);
        }, "the video is gone from the library");
        await AppFixture.EventuallyAsync(() => Task.FromResult(own.All(f => !File.Exists(f))), "its files are deleted");
        others.Should().OnlyContain(f => File.Exists(f), "files of other videos and of the user stay");
        (await app.RunAsync("text", "#LibraryActionResult")).Should().Contain("4 files");
    }

    [Fact]
    public async Task Selection_ShouldActOnAllSelectedVideos()
    {
        var before = await CountAsync();
        await app.RunAsync("type", "Search videos...", "A seeded video 09");
        await WaitForFirstAsync("A seeded video 09");
        await app.RunAsync("click", "toggle:Select");

        await app.RunAsync("click", "button:Select All");
        (await app.RunAsync("text")).Should().Contain("1 selected");
        (await app.RunAsync("get", $"{List} >> row:1 >> checkbox:*")).Should().Be("on");
        await app.RunAsync("click", "button:Clear");
        (await app.RunAsync("get", $"{List} >> row:1 >> checkbox:*")).Should().Be("off");
        (await app.RunAsync("text")).Should().Contain("0 selected");
        (await app.RunAsync("get", "button:Remove selected videos", "enabled")).Should().Be("no");

        await app.RunAsync("click", $"{List} >> row:1 >> checkbox:*");
        (await app.RunAsync("text")).Should().Contain("1 selected");
        await app.RunAsync("click", "button:Re-Download");
        await app.RunAsync("click", "button:Select All");
        await app.RunAsync("click", "button:Remove selected videos");
        (await app.RunAsync("text", "#DeleteConfirmDialog")).Should().Contain("A seeded video 09");
        await app.RunAsync("click", "button:Remove from library only");
        await AppFixture.EventuallyAsync(async () => await CountAsync() == before - 1, "the selected video is gone");

        // Its download was waiting or running: it must not bring the video back
        await using (var context = app.OpenDatabase())
        {
            context.DownloadQueue.Any(q => q.Title!.Contains("A seeded video 09")).Should().BeFalse();
        }

        await Task.Delay(TimeSpan.FromSeconds(3));
        (await CountAsync()).Should().Be(before - 1, "the removed video stays removed");

        await app.RunAsync("click", "toggle:Cancel");
        (await app.RunAsync("text")).Should().NotContain("selected");
    }

    [Fact]
    public async Task AddToQueue_ShouldDownloadTheVideo()
    {
        await app.RunAsync("type", "Search videos...", "A seeded video 15");
        await WaitForFirstAsync("A seeded video 15");
        await app.RunAsync("click", $"{List} >> row:1 >> Add to download queue");

        await app.RunAsync("open", "queue");
        await app.RunAsync("wait", "#QueueItemsControl", "--value", "seed0000015");
    }

    [Fact]
    public async Task Refresh_ShouldShowWhatChanged()
    {
        await using (var context = app.OpenDatabase())
        {
            context.Videos.Single(v => v.Title == "A seeded video 02").Uploader = "Changed uploader";
            await context.SaveChangesAsync();
        }

        await app.RunAsync("click", "Refresh library");
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)).Any(r => r.Contains("Changed uploader")),
            "the change is shown");
    }

    [Fact]
    public async Task ScanFiles_ShouldOpenTheScanner()
    {
        await app.RunAsync("click", "button:Tools");
        await app.RunAsync("click", "menuitem:Scan Files");
        (await app.RunAsync("windows")).Should().Contain("Scan for Video Files");
        await app.RunAsync("click", "button:Close");
    }

    [Fact]
    public async Task ChannelAndShow_ShouldCombine()
    {
        await app.RunAsync("set", "Show", "Failed");
        await app.RunAsync("click", "item:Seeded channel");
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)) is [var only] && only.Contains("A seeded video 40"),
            "only the failed video of the channel is shown");
        (await app.RunAsync("get", "Show")).Should().Be("Failed", "choosing a channel keeps what is shown");

        await app.RunAsync("click", "button:All Videos");
        (await app.RunAsync("get", "Show")).Should().Be("Failed");
    }

    private async Task<int?> FolderIdAsync(string name)
    {
        await using var context = app.OpenDatabase();
        return context.Folders.Where(f => f.Name == name).Select(f => (int?)f.Id).FirstOrDefault();
    }

    private async Task DeleteFoldersAsync(params string[] names)
    {
        await using var context = app.OpenDatabase();
        foreach (var video in context.Videos.Where(v => v.FolderId != null && names.Contains(v.Folder!.Name)))
        {
            video.FolderId = null;
        }

        context.Folders.RemoveRange(context.Folders.Where(f => names.Contains(f.Name)));
        await context.SaveChangesAsync();
        await app.RunAsync("vm", "run", "FolderTree.LoadFolders");
    }

    [Fact]
    public async Task LibraryDownloadOptions_ShouldSaveForOneFolderAndCancelForOneVideo()
    {
        const string name = "Options folder";
        await app.RunAsync("menu", $"{List} >> row:A seeded video 01", "Download options…");
        await app.RunAsync("wait", "#LibraryDownloadOptionsDialog >> button:Save");
        await app.RunAsync("set", "#LibraryDownloadOptionsDialog >> Profile for downloads", "Audio Only (MP3)");
        await app.RunAsync("check", "#LibraryDownloadOptionsDialog >> Don't check");
        await app.RunAsync("click", "#LibraryDownloadOptionsDialog >> button:Cancel");
        await app.RunAsync("click", "toggle:Organize");
        await app.RunAsync("click", "button:New library folder");
        await app.RunAsync("type", "Library folder name", name);
        await app.RunAsync("click", "#LibraryFolderDialog >> button:Save");
        await app.RunAsync("wait", $"treeitem:{name}");
        try
        {
            await app.RunAsync("menu", $"treeitem:{name}", "Download options…");
            await app.RunAsync("wait", "#LibraryDownloadOptionsDialog >> button:Save");
            await app.RunAsync("set", "#LibraryDownloadOptionsDialog >> Profile for downloads", "Audio Only (MP3)");
            await app.RunAsync("set", "#LibraryDownloadOptionsDialog >> VPN route", "Direct");
            await app.RunAsync("check", "#LibraryDownloadOptionsDialog >> Don't download");
            await app.RunAsync("check", "#LibraryDownloadOptionsDialog >> Always simulate");
            await app.RunAsync("click", "#LibraryDownloadOptionsDialog >> button:Save");
            await app.RunAsync("wait", "#LibraryDownloadOptionsDialog", "--gone");
            await using var context = app.OpenDatabase();
            var folder = context.Folders.Single(f => f.Name == name);
            folder.DontCheck.Should().BeFalse();
            folder.DontDownload.Should().BeTrue();
            folder.AlwaysSimulate.Should().BeTrue();
            folder.VpnRoute.Should().Be("Direct");
            folder.DownloadProfileId.Should().Be(context.DownloadProfiles.Single(p => p.Name == "Audio Only (MP3)").Id);
        }
        finally
        {
            await DeleteFoldersAsync(name);
            await app.RunAsync("click", "toggle:Organize");
        }
    }

    [Fact]
    public async Task LibraryFolders_ShouldBeCreatedRenamedAndDeleted()
    {
        await app.RunAsync("click", "toggle:Organize");
        (await app.RunAsync("get", "button:Library folders", "tooltip")).Should().Contain("Files on disk are not moved");

        await app.RunAsync("click", "button:New library folder");
        (await app.RunAsync("text", "#LibraryFolderDialog")).Should().Contain("New library folder").And.Contain("Files on disk are not moved");
        await app.RunAsync("click", "#LibraryFolderDialog >> button:Save");
        (await app.RunAsync("text", "#LibraryFolderDialog")).Should().Contain("Folder name is required");
        await app.RunAsync("type", "Library folder name", "Lectures");
        await app.RunAsync("click", "#LibraryFolderDialog >> button:Save");
        await app.RunAsync("wait", "treeitem:Lectures");
        var lectures = await FolderIdAsync("Lectures");
        lectures.Should().NotBeNull();

        // A subfolder, then the same name next to it is refused
        await app.RunAsync("menu", "treeitem:Lectures", "New subfolder…");
        await app.RunAsync("type", "Library folder name", "Physics");
        await app.RunAsync("click", "#LibraryFolderDialog >> button:Save");
        await AppFixture.EventuallyAsync(async () => (await FolderIdAsync("Physics")) != null, "the subfolder is made");
        await app.RunAsync("menu", "treeitem:Lectures", "New subfolder…");
        await app.RunAsync("type", "Library folder name", "physics");
        await app.RunAsync("click", "#LibraryFolderDialog >> button:Save");
        (await app.RunAsync("text", "#LibraryFolderDialog")).Should().Contain("already exists");
        await app.RunAsync("click", "#LibraryFolderDialog >> button:Cancel");

        // Rename: the name really changes
        await app.RunAsync("menu", "treeitem:Lectures", "Rename…");
        (await app.RunAsync("get", "Library folder name")).Should().Be("Lectures");
        await app.RunAsync("type", "Library folder name", "Talks");
        await app.RunAsync("click", "#LibraryFolderDialog >> button:Save");
        await app.RunAsync("wait", "treeitem:Talks");
        await using (var context = app.OpenDatabase())
        {
            context.Folders.Single(f => f.Id == lectures).Name.Should().Be("Talks");
        }

        // Deleting the subfolder puts its video in the parent; the video and its file stay
        var video = await app.SeedLibraryFolderVideoAsync("A seeded video 08", "Physics");
        await app.RunAsync("menu", "treeitem:Physics", "Delete…");
        (await app.RunAsync("text", "#DeleteLibraryFolderDialog")).Should().Contain("files stay on disk").And.Contain("Put its videos in \"Talks\"");
        await app.RunAsync("click", "#DeleteLibraryFolderDialog >> button:Cancel");
        await app.RunAsync("wait", "treeitem:Physics");
        await app.RunAsync("menu", "treeitem:Physics", "Delete…");
        await app.RunAsync("check", "Put its videos in the parent folder");
        await app.RunAsync("click", "button:Delete library folder");
        await app.RunAsync("wait", "treeitem:Physics", "--gone");
        await using (var context = app.OpenDatabase())
        {
            context.Videos.Single(v => v.Id == video).FolderId.Should().Be(lectures);
        }

        await app.RunAsync("menu", "treeitem:Talks", "Delete…");
        await app.RunAsync("click", "button:Delete library folder");
        await app.RunAsync("wait", "treeitem:Talks", "--gone");
        await using (var context = app.OpenDatabase())
        {
            context.Folders.Should().NotContain(f => f.Name == "Talks" || f.Name == "Physics");
            context.Videos.Single(v => v.Id == video).FolderId.Should().BeNull("a top folder's videos go to no library folder");
        }

        File.Exists(Path.Combine(app.Downloads, "A seeded video 08.mp4")).Should().BeTrue("library folders never touch files");
        await app.RunAsync("vm", "set", "Library.IsOrganizerOpen", "false");
    }

    [Fact]
    public async Task LibraryFolder_ShouldShowOnlyItsVideos()
    {
        await app.SeedLibraryFolderVideoAsync("A seeded video 05", "Shown folder");
        await app.SeedLibraryFolderVideoAsync("A seeded video 12", "Shown subfolder", parent: "Shown folder");
        await app.RunAsync("vm", "run", "FolderTree.LoadFolders");
        await app.RunAsync("vm", "set", "Library.IsLibraryFoldersSectionOpen", "true");
        try
        {
            await app.RunAsync("click", "treeitem:Shown folder");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)) is [var first, var second]
                            && first.Contains("A seeded video 05") && second.Contains("A seeded video 12"),
                "the folder shows its videos and those of its subfolder");
            (await app.RunAsync("text")).Should().Contain("2 videos");

            await app.RunAsync("uncheck", "Include subfolders");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)) is [var only] && only.Contains("A seeded video 05"),
                "only its own video is shown");

            await app.RunAsync("check", "Include subfolders");
            await app.RunAsync("set", "Show", "Not Downloaded");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)) is [var only] && only.Contains("A seeded video 12"),
                "the folder combines with Show");

            await app.RunAsync("click", "button:All Videos");
            await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length > 2, "all videos are shown again");
        }
        finally
        {
            await app.RunAsync("vm", "set", "Library.IsOrganizerOpen", "false");
            await DeleteFoldersAsync("Shown subfolder", "Shown folder");
        }
    }

    [Fact]
    public async Task AddToLibraryFolder_ShouldMoveSelectedVideos()
    {
        await app.SeedLibraryFolderVideoAsync(null, "Picked folder");
        await app.RunAsync("vm", "run", "FolderTree.LoadFolders");
        try
        {
            await app.RunAsync("type", "Search videos...", "A seeded video 2");
            await WaitForFirstAsync("A seeded video 20");
            await app.RunAsync("click", "toggle:Select");
            await app.RunAsync("click", $"{List} >> row:1 >> checkbox:*");
            await app.RunAsync("click", $"{List} >> row:2 >> checkbox:*");
            await app.RunAsync("click", "button:Add to library folder…");
            (await app.RunAsync("text", "#LibraryFolderPicker")).Should().Contain("Add 2 videos to").And.Contain("Files on disk are not moved");
            (await app.RunAsync("get", "#LibraryFolderPicker >> button:Add", "enabled")).Should().Be("no");
            await app.RunAsync("click", "#LibraryFolderPicker >> treeitem:Picked folder");
            await app.RunAsync("click", "#LibraryFolderPicker >> button:Add");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("Added 2 videos"),
                "the result is shown");
            (await app.RunAsync("text", "#LibraryActionResult")).Should().Contain("Files on disk were not moved");
            await app.RunAsync("click", "toggle:Cancel");

            // One more video, from its menu
            await app.RunAsync("menu", $"{List} >> row:A seeded video 23", "Add to library folder…");
            await app.RunAsync("click", "#LibraryFolderPicker >> treeitem:Picked folder");
            await app.RunAsync("click", "#LibraryFolderPicker >> button:Add");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("Added 1 video"),
                "the result is shown");
            await app.RunAsync("click", "button:Dismiss");

            await app.RunAsync("clear", "Search videos...");
            await app.RunAsync("vm", "set", "Library.IsLibraryFoldersSectionOpen", "true");
            await app.RunAsync("click", "treeitem:Picked folder");
            await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == 3, "the folder shows the three videos");
            (await app.RunAsync("text", "treeitem:Picked folder")).Should().Contain("3");

            await app.RunAsync("menu", $"{List} >> row:A seeded video 23", "Remove from library folder");
            await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == 2, "the video left the folder");

            await using var context = app.OpenDatabase();
            context.Videos.Count(v => v.Folder!.Name == "Picked folder").Should().Be(2);
            context.Videos.Single(v => v.Title == "A seeded video 23").FolderId.Should().BeNull();
        }
        finally
        {
            await app.RunAsync("vm", "set", "Library.IsOrganizerOpen", "false");
            await DeleteFoldersAsync("Picked folder");
        }
    }

    [Fact]
    public async Task MoveToChannelOrPlaylist_ShouldMoveFromTheMenuAndByDragging()
    {
        await using (var context = app.OpenDatabase())
        {
            context.Channels.Add(new Channel { Url = "https://www.youtube.com/@movetarget", Name = "Move target" });
            context.Playlists.Add(new Playlist { Url = "https://www.youtube.com/playlist?list=movetarget", Name = "Move list" });
            await context.SaveChangesAsync();
        }

        int? before = null;
        try
        {
            await using (var context = app.OpenDatabase())
                before = context.Videos.Single(v => v.Title == "A seeded video 21").ChannelId;
            await app.RunAsync("type", "Search videos...", "A seeded video 2");
            await WaitForFirstAsync("A seeded video 20");

            await app.RunAsync("menu", $"{List} >> row:A seeded video 21", "Move to channel or playlist…");
            (await app.RunAsync("get", "#MoveToSourceDialog >> button:Move", "enabled")).Should().Be("no", "nothing is picked");
            await app.RunAsync("type", "Find a channel or playlist", "move target");
            await AppFixture.EventuallyAsync(async () => (await app.RowsAsync("#MoveTargetList")).Length == 1, "only the channel is found");
            await app.RunAsync("click", "#MoveTargetList >> row:1");
            (await app.RunAsync("text", "#MoveToSourceDialog")).Should().Contain("leave the channel");
            await app.RunAsync("click", "#MoveToSourceDialog >> button:Move");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("Moved to Move target: 1"), "the result is shown");
            await app.RunAsync("click", "button:Dismiss");

            // Dropped on the playlist in the sidebar: asks with it picked
            await app.RunAsync("vm", "run", "Library.Refresh");
            await app.RunAsync("wait", "#LibrariesListBox >> row:Move list");
            await app.RunAsync("drag", $"{List} >> row:A seeded video 22", "#LibrariesListBox >> row:Move list");
            await app.RunAsync("wait", "#MoveToSourceDialog >> button:Move", "--enabled");
            (await app.RunAsync("text", "#MoveToSourceDialog")).Should().Contain("added to this playlist");
            await app.RunAsync("click", "#MoveToSourceDialog >> button:Move");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("Moved to Move list: 1"), "the result is shown");
            await app.RunAsync("click", "button:Dismiss");

            await using var after = app.OpenDatabase();
            after.Channels.Single(c => c.Name == "Move target").Id.Should().Be(after.Videos.Single(v => v.Title == "A seeded video 21").ChannelId);
            after.PlaylistVideos.Single(p => p.Playlist.Name == "Move list").AddedByHand.Should().BeTrue();
        }
        finally
        {
            await app.RunAsync("vm", "set", "Library.IsMoveToSourceOpen", "false");
            await app.RunAsync("clear", "Search videos...");
            await using (var context = app.OpenDatabase())
            {
                await context.Videos.Where(v => v.Title == "A seeded video 21").ExecuteUpdateAsync(s => s.SetProperty(v => v.ChannelId, before));
                await context.Channels.Where(c => c.Name == "Move target").ExecuteDeleteAsync();
                await context.Playlists.Where(p => p.Name == "Move list").ExecuteDeleteAsync();
            }

            await app.RunAsync("vm", "run", "Library.Refresh");
        }
    }

    [Fact]
    public async Task DownloadTemporarilyAndWatch_ShouldQueueTheSelectedVideos()
    {
        // Waiting, so that nothing is downloaded or played here
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("click", "Stop queue");
        await app.RunAsync("open", "library");
        await app.RunAsync("type", "Search videos...", "A seeded video 24");
        await WaitForFirstAsync("A seeded video 24");
        try
        {
            await app.RunAsync("click", "toggle:Select");
            await app.RunAsync("click", $"{List} >> row:1 >> checkbox:*");
            await app.RunAsync("click", "button:Watch…");
            await app.RunAsync("click", "menuitem:Download temporarily and watch");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("Downloads queued: 1. Each video plays when it is ready."),
                "the download is queued");
            await using var context = app.OpenDatabase();
            context.DownloadQueue.Single(q => q.Url == context.Videos.Single(v => v.Title == "A seeded video 24").Url).IsTemporary.Should().BeTrue();
        }
        finally
        {
            await app.RunAsync("vm", "set", "Library.IsSelectionMode", "false");
            await app.RunAsync("clear", "Search videos...");
            await app.RunAsync("vm", "run", "Queue.ClearAll");
            // The app is shared: other tests expect the queue to run
            await app.RunAsync("open", "queue");
            await app.RunAsync("click", "Start queue");
            await app.RunAsync("open", "library");
        }
    }

    [Fact]
    public async Task MarkWatched_ShouldShowMarkAndFilter()
    {
        await app.RunAsync("menu", $"{List} >> row:A seeded video 03", "Mark as watched");
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)).Any(r => r.Contains("A seeded video 03") && r.Contains("Watched")),
            "the row shows it is watched");
        try
        {
            await app.RunAsync("set", "Show", "Watched");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)) is [var only] && only.Contains("A seeded video 03"),
                "only the watched video is shown");

            await app.RunAsync("set", "Show", "Unwatched");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)).Length > 0 && (await app.RowsAsync(List)).All(r => !r.Contains("A seeded video 03")),
                "the watched video is not shown");

            // Several at once from the selection, and back
            await app.RunAsync("set", "Show", "All Videos");
            await app.RunAsync("type", "Search videos...", "A seeded video 0");
            await WaitForFirstAsync("A seeded video 01");
            await app.RunAsync("click", "toggle:Select");
            await app.RunAsync("click", "button:Select All");
            await app.RunAsync("click", "button:Mark as watched");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("as watched"),
                "the result is shown");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)) is { Length: > 0 } rows && rows.All(r => r.Contains("Watched")),
                "every row shown says it is watched",
                explain: async () => string.Join(" / ", await app.RowsAsync(List)));
            await app.RunAsync("click", "button:Select All");
            await app.RunAsync("click", "button:Mark as unwatched");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("as unwatched"),
                "the result is shown");
            await app.RunAsync("click", "toggle:Cancel");

            await using var context = app.OpenDatabase();
            context.WatchHistories.Count(w => w.IsWatched).Should().Be(0);
        }
        finally
        {
            await using var context = app.OpenDatabase();
            context.WatchHistories.RemoveRange(context.WatchHistories);
            await context.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task NicknamesAndMarks_ShouldFollowTheSettingsAtOnce_AndBeSaved()
    {
        const string nickname = "Zz nickname tour";
        const string siteName = "Zz name on the site tour";
        await using (var context = app.OpenDatabase())
        {
            context.Videos.Add(new MakeItOffline.Avalonia.Models.Data.Video
            {
                Url = "https://www.youtube.com/watch?v=nicknames1",
                Title = nickname,
                OriginalTitle = siteName,
                Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete,
                IsNew = true,
                IsWatchLater = true,
                IsBookmarked = true,
                IsArchived = true,
                CreatedAt = DateTime.UtcNow,
                DownloadedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        try
        {
            await app.RunAsync("click", "Refresh library");
            await app.RunAsync("type", "Search videos...", "nickname");
            await WaitForFirstAsync(nickname);
            var row = $"{List} >> row:1";
            (await app.RunAsync("text", row)).Should().Contain(nickname).And.Contain("New");

            // Chosen in Settings: they are saved, and the Library that is open follows at once
            await app.RunAsync("open", "settings", "General");
            await app.RunAsync("set", "Show nicknames", "off");
            await app.RunAsync("set", "Draw frames", "off");
            await app.RunAsync("set", "Show marks", "off");
            await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
            var saved = app.ReadSettings();
            saved.ShowNicknames.Should().BeFalse();
            saved.LibraryShowFrames.Should().BeFalse();
            saved.LibraryShowMarks.Should().BeFalse();

            await app.RunAsync("home");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)).FirstOrDefault()?.Contains(siteName) == true,
                "the list shows the name on the site");
            (await app.RunAsync("text", row)).Should().NotContain(nickname).And.NotContain("New");

            // The favourite button and the action buttons stay
            (await app.RunAsync("get", $"{row} >> Toggle favorite", "enabled")).Should().Be("yes");
            (await app.RunAsync("get", $"{row} >> Open in browser", "enabled")).Should().Be("yes");
            (await app.RunAsync("get", $"{row} >> Video info", "enabled")).Should().Be("yes");

            // The gallery too
            await app.RunAsync("click", "Toggle between list and gallery view");
            var gallery = await app.RunAsync("text", "#GalleryScrollViewer");
            gallery.Should().Contain(siteName).And.NotContain(nickname).And.NotContain("New");

            // Back on: the nickname and the marks return
            await app.RunAsync("open", "settings", "General");
            await app.RunAsync("set", "Show nicknames", "on");
            await app.RunAsync("set", "Draw frames", "on");
            await app.RunAsync("set", "Show marks", "on");
            await app.RunAsync("home");
            (await app.RunAsync("text", "#GalleryScrollViewer")).Should().Contain(nickname).And.Contain("New");
            await app.RunAsync("click", "Toggle between list and gallery view");
            (await app.RunAsync("text", row)).Should().Contain(nickname).And.Contain("New");
        }
        finally
        {
            await app.RunAsync("vm", "run", "Library.SetListViewMode");
            await app.RunAsync("clear", "Search videos...");
            await using (var context = app.OpenDatabase())
            {
                await context.Videos.Where(v => v.Title == nickname).ExecuteDeleteAsync();
            }

            await app.RunAsync("click", "Refresh library");
        }
    }

    [Fact]
    public async Task VideoInfo_ShouldShowAndClearErrorsAndWarnings()
    {
        const string title = "Failed video with warning";
        await using (var context = app.OpenDatabase())
        {
            context.Videos.Add(new Video
            {
                Url = "https://www.youtube.com/watch?v=errwarn0001",
                Title = title,
                Uploader = "Test uploader",
                Status = DownloadStatus.Failed,
                ErrorMessage = "Video unavailable",
                WarningMessage = "Some formats may be missing",
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        try
        {
            await app.RunAsync("click", "Refresh library");
            await app.RunAsync("type", "Search videos...", title);
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)).FirstOrDefault()?.Contains(title) == true,
                "the failed video is listed");

            await app.RunAsync("click", $"{List} >> row:1 >> Video info");
            await app.RunAsync("wait", "button:Clear errors and warnings");
            (await app.RunAsync("text")).Should().Contain("Video unavailable").And.Contain("Some formats may be missing");

            await app.RunAsync("click", "button:Clear errors and warnings");
            await AppFixture.EventuallyAsync(async () =>
            {
                await using var context = app.OpenDatabase();
                var saved = await context.Videos.AsNoTracking().SingleAsync(v => v.Title == title);
                return saved.ErrorMessage == null && saved.WarningMessage == null;
            }, "errors and warnings are cleared in the database");

            await app.RunAsync("click", "button:Close");
            (await app.RunAsync("windows")).Split('\n').Should().ContainSingle();
        }
        finally
        {
            if ((await app.RunAsync("windows")).Split('\n').Length > 1)
                await app.TryRunAsync("click", "button:Close");
            await app.RunAsync("clear", "Search videos...");
            await using (var context = app.OpenDatabase())
            {
                await context.Videos.Where(v => v.Title == title).ExecuteDeleteAsync();
            }

            await app.RunAsync("click", "Refresh library");
        }
    }

    [Fact]
    public async Task Playlist_ShouldShowVideosInPlaylistOrder()
    {
        const string playlistName = "Ordered parity playlist";
        await using (var context = app.OpenDatabase())
        {
            var playlist = new Playlist
            {
                Url = "https://www.youtube.com/playlist?list=PLorderparity01",
                Name = playlistName,
                IsSubscribed = true,
                CreatedAt = DateTime.UtcNow
            };
            var first = new Video { Url = "https://www.youtube.com/watch?v=plorder0001", Title = "Zeta first in playlist", Status = DownloadStatus.Complete, DownloadedAt = DateTime.UtcNow.AddDays(-3), CreatedAt = DateTime.UtcNow };
            var second = new Video { Url = "https://www.youtube.com/watch?v=plorder0002", Title = "Alpha second in playlist", Status = DownloadStatus.Complete, DownloadedAt = DateTime.UtcNow.AddDays(-1), CreatedAt = DateTime.UtcNow };
            var third = new Video { Url = "https://www.youtube.com/watch?v=plorder0003", Title = "Middle third in playlist", Status = DownloadStatus.Complete, DownloadedAt = DateTime.UtcNow.AddDays(-2), CreatedAt = DateTime.UtcNow };
            context.Playlists.Add(playlist);
            // One by one, and not in the playlist's order: neither the IDs nor the times may explain the order shown
            foreach (var video in new[] { third, first, second })
            {
                context.Videos.Add(video);
                await context.SaveChangesAsync();
            }

            context.PlaylistVideos.AddRange(
                new PlaylistVideo { PlaylistId = playlist.Id, Playlist = playlist, VideoId = first.Id, Video = first, Position = 0, AddedAt = DateTime.UtcNow },
                new PlaylistVideo { PlaylistId = playlist.Id, Playlist = playlist, VideoId = second.Id, Video = second, Position = 1, AddedAt = DateTime.UtcNow },
                new PlaylistVideo { PlaylistId = playlist.Id, Playlist = playlist, VideoId = third.Id, Video = third, Position = 2, AddedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        try
        {
            await app.RunAsync("click", "Refresh library");
            await app.RunAsync("wait", $"item:{playlistName}");
            await app.RunAsync("click", $"item:{playlistName}");
            await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == 3, "the playlist's three videos are listed");

            var rows = await app.RowsAsync(List);
            rows[0].Should().Contain("Zeta first in playlist");
            rows[1].Should().Contain("Alpha second in playlist");
            rows[2].Should().Contain("Middle third in playlist");
        }
        finally
        {
            await app.RunAsync("vm", "run", "Library.ClearChannelFilter");
            await using (var context = app.OpenDatabase())
            {
                await context.Playlists.Where(p => p.Name == playlistName).ExecuteDeleteAsync();
                await context.Videos.Where(v => v.Url.Contains("plorder000")).ExecuteDeleteAsync();
            }

            await app.RunAsync("click", "Refresh library");
        }
    }
}
