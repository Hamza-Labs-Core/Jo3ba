using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Avalonia.Models.Import;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class CsvTextTests
{
    [Theory]
    [InlineData("https://example.com/a,Some | title | here", ',')]
    [InlineData("https://example.com/a|One, two, three", '|')]
    [InlineData("video|A, B, C, D, E|https://example.com/a|Channel|abc|file", '|')]
    [InlineData("https://example.com/a", ',')]
    [InlineData("nothing | here", ',')]
    public void DetectSeparator_GoesByTheColumnWithTheAddress(string line, char separator) =>
        CsvText.DetectSeparator([line]).Should().Be(separator);

    [Theory]
    [InlineData(',')]
    [InlineData('|')]
    public void Split_ReadsWhatEscapeWrote(char separator)
    {
        string[] values = ["a, b", "c | d", "say \"hi\"", "plain"];

        var line = string.Join(separator, System.Array.ConvertAll(values, v => CsvText.Escape(v, separator)));

        CsvText.Split(line, separator).Should().Equal(values);
    }

    [Fact]
    public void ASubscriptionList_IsReadWithVerticalBars_AlsoAsTartubeWritesIt()
    {
        var list = SubscriptionListParser.Parse(
            "channel|Talks, long and short|https://www.youtube.com/@talks|Folder\n" +
            "playlist|Mix|https://www.youtube.com/playlist?list=PL123|Folder\n", "tartube.csv");

        list.Candidates.Should().HaveCount(2);
        list.Candidates[0].Should().Match<SubscriptionCandidate>(c =>
            c.Kind == SubscriptionKind.Channel && c.Title == "Talks, long and short" && c.Url == "https://www.youtube.com/@talks");
        list.Candidates[1].Should().Match<SubscriptionCandidate>(c => c.Kind == SubscriptionKind.Playlist && c.Title == "Mix");
    }
}
