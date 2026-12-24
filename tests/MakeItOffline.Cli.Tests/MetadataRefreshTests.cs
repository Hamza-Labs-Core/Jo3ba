using FluentAssertions;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Refreshing a downloaded video's metadata: its new title is shown, its side files are written next to it, and the
/// file keeps its name.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class MetadataRefreshTests(AppFixture app) : IAsyncLifetime
{
    private const string List = "#VideoListBox";

    public Task InitializeAsync() => app.RunAsync("home");

    public async Task DisposeAsync()
    {
        await app.RunAsync("home");
        await app.RunAsync("clear", "Search videos...");
    }

    [Fact]
    public async Task RefreshMetadata_ShouldShowTheNewTitleAndRewriteTheSideFilesNextToTheUnchangedFile()
    {
        const string id = "renamed0001";
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("click", "#AddUrlButton");
        await app.RunAsync("type", "textbox:URL", $"https://www.youtube.com/watch?v={id}");
        await app.RunAsync("click", "button:Add");
        await app.RunAsync("click", "Start queue");
        await app.RunAsync("wait", $"#QueueItemsControl >> row:{id} >> Show in library", "--timeout", "60");

        var before = await LiveSeeds.FindAsync(app, id);
        var file = before!.FilePath!;
        File.Exists(file).Should().BeTrue();
        var info = Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file) + ".info.json");

        await app.RunAsync("home");
        await app.RunAsync("set", "Show", "All Videos");
        await app.RunAsync("type", "Search videos...", id);
        await app.RunAsync("wait", $"{List} >> row:{id}", "--timeout", "30");
        await app.RunAsync("menu", $"{List} >> row:{id}", "Refresh metadata");

        await AppFixture.EventuallyAsync(async () => (await LiveSeeds.FindAsync(app, id))!.Title != before.Title,
            "the title is refreshed", seconds: 60);
        var after = await LiveSeeds.FindAsync(app, id);
        await app.RunAsync("wait", $"{List} >> row:{after!.Title}", "--timeout", "30");
        after.FilePath.Should().Be(file, "the file is never renamed or moved");
        File.Exists(file).Should().BeTrue();
        File.Exists(info).Should().BeTrue("the info file is written next to the video, under its name");
        after.InfoJsonPath.Should().Be(info);
        (await app.ReadYtDlpLogAsync()).Should().Contain(l => l.Contains(id) && l.Contains("--skip-download") && l.Contains("--force-overwrites"));
        await app.RunAsync("click", "#LibraryActionResult >> button:Dismiss");

        // From the file saved with it: nothing is asked of the site
        var calls = (await app.ReadYtDlpLogAsync()).Count(l => l.Contains(id));
        await File.WriteAllTextAsync(info, "{\"title\":\"Title from the file\",\"duration\":12}");
        await app.RunAsync("menu", $"{List} >> row:{after.Title}", "Reload metadata from file");
        await AppFixture.EventuallyAsync(async () => (await LiveSeeds.FindAsync(app, id))!.Title == "Title from the file",
            "the title is read from the info file", seconds: 60);
        await app.RunAsync("wait", "#LibraryActionResult >> button:Dismiss", "--timeout", "30");
        (await LiveSeeds.FindAsync(app, id))!.FileSizeBytes.Should().Be(new FileInfo(file).Length);
        (await app.ReadYtDlpLogAsync()).Count(l => l.Contains(id)).Should().Be(calls);
        await app.RunAsync("click", "#LibraryActionResult >> button:Dismiss");
    }
}
