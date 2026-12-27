using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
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

/// <summary>YouTube's "Latest" list ends early on very large channels; the videos it leaves out are in "Oldest".</summary>
public sealed class OldestVideosTests : IDisposable
{
    private const string ChannelId = "UCabcdefghijklmnopqrstuv";
    private const string Address = "https://www.youtube.com/@big/videos";
    private const int Listed = OldestVideos.MinListed;

    /// <summary>The newest video is 0; the list yt-dlp gets ends at <see cref="Listed"/>, the channel does not.</summary>
    private int _total = Listed + 70;
    private readonly FakeYouTube _youTube;
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly ChannelRepository _channels;
    private readonly VideoRepository _videos;
    private readonly AppSettings _settings = new() { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads" };
    private readonly SubscriptionService _service;
    private string? _listChannelId = ChannelId;

    public OldestVideosTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        var factory = new TestDbContextFactory(options);
        _channels = new ChannelRepository(factory);
        _videos = new VideoRepository(factory);
        _youTube = new FakeYouTube(() => Enumerable.Range(0, _total).Reverse().Select(Id).ToList());
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "Big",
                ChannelID = _listChannelId,
                Entries = Enumerable.Range(0, Math.Min(_total, Listed)).Select(n => new VideoData { ID = Id(n), Title = $"Video {n}" }).ToArray()
            }))
        };
        _service = new SubscriptionService(_channels, new PlaylistRepository(factory), _videos, _settings, runner) { OldestVideosHandler = _youTube.For };
    }

    public void Dispose() => _connection.Dispose();

    private static string Id(int n) => $"big{n:00000000}";

    private async Task<Channel> AddChannelAsync(DateTime? checkedAt = null)
    {
        var channel = new Channel { Name = "Big", Url = Address, IsSubscribed = true, LastChecked = checkedAt };
        await _channels.AddAsync(channel);
        return channel;
    }

    [Fact]
    public async Task Check_AddsTheVideosTheLatestListLeavesOut()
    {
        var channel = await AddChannelAsync();

        var result = await _service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);

        result.Success.Should().BeTrue();
        result.TotalEntriesFound.Should().Be(_total);
        result.NewVideos.Select(video => video.Url).Should().Equal(Enumerable.Range(0, _total).Select(n => SubscriptionEntries.YouTubeWatchUrl + Id(n)),
            "the older videos follow, newest first like the rest");
        var oldest = result.NewVideos[^1];
        oldest.Title.Should().Be($"Old {Id(_total - 1)}");
        oldest.Duration.Should().Be(TimeSpan.FromSeconds(572));
        oldest.ViewCount.Should().Be(44_000);
        _youTube.Pages.Should().Be(4, "70 older videos are on three pages, and the fourth has only known ones");
        _youTube.Proxies.Should().Equal([null]);
    }

    [Fact]
    public async Task Check_AsksForOnePageWhenTheListIsComplete()
    {
        _total = Listed;
        var channel = await AddChannelAsync();

        var result = await _service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);

        result.TotalEntriesFound.Should().Be(Listed);
        _youTube.Pages.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Check_HoldsLateFindsOfAKnownChannelFromAutomaticDownloads(bool checkedBefore)
    {
        var channel = await AddChannelAsync(checkedBefore ? DateTime.UtcNow.AddDays(-1) : null);

        var result = await _service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);

        result.NewVideos.Count(video => video.IsHeldOlderVideo).Should().Be(checkedBefore ? 70 : 0);
    }

    [Fact]
    public async Task Check_FindsThemAlthoughItStopsAfterKnownVideos()
    {
        _settings.StopCheckAfterKnownVideos = 5;
        var channel = await AddChannelAsync();
        var all = _total;
        _total = Listed;
        await _service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);
        _total = all;

        var result = await _service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);
        var again = await _service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);

        result.NewVideos.Should().HaveCount(5 + 70);
        again.NewVideos.Should().HaveCount(5, "the older videos are known now");
    }

    [Fact]
    public async Task Check_KeepsWhatItFoundWhenAPageFails()
    {
        _youTube.FailFromPage = 2;
        var channel = await AddChannelAsync();

        var result = await _service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);

        result.Success.Should().BeTrue();
        result.TotalEntriesFound.Should().Be(Listed + 30);
        (await _channels.GetByIdAsync(channel.Id))!.LastCheckWarnings.Should().Contain("Not all of the oldest videos could be read");
    }

    [Fact]
    public async Task Check_AsksNothingWithoutAChannelIdOrForPartOfTheList()
    {
        _listChannelId = null;
        var channel = await AddChannelAsync();
        await _service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);
        _youTube.Requests.Should().Be(0);
    }

    [Fact]
    public async Task Check_ReadsThemThroughTheChannelsVpnRoute()
    {
        _settings.VpnGateways = "West=socks5h://127.0.0.1:18199";
        var channel = await AddChannelAsync();

        await _service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);

        _youTube.Proxies.Should().Equal(new Uri("socks5://127.0.0.1:18199"));
    }

    [Theory]
    [InlineData("9:32", 572f)]
    [InlineData("1:02:03", 3723f)]
    [InlineData("LIVE", null)]
    [InlineData(null, null)]
    public void Seconds_ReadsTheLengthOnAPicture(string? text, float? seconds) => OldestVideos.Seconds(text).Should().Be(seconds);

    [Theory]
    [InlineData("44K views", 44_000L)]
    [InlineData("5.6M views", 5_600_000L)]
    [InlineData("1 view", 1L)]
    [InlineData("No views", null)]
    [InlineData("13 years ago", null)]
    public void ViewsOf_ReadsRoundedNumbers(string text, long? views) => OldestVideos.ViewsOf(text).Should().Be(views);

    [Fact]
    public void DateOf_CountsBackFromToday()
    {
        OldestVideos.DateOf("13 years ago").Should().BeCloseTo(DateTime.UtcNow.AddYears(-13), TimeSpan.FromMinutes(1));
        OldestVideos.DateOf("Streamed 2 weeks ago").Should().BeCloseTo(DateTime.UtcNow.AddDays(-14), TimeSpan.FromMinutes(1));
        OldestVideos.DateOf("44K views").Should().BeNull();
    }

    /// <summary>Answers like YouTube's own page: the tab with its three lists, then 30 videos a page, oldest first.</summary>
    private sealed class FakeYouTube(Func<List<string>> oldestFirst)
    {
        public List<Uri?> Proxies { get; } = [];
        public int Requests { get; private set; }
        public int Pages { get; private set; }
        public int FailFromPage { get; set; } = int.MaxValue;

        public HttpMessageHandler For(Uri? proxy)
        {
            Proxies.Add(proxy);
            return new Handler(this);
        }

        private string? Answer(JsonNode request)
        {
            Requests++;
            if (request["browseId"] is { } id)
            {
                id.GetValue<string>().Should().Be(ChannelId);
                return JsonSerializer.Serialize(new { chips = new[] { "Latest", "Popular", "Oldest" }.Select(name => new { chipViewModel = new { text = name, tapCommand = Next(name + ":0") } }) });
            }

            var token = request["continuation"]!.GetValue<string>().Split(':');
            token[0].Should().Be("Oldest");
            var from = int.Parse(token[1]);
            if (from / 30 + 1 >= FailFromPage)
                return null;
            Pages++;
            var items = oldestFirst().Skip(from).Take(30).Select(object (video) => new
            {
                lockupViewModel = new
                {
                    contentId = video,
                    contentType = "LOCKUP_CONTENT_TYPE_VIDEO",
                    contentImage = new { image = new { sources = new[] { new { url = $"https://i.ytimg.com/vi/{video}/hq720.jpg" } } }, badges = new[] { new { thumbnailBadgeViewModel = new { text = "9:32" } } } },
                    metadata = new { lockupMetadataViewModel = new { title = new { content = "Old " + video }, metadata = new { parts = new[] { new { text = new { content = "44K views" } }, new { text = new { content = "13 years ago" } } } } } }
                }
            });
            return JsonSerializer.Serialize(new { items = items.Append(new { continuationItemRenderer = Next($"Oldest:{from + 30}") }) });
        }

        private static object Next(string token) => new { continuationCommand = new { token } };

        private sealed class Handler(FakeYouTube owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var answer = owner.Answer(JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!);
                return answer == null
                    ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
            }
        }
    }
}
