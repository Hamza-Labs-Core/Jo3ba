using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Tests.Services;

/// <summary>Streams found in the feed of a channel or playlist after its check, and choosing that feed.</summary>
public sealed class LivestreamFeedTests : IDisposable
{
    private const string ChannelId = "UC1234567890123456789012";
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly MakeItOfflineDbContext _context;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly AppSettings _settings = new();
    private readonly List<string> _feedsRead = [];
    private readonly List<string> _videosFetched = [];
    private readonly Dictionary<string, LiveStatus> _streams = [];
    private string? _feed;

    public LivestreamFeedTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        var factory = new TestDbContextFactory(options);
        _channels = new ChannelRepository(factory);
        _playlists = new PlaylistRepository(factory);
        _videos = new VideoRepository(factory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private static string Watch(string id) => $"https://www.youtube.com/watch?v={id}";

    private static string AtomEntry(string url, DateTime published) =>
        $"<entry><title>Feed {url[^11..]}</title><link rel=\"alternate\" href=\"{url}\"/><published>{published.ToString("s", System.Globalization.CultureInfo.InvariantCulture)}+00:00</published></entry>";

    private static string AtomFeed(params string[] entries) =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><feed xmlns=\"http://www.w3.org/2005/Atom\"><link rel=\"self\" href=\"https://x\"/>{string.Concat(entries)}</feed>";

    /// <summary>A check that lists one ordinary video, and the feed and streams of this test.</summary>
    private SubscriptionService Service() => new(_channels, _playlists, _videos, _settings, new FakeYtDlpRunner
    {
        FetchHandler = (url, _, _) =>
        {
            if (!url.Contains("watch?v="))
                return Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
                {
                    Title = "Source",
                    Entries = [new VideoData { ID = "listed00001", Title = "Listed" }]
                }));
            _videosFetched.Add(url);
            var id = url.Split("v=")[1];
            return Task.FromResult(_streams.TryGetValue(id, out var status)
                ? new RunResult<VideoData>(true, [], new VideoData { ID = id, Title = $"Stream {id}", LiveStatus = status })
                : new RunResult<VideoData>(false, ["ERROR: [youtube] This live event will begin in 2 hours."], null!));
        }
    }, feeds: new LivestreamFeedReader((url, _, _, _) =>
    {
        _feedsRead.Add(url);
        return Task.FromResult(_feed);
    }));

    private Task<Channel> AddChannelAsync() => _channels.AddAsync(new Channel
    {
        Url = "https://www.youtube.com/@feed/videos",
        ChannelId = ChannelId,
        Name = "Feed channel",
        IsSubscribed = true,
        CreatedAt = DateTime.UtcNow
    });

    [Fact]
    public async Task ChannelCheck_AddsUpcomingAndLiveStreamsTheListLeftOut()
    {
        var now = DateTime.UtcNow;
        _feed = AtomFeed(
            AtomEntry(Watch("livefeed001"), now),
            AtomEntry(Watch("waitfeed001"), now),
            AtomEntry(Watch("pastfeed001"), now),
            AtomEntry(Watch("listed00001"), now),
            AtomEntry("https://www.youtube.com/shorts/shortfeed01", now),
            AtomEntry(Watch("oldinfeed01"), now.AddDays(-8)));
        _streams["livefeed001"] = LiveStatus.IsLive;
        _streams["pastfeed001"] = LiveStatus.WasLive;
        var channel = await AddChannelAsync();
        var service = Service();
        var output = new List<string>();

        var result = await service.CheckChannelForNewVideosStreamingAsync(channel.Id, output.Add);
        await service.CheckChannelForNewVideosAsync(channel.Id);

        _feedsRead.Should().OnlyContain(url => url == $"https://www.youtube.com/feeds/videos.xml?channel_id={ChannelId}").And.HaveCount(2);
        _videosFetched.Should().BeEquivalentTo([Watch("livefeed001"), Watch("waitfeed001"), Watch("pastfeed001")],
            "known videos, Shorts, old entries and videos already looked at are not looked at");
        result.NewVideos.Select(v => v.Title).Should().BeEquivalentTo(["Listed", "Stream livefeed001", "Feed waitfeed001"]);
        var saved = (await _videos.GetByChannelIdAsync(channel.Id)).ToDictionary(v => v.Url.Split("v=")[1]);
        saved.Should().HaveCount(3);
        saved["livefeed001"].LiveStatus.Should().Be(VideoLiveStatus.Live);
        saved["waitfeed001"].LiveStatus.Should().Be(VideoLiveStatus.Upcoming);
        saved["waitfeed001"].LiveStartsAt.Should().BeCloseTo(now.AddHours(2), TimeSpan.FromMinutes(1));
        output.Should().Contain(line => line.Contains("(from the feed)"));
    }

    [Fact]
    public async Task PlaylistCheck_ReadsItsOwnFeedAndAddsTheStreamToThePlaylist()
    {
        _feed = "<rss version=\"2.0\"><channel><title>x</title><item><title>On air</title>" +
                $"<link>https://live.example/show</link><pubDate>{DateTime.UtcNow:r}</pubDate></item></channel></rss>";
        var playlist = await _playlists.AddAsync(new Playlist
        {
            Url = "https://www.youtube.com/playlist?list=PLfeed",
            Name = "Feed playlist",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, new FakeYtDlpRunner
        {
            FetchHandler = (url, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], url.Contains("live.example")
                ? new VideoData { ID = "show", Title = "On air now", LiveStatus = LiveStatus.IsLive }
                : new VideoData { Title = "Source", Entries = [new VideoData { ID = "listed00001", Title = "Listed" }] }))
        }, feeds: new LivestreamFeedReader((url, _, _, _) =>
        {
            _feedsRead.Add(url);
            return Task.FromResult(_feed);
        }));
        await service.SetPlaylistFeedAsync(playlist.Id, " https://live.example/feed.xml ");

        await service.CheckPlaylistForNewVideosAsync(playlist.Id);

        _feedsRead.Should().Equal("https://live.example/feed.xml");
        var video = await _videos.GetByUrlAsync("https://live.example/show");
        video!.LiveStatus.Should().Be(VideoLiveStatus.Live);
        _context.PlaylistVideos.Count(link => link.PlaylistId == playlist.Id && link.VideoId == video.Id).Should().Be(1);
    }

    [Theory]
    [InlineData(false, 7)]
    [InlineData(true, 0)]
    public async Task WithoutWatchingOrDays_NoFeedIsRead(bool watch, int days)
    {
        _settings.Livestreams.Watch = watch;
        _settings.Livestreams.FeedDays = days;
        var channel = await AddChannelAsync();

        await Service().CheckChannelForNewVideosAsync(channel.Id);

        _feedsRead.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("this is not xml")]
    public async Task AFeedThatCannotBeRead_DoesNotFailTheCheck(string? feed)
    {
        _feed = feed;
        var channel = await AddChannelAsync();

        var result = await Service().CheckChannelForNewVideosWithDetailsAsync(channel.Id);

        result.Success.Should().BeTrue();
        result.NewVideos.Should().ContainSingle();
        result.ToolOutput.Should().Contain(line => line.Contains("feed could not be read"));
    }

    [Fact]
    public async Task ChannelFeed_IsStoredOnlyWhenItIsNotTheSitesOwn()
    {
        var channel = await AddChannelAsync();
        var service = Service();

        await service.SetChannelFeedAsync(channel.Id, "https://example.com/feed");
        await _channels.UpdateAsync(channel);
        (await _channels.GetByIdAsync(channel.Id))!.FeedUrl.Should().Be("https://example.com/feed", "other changes leave it alone");
        await service.SetChannelFeedAsync(channel.Id, LivestreamFeedReader.DefaultFeed(channel));
        (await _channels.GetByIdAsync(channel.Id))!.FeedUrl.Should().BeNull();
        await service.Invoking(s => s.SetChannelFeedAsync(channel.Id, "not an address")).Should().ThrowAsync<ArgumentException>();
    }

    [Theory]
    [InlineData("https://www.youtube.com/channel/UCzzzzzzzzzzzzzzzzzzzzzz/videos", "UCzzzzzzzzzzzzzzzzzzzzzz")]
    [InlineData("https://www.youtube.com/@another", null)]
    [InlineData("https://www.youtube.com/@another/streams", null)]
    [InlineData("https://www.youtube.com/@feed/streams", ChannelId)]
    [InlineData("https://m.youtube.com/@Feed/", ChannelId)]
    public async Task ChangingTheAddressToAnotherChannel_StopsReadingTheOldFeed(string address, string? expected)
    {
        _feed = AtomFeed();
        var channel = await AddChannelAsync();
        var service = Service();

        await service.UpdateChannelUrlsAsync(channel.Id, [address]);
        await service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);

        _feedsRead.Should().Equal(expected == null ? [] : [$"https://www.youtube.com/feeds/videos.xml?channel_id={expected}"]);
        (await _channels.GetByIdAsync(channel.Id))!.ChannelId.Should().Be(expected, "without an ID in the address, a check fills it in");
    }

    [Fact]
    public void Parse_IgnoresEntriesWithoutAWebAddress()
    {
        LivestreamFeedReader.Parse("<rss><channel><item><link>file:///c:/x</link></item><item><title>no link</title></item></channel></rss>")
            .Should().BeEmpty();
    }
}
