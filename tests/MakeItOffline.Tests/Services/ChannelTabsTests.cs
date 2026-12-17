using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The addresses of a channel's tabs (Videos, Shorts, Live) and of its list of playlists.
/// </summary>
public class ChannelTabsTests
{
    [Theory]
    [InlineData("https://www.youtube.com/@music", "https://www.youtube.com/@music")]
    [InlineData("https://youtube.com/@music/videos", "https://www.youtube.com/@music")]
    [InlineData("http://m.youtube.com/@music/shorts/", "https://www.youtube.com/@music")]
    [InlineData("https://www.youtube.com/@music/streams?view=0", "https://www.youtube.com/@music")]
    [InlineData("https://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa/playlists", "https://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("https://www.youtube.com/c/SomeName/featured", "https://www.youtube.com/c/SomeName")]
    [InlineData("https://www.youtube.com/user/oldname", "https://www.youtube.com/user/oldname")]
    [InlineData(" https://www.youtube.com/@music/live ", "https://www.youtube.com/@music")]
    public void BaseUrl_ShouldDropTheTab(string url, string expected)
    {
        ChannelTabs.BaseUrl(url).Should().Be(expected);
    }

    [Theory]
    [InlineData("https://www.youtube.com/playlist?list=PL1")]
    [InlineData("https://www.youtube.com/watch?v=aaaaaaaaaaa")]
    [InlineData("https://vimeo.com/someone")]
    [InlineData("https://www.youtube.com/feeds/videos.xml?channel_id=UCaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("not a url")]
    [InlineData("")]
    public void BaseUrl_ShouldBeNullForAnythingButAYouTubeChannel(string url)
    {
        ChannelTabs.BaseUrl(url).Should().BeNull();
        ChannelTabs.IsSupported(url).Should().BeFalse();
    }

    [Fact]
    public void TabUrl_ShouldAddTheTabToTheChannelsAddress()
    {
        const string channel = "https://youtube.com/@music/featured";

        ChannelTabs.TabUrl(channel, ChannelSourceKind.Videos).Should().Be("https://www.youtube.com/@music/videos");
        ChannelTabs.TabUrl(channel, ChannelSourceKind.Shorts).Should().Be("https://www.youtube.com/@music/shorts");
        ChannelTabs.TabUrl(channel, ChannelSourceKind.Streams).Should().Be("https://www.youtube.com/@music/streams");
        ChannelTabs.PlaylistsUrl(channel).Should().Be("https://www.youtube.com/@music/playlists");
        ChannelTabs.PlaylistUrl("PLabc").Should().Be("https://www.youtube.com/playlist?list=PLabc");
    }

    [Fact]
    public void BaseUrlOf_ShouldUseTheFirstAddressThatIsAChannelElseItsChannelId()
    {
        ChannelTabs.BaseUrlOf(["https://www.youtube.com/feeds/videos.xml?channel_id=UCaaaaaaaaaaaaaaaaaaaaaa", "https://www.youtube.com/@second"], null)
            .Should().Be("https://www.youtube.com/@second");
        ChannelTabs.BaseUrlOf(["https://www.youtube.com/feeds/videos.xml?channel_id=UCaaaaaaaaaaaaaaaaaaaaaa"], null)
            .Should().Be("https://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa");
        ChannelTabs.BaseUrlOf(["https://vimeo.com/someone"], "UCbbbbbbbbbbbbbbbbbbbbbb")
            .Should().Be("https://www.youtube.com/channel/UCbbbbbbbbbbbbbbbbbbbbbb");
        ChannelTabs.BaseUrlOf(["https://vimeo.com/someone"], "someone").Should().BeNull();
    }

    [Theory]
    [InlineData("https://www.youtube.com/@music/shorts", ChannelSourceKind.Shorts)]
    [InlineData("https://www.youtube.com/@music/streams", ChannelSourceKind.Streams)]
    [InlineData("https://www.youtube.com/@music/videos", ChannelSourceKind.Videos)]
    [InlineData("https://www.youtube.com/@music", null)]
    [InlineData("https://www.youtube.com/playlist?list=PL1", null)]
    public void TabOf_ShouldTellWhichTabAnAddressIs(string url, ChannelSourceKind? expected)
    {
        ChannelTabs.TabOf(url).Should().Be(expected);
    }

    [Fact]
    public void SameSource_ShouldIgnoreSchemeWwwCaseAndTrailingSlash()
    {
        ChannelTabs.SameSource("https://www.youtube.com/@Music/shorts", "http://youtube.com/@music/shorts/").Should().BeTrue();
        ChannelTabs.SameSource("https://www.youtube.com/@music/shorts", "https://www.youtube.com/@music/streams").Should().BeFalse();
    }
}
