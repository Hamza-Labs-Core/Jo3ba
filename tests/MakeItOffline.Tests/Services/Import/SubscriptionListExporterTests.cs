using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services.Import;
using Xunit;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>
/// Exporting subscriptions as OPML and as a URL list, and reading both back with the importer.
/// The channels are synthetic.
/// </summary>
public class SubscriptionListExporterTests
{
    private const string IdA = "UCaaaaaaaaaaaaaaaaaaaaaa";
    private const string IdB = "UCbbbbbbbbbbbbbbbbbbbbbb";

    private static readonly Channel[] Channels =
    [
        new() { Url = $"https://www.youtube.com/channel/{IdA}", Name = "First & \"quoted\" <channel>", ChannelId = IdA },
        new() { Url = "https://www.youtube.com/@secondchannel", Name = "Second", ChannelId = IdB },
        new() { Url = "https://www.youtube.com/@handleonly", Name = "Handle only" },
        new() { Url = "https://vimeo.com/someone", Name = "Elsewhere" }
    ];

    private static readonly Playlist[] Playlists =
    [
        new() { Url = "https://www.youtube.com/playlist?list=PLsynthetic0001", Name = "A playlist" },
        new() { Url = "https://videos.example.com/playlist?list=PLother", Name = "Other site playlist" }
    ];

    [Fact]
    public void Opml_ShouldReadBackAsTheSameChannelsAndPlaylists()
    {
        var opml = SubscriptionListExporter.ToOpml(Channels, Playlists);

        var list = SubscriptionListParser.Parse(opml, "export.opml");

        list.Unreadable.Should().BeEmpty();
        list.Candidates.Select(c => (c.Kind, c.Url, c.ChannelId, c.Title)).Should().Equal(
            (SubscriptionKind.Channel, $"https://www.youtube.com/channel/{IdA}", IdA, "First & \"quoted\" <channel>"),
            (SubscriptionKind.Channel, $"https://www.youtube.com/channel/{IdB}", IdB, "Second"),
            (SubscriptionKind.Channel, "https://www.youtube.com/@handleonly", (string?)null, "Handle only"),
            (SubscriptionKind.Channel, "https://vimeo.com/someone", (string?)null, "Elsewhere"),
            (SubscriptionKind.Playlist, "https://www.youtube.com/playlist?list=PLsynthetic0001", (string?)null, "A playlist"),
            (SubscriptionKind.Playlist, "https://videos.example.com/playlist?list=PLother", (string?)null, "Other site playlist"));
    }

    [Fact]
    public void Opml_ShouldUseYouTubeFeedsLikeYouTubesOwnExport()
    {
        var document = XDocument.Parse(SubscriptionListExporter.ToOpml(Channels, Playlists));

        document.Root!.Name.LocalName.Should().Be("opml");
        document.Root.Attribute("version")!.Value.Should().Be("1.1");
        var outlines = document.Descendants("outline").Where(o => o.Attribute("xmlUrl") != null).ToList();
        outlines.Should().HaveCount(6);
        outlines[0].Attribute("xmlUrl")!.Value.Should().Be($"https://www.youtube.com/feeds/videos.xml?channel_id={IdA}");
        outlines[0].Attribute("type")!.Value.Should().Be("rss");
        outlines[1].Attribute("xmlUrl")!.Value.Should().Be($"https://www.youtube.com/feeds/videos.xml?channel_id={IdB}",
            "the channel ID is known, though the address is a handle");
        outlines[4].Attribute("xmlUrl")!.Value.Should().Be("https://www.youtube.com/feeds/videos.xml?playlist_id=PLsynthetic0001");
        outlines[3].Attribute("xmlUrl")!.Value.Should().Be(outlines[3].Attribute("htmlUrl")!.Value,
            "a subscription with no YouTube feed has its address as both");
    }

    [Fact]
    public void FeedOfAnotherSite_WithADifferentPage_ShouldStillBeUnreadable()
    {
        const string opml = """
            <opml version="1.1"><body>
            <outline text="Some blog" type="rss" xmlUrl="https://example.com/feed.xml" htmlUrl="https://example.com/"/>
            </body></opml>
            """;

        SubscriptionListParser.Parse(opml, "other.opml").Unreadable.Should().ContainSingle();
    }

    [Fact]
    public void UrlList_ShouldReadBackAsTheSameChannelsAndPlaylists()
    {
        var text = SubscriptionListExporter.ToUrlList(Channels, Playlists);

        text.Should().StartWith("#");
        var list = SubscriptionListParser.Parse(text, "export.txt");

        list.Unreadable.Should().BeEmpty("the first line is a note");
        list.Candidates.Select(c => (c.Kind, c.Url, c.ChannelId)).Should().Equal(
            (SubscriptionKind.Channel, $"https://www.youtube.com/channel/{IdA}", IdA),
            (SubscriptionKind.Channel, $"https://www.youtube.com/channel/{IdB}", IdB),
            (SubscriptionKind.Channel, "https://www.youtube.com/@handleonly", (string?)null),
            (SubscriptionKind.Channel, "https://vimeo.com/someone", (string?)null),
            (SubscriptionKind.Playlist, "https://www.youtube.com/playlist?list=PLsynthetic0001", (string?)null),
            (SubscriptionKind.Playlist, "https://videos.example.com/playlist?list=PLother", (string?)null));
    }

    [Fact]
    public void NoSubscriptions_ShouldStillWriteFilesTheImporterReads()
    {
        SubscriptionListParser.Parse(SubscriptionListExporter.ToOpml([], []), "empty.opml").Should()
            .BeEquivalentTo(new SubscriptionList([], []));
        SubscriptionListParser.Parse(SubscriptionListExporter.ToUrlList([], []), "empty.txt").Should()
            .BeEquivalentTo(new SubscriptionList([], []));
    }

    [Theory]
    [InlineData("subs.txt", SubscriptionExportFormat.UrlList)]
    [InlineData("subs.TXT", SubscriptionExportFormat.UrlList)]
    [InlineData("subs.opml", SubscriptionExportFormat.Opml)]
    [InlineData("subs.xml", SubscriptionExportFormat.Opml)]
    public void FormatOf_ShouldFollowTheExtension(string file, SubscriptionExportFormat expected) =>
        SubscriptionListExporter.FormatOf(file).Should().Be(expected);

    [Fact]
    public async Task WriteFile_ShouldWriteUtf8WithoutAMarkAndSayWhatItWrote()
    {
        var folder = Path.Combine(Path.GetTempPath(), "jo3ba-export-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "nested", "subs.opml");
        try
        {
            var result = await SubscriptionListExporter.WriteFileAsync(path, SubscriptionExportFormat.Opml, Channels, Playlists);

            result.Should().Be(new SubscriptionExportResult(4, 2, path));
            result.Message.Should().Be($"Exported 4 channels and 2 playlists to {path}");
            var bytes = await File.ReadAllBytesAsync(path);
            bytes.Take(3).Should().NotEqual(new byte[] { 0xEF, 0xBB, 0xBF });
            (await SubscriptionListParser.ReadFileAsync(path)).Candidates.Should().HaveCount(6);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }
}
