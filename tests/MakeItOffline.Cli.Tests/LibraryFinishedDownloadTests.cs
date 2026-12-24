using FluentAssertions;

namespace MakeItOffline.Cli.Tests;

/// <summary>A finished download shows in the Library without a click on Refresh.</summary>
[Collection(AppCollection.Name)]
public sealed class LibraryFinishedDownloadTests(AppFixture app)
{
    private const string List = "#VideoListBox";

    [Fact]
    public async Task FinishedDownload_ShouldShowInTheOpenLibrary_WithoutRefresh()
    {
        // A new, empty library
        await using var other = await app.StartOtherAsync();
        await other.RunAsync("open", "queue");
        await other.RunAsync("click", "Stop queue");
        await other.RunAsync("click", "Add multiple URLs");
        await other.RunAsync("type", "textbox:URLs", "https://www.youtube.com/watch?v=shownlib001");
        await other.RunAsync("click", "button:Add All");
        await other.RunAsync("open", "library");
        (await other.TryRunAsync("rows", List)).Output.Should().NotContain("shownlib001");
        (await other.RunAsync("vm", "get", "Library.TotalCount")).Should().Be("0");

        // It downloads while the Library is open
        await other.RunAsync("vm", "run", "Queue.StartQueue");
        await AppFixture.EventuallyAsync(
            async () => (await other.TryRunAsync("rows", List)).Output.Contains("shownlib001"),
            "the finished download is in the open list",
            explain: async () => $"count: {await other.RunAsync("vm", "get", "Library.TotalCount")}, sidebar: {await other.RunAsync("vm", "get", "Library.SystemViewCounts")}\n{(await other.TryRunAsync("rows", List)).Output}");
        (await other.RunAsync("vm", "get", "Library.TotalCount")).Should().Be("1", "the header counts it too");

        // One that finishes while another page is shown is there when the Library opens
        await other.RunAsync("open", "queue");
        await other.RunAsync("click", "Add multiple URLs");
        await other.RunAsync("type", "textbox:URLs", "https://www.youtube.com/watch?v=shownlib002");
        await other.RunAsync("click", "button:Add All");
        await AppFixture.EventuallyAsync(
            async () => (await other.TryRunAsync("rows", "#QueueItemsControl")).Output.Split('\n').Any(l => l.Contains("shownlib002") && l.Contains("Complete")),
            "the second download is complete");
        (await other.RunAsync("vm", "get", "Library.TotalCount")).Should().Be("1", "nothing is loaded while the Library is not shown");
        await other.RunAsync("open", "library");
        await AppFixture.EventuallyAsync(
            async () => (await other.TryRunAsync("rows", List)).Output.Contains("shownlib002"),
            "the second download is in the list after opening the Library");
        (await other.RunAsync("vm", "get", "Library.TotalCount")).Should().Be("2");
    }
}
