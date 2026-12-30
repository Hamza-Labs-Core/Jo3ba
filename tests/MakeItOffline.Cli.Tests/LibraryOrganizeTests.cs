using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Organising the Library: dragging onto library folders, tags, collections, channels in library folders and
/// Tartube folders. None of it moves files.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class LibraryOrganizeTests(AppFixture app) : IAsyncLifetime
{
    private const string List = "#VideoListBox";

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

    private async Task ReloadFoldersAsync() => await app.RunAsync("vm", "run", "FolderTree.LoadFolders");

    private async Task<int?> FolderOfVideoAsync(string title)
    {
        await using var context = app.OpenDatabase();
        return (await context.Videos.AsNoTracking().SingleAsync(v => v.Title == title)).FolderId;
    }

    private async Task<int> CountVideosAsync()
    {
        await using var context = app.OpenDatabase();
        return await context.Videos.CountAsync();
    }

    private async Task<int> FolderIdAsync(string name)
    {
        await using var context = app.OpenDatabase();
        return (await context.Folders.AsNoTracking().SingleAsync(f => f.Name == name)).Id;
    }

    private async Task<string?> DownloadFolderOfSeededChannelAsync()
    {
        await using var context = app.OpenDatabase();
        return (await context.Channels.AsNoTracking().SingleAsync(c => c.Name == "Seeded channel")).DownloadFolder;
    }

    [Fact]
    public async Task DroppedFile_ShouldBecomeAVideoOfTheLibrary()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "Jo3baDropped" + Guid.NewGuid().ToString("N"))).FullName;
        var file = Path.Combine(folder, "A dropped talk.mp4");
        await File.WriteAllTextAsync(file, "media");
        try
        {
            await app.RunAsync("open", "queue");
            await app.RunAsync("vm", "run", "MainWindow.DropFiles", file);

            await app.RunAsync("wait", $"{List} >> row:A dropped talk", "--timeout", "30");
            (await app.RunAsync("text", "#LibraryActionResult")).Should().Contain("Files added to the library: 1.");
            await using var context = app.OpenDatabase();
            (await context.Videos.AsNoTracking().SingleAsync(v => v.Title == "A dropped talk")).FilePath.Should().Be(file);
            File.Exists(file).Should().BeTrue("it stays where it is");
        }
        finally
        {
            await using var context = app.OpenDatabase();
            await context.Videos.Where(v => v.Title == "A dropped talk").ExecuteDeleteAsync();
            await app.RunAsync("click", "button:Dismiss");
            await app.RunAsync("vm", "set", "Library.SearchQuery", "");
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task DragVideo_ShouldAddItToTheFolder()
    {
        await app.SeedLibraryFolderVideoAsync(null, "Drop folder");
        await ReloadFoldersAsync();
        await app.RunAsync("vm", "set", "Library.IsLibraryFoldersSectionOpen", "true");
        await app.RunAsync("wait", "treeitem:Drop folder");
        try
        {
            await app.RunAsync("drag", $"{List} >> row:A seeded video 03", "treeitem:Drop folder");
            // Settings → General → Confirm before moving dragged videos
            await app.RunAsync("click", "#MoveVideosDialog >> button:Move");

            await AppFixture.EventuallyAsync(
                async () => await FolderOfVideoAsync("A seeded video 03") == await FolderIdAsync("Drop folder"),
                "the dropped video is in the folder");
            (await app.RunAsync("text", "#LibraryActionResult")).Should().Contain("Added 1 video").And.Contain("Files on disk were not moved");
            File.Exists(Path.Combine(app.Downloads, "A seeded video 03.mp4")).Should().BeTrue("library folders never touch files");

            // The selection goes along when the dragged row is part of it
            await app.RunAsync("click", "button:Dismiss");
            await app.RunAsync("click", "toggle:Select");
            await app.RunAsync("click", $"{List} >> row:A seeded video 04 >> checkbox:*");
            await app.RunAsync("click", $"{List} >> row:A seeded video 06 >> checkbox:*");
            await app.RunAsync("drag", $"{List} >> row:A seeded video 06", "treeitem:Drop folder");
            await app.RunAsync("click", "#MoveVideosDialog >> button:Move");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("Added 2 videos"),
                "both selected videos were dropped",
                explain: async () => app.ReadLog("rag") + " | " + await app.RunAsync("text", "#LibraryActionResult"));
            (await FolderOfVideoAsync("A seeded video 04")).Should().Be(await FolderIdAsync("Drop folder"));
            await app.RunAsync("click", "toggle:Cancel");
        }
        finally
        {
            await app.RunAsync("vm", "set", "Library.IsOrganizerOpen", "false");
            await app.ForgetLibraryFoldersAsync("Drop folder");
            await ReloadFoldersAsync();
        }
    }

    [Fact]
    public async Task DragFolder_ShouldNestIt_AndNeverIntoItsOwnSubfolder()
    {
        await app.SeedLibraryFolderVideoAsync(null, "Drag parent");
        await app.SeedLibraryFolderVideoAsync(null, "Drag child");
        await ReloadFoldersAsync();
        await app.RunAsync("vm", "set", "Library.IsLibraryFoldersSectionOpen", "true");
        await app.RunAsync("wait", "treeitem:Drag child");
        await app.RunAsync("wait", "treeitem:Drag parent");
        try
        {
            await app.RunAsync("drag", "treeitem:Drag child", "treeitem:Drag parent");
            await AppFixture.EventuallyAsync(
                async () =>
                {
                    await using var context = app.OpenDatabase();
                    return (await context.Folders.AsNoTracking().SingleAsync(f => f.Name == "Drag child")).ParentFolderId
                           == await FolderIdAsync("Drag parent");
                },
                "the dragged folder is inside the other",
                explain: async () => app.ReadLog("rag") + " | " + await app.RunAsync("text", "#LibraryActionResult"));
            await app.RunAsync("wait", "treeitem:Drag child");

            await app.RunAsync("drag", "treeitem:Drag parent", "treeitem:Drag child");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("own subfolder"),
                "the refusal is shown");
            await using var after = app.OpenDatabase();
            (await after.Folders.AsNoTracking().SingleAsync(f => f.Name == "Drag parent")).ParentFolderId.Should().BeNull();
            await app.RunAsync("click", "button:Dismiss");
        }
        finally
        {
            await app.RunAsync("vm", "set", "Library.IsOrganizerOpen", "false");
            await app.ForgetLibraryFoldersAsync("Drag child", "Drag parent");
            await ReloadFoldersAsync();
        }
    }

    [Fact]
    public async Task TagVideo_ShouldShowChipFilterAndBeRemoved()
    {
        try
        {
            await app.RunAsync("menu", $"{List} >> row:A seeded video 05", "Tags…");
            await app.RunAsync("type", "textbox:Add tag...", "lecture");
            await app.RunAsync("press", "Enter", "textbox:Add tag...");
            await app.RunAsync("wait", "Remove tag");
            await app.RunAsync("click", "#TagEditorDialog >> button:Done");
            await app.RunAsync("wait", $"{List} >> row:A seeded video 05 >> button:lecture");

            await using (var context = app.OpenDatabase())
            {
                (await context.Videos.Include(v => v.Tags).SingleAsync(v => v.Title == "A seeded video 05")).Tags
                    .Select(t => t.Name).Should().Equal("lecture");
            }

            // Clicking the chip shows the videos with that tag
            await app.RunAsync("click", $"{List} >> row:A seeded video 05 >> button:lecture");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)) is [var only] && only.Contains("A seeded video 05"),
                "only the tagged video is shown");
            await app.RunAsync("click", "button:All Videos");
            await WaitForFirstAsync("A seeded video 01");

            await app.RunAsync("menu", $"{List} >> row:A seeded video 05", "Tags…");
            await app.RunAsync("click", "Remove tag");
            await app.RunAsync("wait", "Remove tag", "--gone");
            await app.RunAsync("click", "#TagEditorDialog >> button:Done");
            await app.RunAsync("wait", $"{List} >> row:A seeded video 05 >> button:lecture", "--gone");
            await using var after = app.OpenDatabase();
            after.Tags.Should().ContainSingle(t => t.Name == "lecture", "removing a tag from a video keeps the tag");
        }
        finally
        {
            await app.ForgetTagsAsync();
            await app.RunAsync("click", "Refresh library");
        }
    }

    [Fact]
    public async Task TagFilter_ShouldShowTaggedVideos_AndManageTagsShouldRenameAndDelete()
    {
        var videosBefore = await CountVideosAsync();
        await app.TagVideosAsync("filtertag", "A seeded video 02", "A seeded video 30");
        await app.RunAsync("click", "Refresh library");
        try
        {
            await app.RunAsync("click", "toggle:Organize");
            await app.RunAsync("click", "button:Tags");
            await app.RunAsync("click", "#TagFilterList >> item:filtertag");
            await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == 2, "the two tagged videos are shown",
                explain: async () => app.ReadLog("ag") + " | " + string.Join(" / ", await app.RowsAsync(List)));

            // The tag combines with the channel
            await app.RunAsync("click", "item:Seeded channel");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)) is [var only] && only.Contains("A seeded video 30"),
                "only the tagged video of the channel");
            await app.RunAsync("click", "button:All Videos");
            await WaitForFirstAsync("A seeded video 01");

            await app.RunAsync("click", "button:Manage tags…");
            await app.RunAsync("click", "#ManagedTagList >> row:filtertag");
            await app.RunAsync("wait", "button:Delete tag…", "--enabled");
            await app.RunAsync("type", "Tag name", "renamedtag");
            await app.RunAsync("click", "button:Save tag");
            await app.RunAsync("wait", "#ManagedTagList >> row:renamedtag");
            await using (var context = app.OpenDatabase())
            {
                context.Tags.Should().ContainSingle(t => t.Name == "renamedtag");
            }

            await app.RunAsync("click", "#ManagedTagList >> row:renamedtag");
            await app.RunAsync("wait", "button:Delete tag…", "--enabled");
            await app.RunAsync("click", "button:Delete tag…");
            await app.RunAsync("click", "#TagManagerDialog >> button:Delete");
            await app.RunAsync("wait", "#ManagedTagList >> row:renamedtag", "--gone");
            await app.RunAsync("click", "#TagManagerDialog >> button:Close");

            await using var after = app.OpenDatabase();
            after.Tags.Should().BeEmpty();
            after.Videos.Count().Should().Be(videosBefore, "deleting a tag keeps its videos");
        }
        finally
        {
            await app.ForgetTagsAsync();
            await app.RunAsync("click", "Refresh library");
            await app.RunAsync("vm", "set", "Library.IsOrganizerOpen", "false");
        }
    }

    [Fact]
    public async Task Collection_ShouldCollectAndShowVideos()
    {
        var videosBefore = await CountVideosAsync();
        try
        {
            await app.RunAsync("click", "toggle:Select");
            await app.RunAsync("click", $"{List} >> row:A seeded video 04 >> checkbox:*");
            await app.RunAsync("click", $"{List} >> row:A seeded video 05 >> checkbox:*");
            await app.RunAsync("click", "button:Add to collection…");
            await app.RunAsync("click", "#CollectionPicker >> button:New collection…");
            await app.RunAsync("type", "Collection name", "Watch with kids");
            await app.RunAsync("click", "#CollectionDialog >> button:Save");
            await app.RunAsync("wait", "#CollectionPicker >> button:Add", "--enabled");
            await app.RunAsync("click", "#CollectionPicker >> button:Add");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("Added 2 videos"),
                "the result is shown");
            await app.RunAsync("click", "toggle:Cancel");

            // Another video from its menu
            await app.RunAsync("type", "Search videos...", "A seeded video 25");
            await WaitForFirstAsync("A seeded video 25");
            await app.RunAsync("menu", $"{List} >> row:A seeded video 25", "Add to collection…");
            await app.RunAsync("click", "#CollectionPicker >> item:Watch with kids");
            await app.RunAsync("click", "#CollectionPicker >> button:Add");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("Added 1 video"),
                "the result is shown");
            await app.RunAsync("click", "button:Dismiss");
            await app.RunAsync("clear", "Search videos...");

            await app.RunAsync("click", "#CollectionList >> item:Watch with kids");
            await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == 3, "the collection shows its three videos");
            await app.RunAsync("set", "Show", "Downloaded");
            await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == 2, "the collection combines with Show");
            await app.RunAsync("set", "Show", "All Videos");

            await app.RunAsync("menu", $"{List} >> row:A seeded video 25", "Remove from this collection");
            await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(List)).Length == 2, "the video left the collection");

            await app.RunAsync("menu", "#CollectionList >> item:Watch with kids", "Delete collection…");
            await app.RunAsync("click", "button:Delete collection");
            await app.RunAsync("wait", "#CollectionList >> item:Watch with kids", "--gone");
            await using var context = app.OpenDatabase();
            context.Collections.Should().BeEmpty();
            context.Videos.Count().Should().Be(videosBefore, "deleting a collection keeps its videos");
        }
        finally
        {
            await app.ForgetCollectionsAsync();
            await app.RunAsync("click", "Refresh library");
            await app.RunAsync("vm", "set", "Library.IsOrganizerOpen", "false");
        }
    }

    [Fact]
    public async Task ChannelInLibraryFolder_ShouldShowItsVideos()
    {
        var downloadFolderBefore = await DownloadFolderOfSeededChannelAsync();
        await app.SeedLibraryFolderVideoAsync("A seeded video 02", "Channel folder");
        await ReloadFoldersAsync();
        try
        {
            await app.RunAsync("menu", "item:Seeded channel", "Add channel to library folder…");
            await app.RunAsync("click", "#LibraryFolderPicker >> treeitem:Channel folder");
            await app.RunAsync("click", "#LibraryFolderPicker >> button:Add");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("also ones downloaded later"),
                "the result is shown",
                explain: async () => app.ReadLog("hannel") + " | " + await app.RunAsync("text", "#LibraryActionResult"));

            // Other tests add videos to the seeded channel, so count them
            int expected;
            await using (var counting = app.OpenDatabase())
            {
                var channelId = (await counting.Channels.AsNoTracking().SingleAsync(c => c.Name == "Seeded channel")).Id;
                expected = await counting.Videos.CountAsync(v => v.ChannelId == channelId) + 1;
            }

            await app.RunAsync("vm", "set", "Library.IsLibraryFoldersSectionOpen", "true");
            await app.RunAsync("click", "treeitem:Channel folder");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text")).Contains($"{expected} videos"),
                "the folder shows its own video and every video of the channel",
                explain: async () => app.ReadLog("older") + " | " + await app.RunAsync("text"));
            (await app.RunAsync("text", "treeitem:Channel folder")).Should().Contain(expected.ToString());

            await using (var context = app.OpenDatabase())
            {
                var channel = await context.Channels.AsNoTracking().SingleAsync(c => c.Name == "Seeded channel");
                channel.LibraryFolderId.Should().Be(await FolderIdAsync("Channel folder"));
                channel.DownloadFolder.Should().Be(downloadFolderBefore, "library folders never change where files go");
            }

            await app.RunAsync("menu", "item:Seeded channel", "Remove channel from library folder");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#LibraryActionResult")).Contains("out of its library folder"),
                "the channel left the folder");
        }
        finally
        {
            await app.RunAsync("vm", "set", "Library.IsOrganizerOpen", "false");
            await app.ForgetLibraryFoldersAsync("Channel folder");
            await ReloadFoldersAsync();
            await app.RunAsync("click", "button:Dismiss");
        }
    }

    [Fact]
    public async Task ImportWithFolders_ShouldMakeLibraryFoldersHoldingTheChannel()
    {
        try
        {
            await app.RunAsync("open", "import");
            await app.RunAsync("pick", await Workflows.WriteTartubeExportAsync(app, "folderimp", folder: "Imported Music"));
            await app.RunAsync("click", "button:Browse...");
            await app.RunAsync("click", "button:Next →");
            await app.RunAsync("wait", "button:Start Import", "--enabled");
            (await app.RunAsync("text")).Should().Contain("Folders:");
            await app.RunAsync("click", "button:Start Import");
            await AppFixture.EventuallyAsync(
                async () =>
                {
                    await using var context = app.OpenDatabase();
                    return await context.Channels.AnyAsync(c => c.Name == "Channel of folderimp" && c.LibraryFolderId != null);
                },
                "the imported channel is in the imported folder",
                seconds: 60);
            await AppFixture.EventuallyAsync(async () => (await app.RunAsync("text")).Contains("folders imported"), "the result says so");
            await app.RunAsync("close");

            await using var after = app.OpenDatabase();
            var folder = await after.Folders.AsNoTracking().SingleAsync(f => f.Name == "Imported Music");
            (await after.Channels.AsNoTracking().SingleAsync(c => c.Name == "Channel of folderimp")).LibraryFolderId.Should().Be(folder.Id);
            after.Folders.Should().NotContain(f => f.Name == "All Videos", "Tartube's system folders are not imported");
        }
        finally
        {
            await Workflows.RestoreDownloadFolderAsync(app);
            await app.ForgetLibraryFoldersAsync("Imported Music");
            await app.ForgetChannelsAtAsync("@folderimp");
            await app.RunAsync("home");
        }
    }
}
