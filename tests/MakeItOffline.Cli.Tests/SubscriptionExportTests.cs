using FluentAssertions;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services.Import;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Subscriptions → Export…: the subscriptions as OPML and as a URL list, and both read back by the importer.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SubscriptionExportTests(AppFixture app)
{
    [Fact]
    public async Task Export_ShouldWriteFilesThatImportReadsBack()
    {
        await app.RunAsync("home");
        await app.RunAsync("open", "subscriptions");
        await app.RunAsync("vm", "run", "Subscriptions.Refresh");

        var opml = Path.Combine(app.Root, "export-test.opml");
        File.Delete(opml);
        await app.RunAsync("pick", opml);
        await app.RunAsync("menu", "Export subscriptions", "Export as OPML…");
        await app.RunAsync("wait", "text:Exported", "--timeout", "30");
        var fromOpml = await SubscriptionListParser.ReadFileAsync(opml);
        fromOpml.Unreadable.Should().BeEmpty();
        fromOpml.Candidates.Should().Contain(c => c.Kind == SubscriptionKind.Channel && c.Title == "Seeded channel"
                                                  && c.Url == "https://www.youtube.com/@seeded");

        var list = Path.Combine(app.Root, "export-test.txt");
        File.Delete(list);
        await app.RunAsync("pick", list);
        await app.RunAsync("menu", "Export subscriptions", "Export as a URL list…");
        await AppFixture.EventuallyAsync(() => Task.FromResult(File.Exists(list) && new FileInfo(list).Length > 0), "the URL list is written");
        var fromList = await SubscriptionListParser.ReadFileAsync(list);
        fromList.Unreadable.Should().BeEmpty();
        fromList.Candidates.Select(c => c.Url).Should().Equal(fromOpml.Candidates.Select(c => c.Url),
            "both files hold the same subscriptions");
    }
}
