using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Helpers;
using Xunit;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Models;

/// <summary>A channel's or playlist's playlist range: items N to M, and at most N new videos per check.</summary>
public class PlaylistRangeTests
{
    [Fact]
    public void Of_ZeroOrLess_IsEmpty_LikeTartubesNoLimit()
    {
        var range = PlaylistRange.Of(0, -1, 0);

        range.IsEmpty.Should().BeTrue();
        range.Should().Be(PlaylistRange.None);
    }

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData(5, 20, 3, null)]
    [InlineData(5, 5, null, null)]
    [InlineData(20, 5, null, "The last item comes before the first one.")]
    [InlineData(null, 200_000, null, "Item numbers and counts go from 1 to 100000.")]
    [InlineData(null, null, -2, "Item numbers and counts go from 1 to 100000.")]
    public void Validate_RefusesAnEndBeforeTheStartAndValuesOutOfRange(int? start, int? end, int? maxNew, string? problem)
    {
        PlaylistRange.Validate(start, end, maxNew).Should().Be(problem);
    }

    [Fact]
    public void ApplyTo_WithoutARange_ReadsTheUsualNumberOfItems()
    {
        var options = new OptionSet();

        PlaylistRange.None.ApplyTo(options, 200);

        YtDlpArgs.Values(options, "--playlist-start").Should().BeEmpty();
        YtDlpArgs.Values(options, "--playlist-end").Should().Equal("200");
    }

    [Fact]
    public void ApplyTo_ReadsTheItemsOfTheRange()
    {
        var options = new OptionSet();

        PlaylistRange.Of(5, 20, null).ApplyTo(options, 200);

        YtDlpArgs.Values(options, "--playlist-start").Should().Equal("5");
        YtDlpArgs.Values(options, "--playlist-end").Should().Equal("20");
    }

    [Fact]
    public void ApplyTo_AStartWithoutAnEnd_ReadsTheUsualNumberFromTheStart()
    {
        var range = PlaylistRange.Of(51, null, null);
        var options = new OptionSet();

        range.ApplyTo(options, 200);

        YtDlpArgs.Values(options, "--playlist-start").Should().Equal("51");
        YtDlpArgs.Values(options, "--playlist-end").Should().Equal("250");
        range.ItemCount(200).Should().Be(200);
    }

    [Fact]
    public void ReachedMax_StopsAtTheMostNewVideos()
    {
        var range = PlaylistRange.Of(null, null, 2);

        range.ReachedMax(1).Should().BeFalse();
        range.ReachedMax(2).Should().BeTrue();
        PlaylistRange.None.ReachedMax(1000).Should().BeFalse();
    }

    [Fact]
    public void For_UsesItsOwnRange_ElseItsProfiles()
    {
        var profile = new DownloadProfile { Name = "Newest 10", PlaylistEnd = 10, MaxNewDownloads = 3 };
        var channel = new Channel { Url = "https://www.youtube.com/@range", Name = "Range", DownloadProfile = profile };
        var playlist = new Playlist { Url = "https://www.youtube.com/playlist?list=range", Name = "Range", DownloadProfile = profile };

        PlaylistRange.For(channel).Should().Be(PlaylistRange.Of(null, 10, 3));
        PlaylistRange.For(playlist).Should().Be(PlaylistRange.Of(null, 10, 3));

        channel.PlaylistStart = 4;
        PlaylistRange.For(channel).Should().Be(PlaylistRange.Of(4, null, null), "its own range replaces the profile's as a whole");
        PlaylistRange.For(new Channel { Url = "u", Name = "n" }).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Describe_SaysWhatIsRead()
    {
        PlaylistRange.Of(5, 20, 3).Describe().Should().Be("items 5 to 20, at most 3 new videos");
        PlaylistRange.Of(5, null, null).Describe().Should().Be("items from 5");
        PlaylistRange.Of(null, null, 1).Describe().Should().Be("at most 1 new video");
        PlaylistRange.None.Describe().Should().Be("all items");
    }
}
