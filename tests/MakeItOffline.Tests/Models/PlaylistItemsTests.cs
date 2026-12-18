using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Helpers;
using Xunit;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Models;

/// <summary>
/// The item list of a playlist range, such as <c>1,3,5-7</c> (Tartube's playlist_items, yt-dlp --playlist-items):
/// read instead of from one item to another.
/// </summary>
public class PlaylistItemsTests
{
    [Theory]
    [InlineData("1,3,5-7")]
    [InlineData("4")]
    [InlineData(" 1 , 3 , 5 - 7 ")]
    [InlineData("10-10,2")]
    [InlineData("100000")]
    public void Validate_TakesNumbersAndRanges(string items) =>
        PlaylistRange.Validate(null, null, null, items).Should().BeNull();

    [Theory]
    [InlineData("1;3", "\"1;3\" is not an item number or a range. Write numbers and ranges separated by commas, like 1,3,5-7.")]
    [InlineData("a", "\"a\" is not an item number or a range. Write numbers and ranges separated by commas, like 1,3,5-7.")]
    [InlineData("5-", "\"5-\" is not an item number or a range. Write numbers and ranges separated by commas, like 1,3,5-7.")]
    [InlineData("-3", "\"-3\" is not an item number or a range. Write numbers and ranges separated by commas, like 1,3,5-7.")]
    [InlineData("1-2-3", "\"1-2-3\" is not an item number or a range. Write numbers and ranges separated by commas, like 1,3,5-7.")]
    [InlineData("1,,3", "\",\" is not an item number or a range. Write numbers and ranges separated by commas, like 1,3,5-7.")]
    [InlineData("1:3", "\"1:3\" is not an item number or a range. Write numbers and ranges separated by commas, like 1,3,5-7.")]
    [InlineData("1,7-5", "In \"7-5\", the last item comes before the first one.")]
    [InlineData("0", "Item numbers and counts go from 1 to 100000.")]
    [InlineData("3,100001", "Item numbers and counts go from 1 to 100000.")]
    [InlineData("9999999", "\"9999999\" is not an item number or a range. Write numbers and ranges separated by commas, like 1,3,5-7.")]
    public void Validate_ExplainsWhatIsWrong(string items, string problem) =>
        PlaylistRange.Validate(null, null, null, items).Should().Be(problem);

    [Fact]
    public void Validate_RefusesAnItemListTogetherWithFromAndTo()
    {
        const string problem = "Use either the item list or From item and To item, not both.";

        PlaylistRange.Validate(5, null, null, "1,3").Should().Be(problem);
        PlaylistRange.Validate(null, 20, null, "1,3").Should().Be(problem);
        PlaylistRange.Validate(null, null, 3, "1,3").Should().BeNull("at most N new videos goes with a list");
    }

    [Fact]
    public void Validate_RefusesAListThatIsTooLong()
    {
        var items = string.Join(",", System.Linq.Enumerable.Repeat("12345", 100));

        PlaylistRange.Validate(null, null, null, items).Should().Be("The item list is too long: at most 500 characters.");
    }

    [Fact]
    public void Of_TakesTheSpacesOut_AndAnEmptyListIsNone()
    {
        PlaylistRange.Of(null, null, null, " 1, 3 ,5 - 7 ").Items.Should().Be("1,3,5-7");
        PlaylistRange.Of(null, null, null, "   ").Should().Be(PlaylistRange.None);
        PlaylistRange.Of(null, null, null, "   ").IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void ApplyTo_AsksForTheItemList_InsteadOfAStartAndEnd()
    {
        var options = new OptionSet();
        var range = PlaylistRange.Of(null, null, null, "1,3,5-7");

        range.ApplyTo(options, 200);

        YtDlpArgs.Values(options, "--playlist-items").Should().Equal("1,3,5-7");
        YtDlpArgs.Values(options, "--playlist-start").Should().BeEmpty();
        YtDlpArgs.Values(options, "--playlist-end").Should().BeEmpty();
        range.HasItems.Should().BeTrue();
        range.Arguments(200).Should().Be("--playlist-items 1,3,5-7");
    }

    [Fact]
    public void ApplyTo_AnUnusableStoredList_ReadsTheUsualItems()
    {
        var options = new OptionSet();
        var range = new PlaylistRange(null, null, null, "1;3");

        range.ApplyTo(options, 200);

        range.HasItems.Should().BeFalse();
        YtDlpArgs.Values(options, "--playlist-items").Should().BeEmpty();
        YtDlpArgs.Values(options, "--playlist-end").Should().Equal("200");
    }

    [Theory]
    [InlineData("1,3,5-7", 5, 1, 7)]
    [InlineData("1-5,3,10", 6, 1, 10)]
    [InlineData("40-42,2", 4, 2, 42)]
    [InlineData("8", 1, 8, 8)]
    public void ItemCount_CountsEachItemOnce(string items, int count, int first, int last)
    {
        var range = PlaylistRange.Of(null, null, null, items);

        range.ItemCount(200).Should().Be(count);
        range.FirstItem.Should().Be(first);
        range.LastItem(200).Should().Be(last);
    }

    [Fact]
    public void KnownVideoLimit_IsOff_WithAnItemList()
    {
        PlaylistRange.Of(null, null, null, "1,3").KnownVideoLimit(5).Should().Be(0);
        PlaylistRange.Of(2, 10, null).KnownVideoLimit(5).Should().Be(5);
        PlaylistRange.None.KnownVideoLimit(5).Should().Be(5);
    }

    [Fact]
    public void DescribeAndSummary_NameTheList()
    {
        var range = PlaylistRange.Of(null, null, 2, "1,3,5-7");

        range.Describe().Should().Be("items 1,3,5-7, at most 2 new videos");
        range.Summary().Should().Be("items 1,3,5-7, at most 2 new videos per check");
    }

    [Fact]
    public void For_UsesTheProfilesList_WhenTheChannelHasNoRange()
    {
        var profile = new DownloadProfile { Name = "Picked", PlaylistItems = "2,4" };
        var channel = new Channel { Name = "c", Url = "u", DownloadProfile = profile };

        PlaylistRange.For(channel).Items.Should().Be("2,4");

        channel.PlaylistItems = "9";
        PlaylistRange.For(channel).Items.Should().Be("9");
    }

    [Fact]
    public void ImportedItems_DropsAListThatCannotBeUsed()
    {
        PlaylistRange.ImportedItems(null, null, " 1, 3 ").Should().Be("1,3");
        PlaylistRange.ImportedItems(5, null, "1,3").Should().BeNull();
        PlaylistRange.ImportedItems(null, null, "1;3").Should().BeNull();
        PlaylistRange.ImportedItems(null, null, null).Should().BeNull();
    }

    [Fact]
    public void Clone_KeepsTheItemList() =>
        new DownloadProfile { Name = "a", PlaylistItems = "1-3" }.Clone("b").PlaylistItems.Should().Be("1-3");
}
