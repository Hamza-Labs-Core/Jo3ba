using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class SubscriptionUrlsTests
{
    /// <summary>The rule + Add used before it moved here: every address shape the CLI tests use.</summary>
    private static bool OldRule(string url) => url.Contains("/playlist?list=") || url.Contains("/watch?v=") && url.Contains("&list=");

    [Theory]
    [InlineData("https://www.youtube.com/@seeded")]
    [InlineData("https://www.youtube.com/@deletedcheck")]
    [InlineData("https://www.youtube.com/@renamed")]
    [InlineData("https://www.youtube.com/playlist?list=tourplay")]
    [InlineData("https://www.youtube.com/playlist?list=mylist")]
    [InlineData("https://www.youtube.com/playlist?list=autopl")]
    [InlineData("https://www.youtube.com/watch?v=abcdefghijk&list=PL1")]
    [InlineData("https://www.youtube.com/watch?v=abcdefghijk")]
    [InlineData("https://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("https://www.youtube.com/list=odd")]
    public void IsPlaylistUrl_ShouldMatchTheOldRule(string url)
    {
        SubscriptionUrls.IsPlaylistUrl(url).Should().Be(OldRule(url));
    }

    [Theory]
    [InlineData("http://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa", "https://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("https://youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa/", "https://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("  https://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa/videos ", "https://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData(" https://www.youtube.com/@handle ", "https://www.youtube.com/@handle")]
    [InlineData("https://example.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa", "https://example.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa")]
    public void NormalizeChannelUrl_ShouldGiveTheCanonicalYouTubeAddress(string url, string expected)
    {
        SubscriptionUrls.NormalizeChannelUrl(url).Should().Be(expected);
    }

    [Theory]
    [InlineData("https://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa", "UCaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("https://www.youtube.com/feeds/videos.xml?channel_id=UCbbbbbbbbbbbbbbbbbbbbbb", "UCbbbbbbbbbbbbbbbbbbbbbb")]
    [InlineData("https://www.youtube.com/@handle", null)]
    public void ChannelIdOf_ShouldFindTheIdInTheAddress(string url, string? expected)
    {
        SubscriptionUrls.ChannelIdOf(url).Should().Be(expected);
    }

    [Theory]
    [InlineData("https://www.youtube.com/playlist?list=PLabc", "PLabc")]
    [InlineData("https://www.youtube.com/watch?v=x&list=PLdef&index=2", "PLdef")]
    [InlineData("https://www.youtube.com/@handle", null)]
    public void PlaylistIdOf_ShouldFindTheListParameter(string url, string? expected)
    {
        SubscriptionUrls.PlaylistIdOf(url).Should().Be(expected);
    }

    [Theory]
    [InlineData("https://www.youtube.com/@Same", "http://youtube.com/@same/")]
    [InlineData("HTTPS://WWW.YOUTUBE.COM/@x", "https://www.youtube.com/@x")]
    public void Key_ShouldIgnoreCaseSchemeWwwAndTrailingSlash(string a, string b)
    {
        SubscriptionUrls.Key(a).Should().Be(SubscriptionUrls.Key(b));
    }

    [Theory]
    [InlineData("https://www.youtube.com/@x", true)]
    [InlineData("http://www.youtube.com/@x", true)]
    [InlineData("ftp://example.com/x", false)]
    [InlineData("not a url", false)]
    [InlineData("", false)]
    public void IsWebAddress_ShouldAcceptOnlyHttpAndHttps(string url, bool expected)
    {
        SubscriptionUrls.IsWebAddress(url).Should().Be(expected);
    }

    [Theory]
    [InlineData("https://www.youtube.com/@someone", true)]
    [InlineData("https://m.youtube.com/@someone/videos?view=0", true)]
    [InlineData(" https://youtube.com/channel/UCabcdefghijklmnopqrstuv/streams ", true)]
    [InlineData("https://www.youtube.com/c/Someone", true)]
    [InlineData("https://www.youtube.com/user/someone/", true)]
    [InlineData("https://www.youtube.com/playlist?list=PL1", true)]
    [InlineData("https://www.youtube.com/@someone/live", false)]
    [InlineData("https://www.youtube.com/channel/UCabcdefghijklmnopqrstuv/live", false)]
    [InlineData("https://www.youtube.com/watch?v=abcdefghijk&list=PL1", false)]
    [InlineData("https://www.youtube.com/shorts/abcdefghijk", false)]
    [InlineData("https://www.youtube.com/live/abcdefghijk", false)]
    [InlineData("https://www.youtube.com/channel", false)]
    [InlineData("https://www.youtube.com/", false)]
    [InlineData("https://youtu.be/abcdefghijk", false)]
    [InlineData("https://notyoutube.com/@someone", false)]
    [InlineData("https://www.tiktok.com/@someone/video/1", false)]
    [InlineData(null, false)]
    public void IsListPage_ShouldKnowChannelAndPlaylistPages_FromVideos(string? url, bool expected)
    {
        SubscriptionUrls.IsListPage(url).Should().Be(expected);
    }
}
