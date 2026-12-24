using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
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
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>Videos a check finds, and has not downloaded, get a picture.</summary>
public sealed class CheckedVideoThumbnailTests : IDisposable
{
    private const string Id = "aaaaaaaaaaa";
    private const string Small = "https://i.example/aaaaaaaaaaa/small.jpg?sqp=1";
    private const string Large = "https://i.example/aaaaaaaaaaa/large.jpg?sqp=2";
    private const string Gateways = "Proton 1=socks5h://127.0.0.1:18120\nProton 2=socks5h://127.0.0.1:18121";

    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jo3ba-thumbs-" + Guid.NewGuid().ToString("N"));
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly AppSettings _settings;
    private readonly PictureHost _host = new();
    private readonly ConcurrentQueue<Uri?> _proxies = new();

    public CheckedVideoThumbnailTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        var factory = new TestDbContextFactory(options);
        _channels = new ChannelRepository(factory);
        _playlists = new PlaylistRepository(factory);
        _videos = new VideoRepository(factory);
        _settings = new AppSettings { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = _folder };
    }

    public void Dispose()
    {
        _connection.Dispose();
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    public enum Check { ChannelBackground, ChannelDetails, ChannelStreaming, PlaylistBackground, PlaylistDetails, PlaylistStreaming }

    /// <summary>An entry as yt-dlp --flat-playlist gives it: no thumbnail, only a list.</summary>
    private static VideoData FlatEntry() => new()
    {
        ID = Id,
        Title = "Video",
        Thumbnails =
        [
            new ThumbnailData { Url = Small, Width = 360, Height = 202 },
            new ThumbnailData { Url = Large, Width = 720, Height = 404 }
        ]
    };

    [Fact]
    public void Library_ShouldReadListsWithFlatPlaylistByDefault()
    {
        var flat = typeof(YoutubeDL).GetMethods().Single(m => m.Name == nameof(YoutubeDL.RunVideoDataFetch))
            .GetParameters().Single(p => p.Name == "flat");

        flat.DefaultValue.Should().Be(true, "checks rely on the quick list, so its entries have no single thumbnail");
    }

    [Fact]
    public void PictureUrl_ShouldBeTheThumbnailOrTheLargestInTheList()
    {
        VideoThumbnailSaver.PictureUrl(FlatEntry()).Should().Be(Large);
        var full = FlatEntry();
        full.Thumbnail = "https://i.example/full.webp";
        VideoThumbnailSaver.PictureUrl(full).Should().Be("https://i.example/full.webp");
        VideoThumbnailSaver.PictureUrl(new VideoData { Thumbnails = [new ThumbnailData { Url = Small }, new ThumbnailData { Url = Large }] })
            .Should().Be(Large, "yt-dlp lists the best one last");
        VideoThumbnailSaver.PictureUrl(new VideoData()).Should().BeNull();
        VideoThumbnailSaver.PictureUrl(new VideoData { Thumbnail = "file:///C:/secret.jpg" }).Should().BeNull();
    }

    [Theory]
    [InlineData(Check.ChannelBackground, false)]
    [InlineData(Check.ChannelDetails, true)]
    [InlineData(Check.ChannelStreaming, true)]
    [InlineData(Check.PlaylistBackground, false)]
    [InlineData(Check.PlaylistDetails, true)]
    [InlineData(Check.PlaylistStreaming, true)]
    public async Task Check_ShouldGiveANewVideoItsPicture(Check check, bool file)
    {
        await RunAsync(check);

        await AssertPictureAsync(Large, file);
        _proxies.Should().NotContain(p => p != null);
    }

    [Theory]
    [InlineData(Check.ChannelBackground, false)]
    [InlineData(Check.ChannelDetails, true)]
    [InlineData(Check.ChannelStreaming, true)]
    [InlineData(Check.PlaylistBackground, false)]
    [InlineData(Check.PlaylistDetails, true)]
    [InlineData(Check.PlaylistStreaming, true)]
    public async Task Check_ShouldGiveAKnownVideoWithoutOneItsPicture(Check check, bool file)
    {
        await AddKnownAsync();

        await RunAsync(check);

        await AssertPictureAsync(Large, file);
    }

    [Theory]
    [InlineData(Check.ChannelBackground)]
    [InlineData(Check.ChannelStreaming)]
    [InlineData(Check.PlaylistBackground)]
    [InlineData(Check.PlaylistStreaming)]
    public async Task Check_ThroughAVpn_ShouldSaveThePictureThroughItAndStoreNoAddress(Check check)
    {
        _settings.VpnGateways = Gateways;

        await RunAsync(check, route: "Proton 2");

        await AssertPictureAsync(null, file: true);
        _proxies.Should().Equal(new Uri("socks5://127.0.0.1:18121"));
    }

    private const string Proxy = "socks5h://user:secret@one.invalid:1080";

    [Theory]
    [InlineData(Check.ChannelStreaming)]
    [InlineData(Check.PlaylistStreaming)]
    public async Task Check_WithTheProxyOfSettings_ShouldSaveThePictureThroughIt(Check check)
    {
        _settings.Proxy = new ProxySettings { IsEnabled = true, UseList = true, ProxyList = Proxy };

        await RunAsync(check);

        await AssertPictureAsync(Large, file: true);
        _proxies.Should().Equal(new Uri("socks5://user:secret@one.invalid:1080"));
    }

    [Theory]
    [InlineData(null, null, Proxy)]
    [InlineData(VpnRoutes.Direct, Gateways, Proxy)]
    [InlineData("Proton 1", Gateways, "socks5h://127.0.0.1:18120")]
    public async Task Feed_ShouldGoTheWayOfTheCheck(string? route, string? gateways, string expected)
    {
        _settings.VpnGateways = gateways ?? string.Empty;
        _settings.Proxy = new ProxySettings { IsEnabled = true, UseList = true, ProxyList = Proxy };

        await new LivestreamFeedReader(Saver()).ReadAsync("https://site.invalid/feed.xml", route, null, CancellationToken.None);

        _proxies.Should().Equal(new Uri(expected.Replace("socks5h", "socks5")));
        _host.Requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PicturesAndFeeds_WithoutAProxyThatCanBeUsed_ShouldNeverBeFetchedDirectly(bool resting)
    {
        _settings.Proxy = new ProxySettings { IsEnabled = true, UseList = true, ProxyList = resting ? Proxy : "nothing usable" };
        var saver = Saver();
        saver.ProxyRotator.Rest(Proxy, "RateLimited");

        (await saver.SaveAsync([Request(1)], null, null, CancellationToken.None)).Should().BeEmpty();
        (await new LivestreamFeedReader(saver).ReadAsync("https://site.invalid/feed.xml", null, null, CancellationToken.None)).Should().BeNull();

        _proxies.Should().BeEmpty();
    }

    [Fact]
    public async Task Check_OnAppDefaultWithAVpnPool_ShouldUseTheRouteTheCheckWorkedOn()
    {
        _settings.VpnGateways = Gateways;
        string? used = null;

        await RunAsync(Check.ChannelBackground, onFetch: proxy => used = proxy);

        await AssertPictureAsync(null, file: true);
        _proxies.Should().Equal(new Uri(used!.Replace("socks5h", "socks5")));
    }

    [Fact]
    public async Task Check_OnDirectWithAVpnPool_ShouldStoreTheAddress()
    {
        _settings.VpnGateways = Gateways;

        await RunAsync(Check.ChannelBackground, route: VpnRoutes.Direct);

        await AssertPictureAsync(Large, file: false);
        _host.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Saver_WhenNoRouteAnswers_ShouldNeverFetchDirectly()
    {
        _settings.VpnGateways = Gateways;
        var vpn = new Mock<IVpnGatewayManager>();
        vpn.Setup(v => v.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync((false, "down"));

        var saved = await Saver(vpn.Object).SaveAsync([Request(1)], null, null, CancellationToken.None);

        saved.Should().BeEmpty();
        _proxies.Should().BeEmpty();
    }

    [Fact]
    public async Task Saver_WithAnUnknownRoute_ShouldNeverFetchDirectly()
    {
        var saved = await Saver().SaveAsync([Request(1)], "Removed", null, CancellationToken.None);

        saved.Should().BeEmpty();
        _proxies.Should().BeEmpty();
    }

    [Fact]
    public async Task Saver_WhenTheHostIsDown_ShouldStopAfterAFewFailures()
    {
        _host.Status = HttpStatusCode.ServiceUnavailable;

        var saved = await Saver().SaveAsync(Enumerable.Range(1, 200).Select(Request).ToList(), null, null, CancellationToken.None);

        saved.Should().BeEmpty();
        _host.Requests.Count.Should().BeInRange(10, 20);
        Directory.Exists(_folder).Should().BeFalse();
    }

    [Fact]
    public async Task Saver_WhenTheHostHangs_ShouldGiveUpAtItsTimeLimit()
    {
        _host.Hang = true;

        var saved = await Saver(limit: TimeSpan.FromMilliseconds(100)).SaveAsync([Request(1)], null, null, CancellationToken.None);

        saved.Should().BeEmpty();
    }

    [Fact]
    public async Task Check_WhenThePictureFails_ShouldStillSucceedAndKeepTheAddress()
    {
        _host.Status = HttpStatusCode.NotFound;

        await RunAsync(Check.ChannelStreaming);

        await AssertPictureAsync(Large, file: false);
    }

    [Fact]
    public async Task SetThumbnailsIfMissing_ShouldNeverReplaceAStoredOne()
    {
        var known = await AddKnownAsync(url: "https://mine/a.jpg", file: @"C:\mine\a.jpg");

        (await _videos.SetThumbnailsIfMissingAsync([(known.Id, Large, "other.jpg"), (-1, Large, null)])).Should().Be(0);

        var stored = (await _videos.GetAllAsync()).Single();
        stored.ThumbnailUrl.Should().Be("https://mine/a.jpg");
        stored.ThumbnailFilePath.Should().Be(@"C:\mine\a.jpg");
    }

    private VideoThumbnailSaver Saver(IVpnGatewayManager? vpn = null, TimeSpan? limit = null) => new(_settings, vpn, proxy =>
    {
        _proxies.Enqueue(proxy);
        return _host;
    })
    { TimeLimit = limit ?? TimeSpan.FromSeconds(60) };

    private ThumbnailRequest Request(int id) => new(id, Large, Path.Combine(_folder, id.ToString()));

    private Task<Video> AddKnownAsync(string? url = null, string? file = null) => _videos.AddAsync(new Video
    {
        Url = $"https://www.youtube.com/watch?v={Id}",
        Title = "Video",
        ThumbnailUrl = url,
        ThumbnailFilePath = file,
        Status = DownloadStatus.Queued,
        CreatedAt = DateTime.UtcNow
    });

    private async Task RunAsync(Check check, string? route = null, Action<string?>? onFetch = null)
    {
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, options, _) =>
            {
                onFetch?.Invoke(options?.Proxy);
                return Task.FromResult(new RunResult<VideoData>(true, [], new VideoData { Title = "Source", Entries = [FlatEntry()] }));
            }
        };
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, runner, thumbnails: Saver());
        if (check <= Check.ChannelStreaming)
        {
            var id = (await _channels.AddAsync(new Channel { Url = "https://youtube.com/@c", Name = "Source", IsSubscribed = true, VpnRoute = route })).Id;
            if (check == Check.ChannelBackground)
                await service.CheckChannelForNewVideosAsync(id);
            else
                (check == Check.ChannelDetails
                    ? await service.CheckChannelForNewVideosWithDetailsAsync(id)
                    : await service.CheckChannelForNewVideosStreamingAsync(id, _ => { })).Success.Should().BeTrue();
            return;
        }

        var playlist = (await _playlists.AddAsync(new Playlist { Url = "https://youtube.com/playlist?list=p", Name = "Source", IsSubscribed = true, VpnRoute = route })).Id;
        if (check == Check.PlaylistBackground)
            await service.CheckPlaylistForNewVideosAsync(playlist);
        else
            (check == Check.PlaylistDetails
                ? await service.CheckPlaylistForNewVideosWithDetailsAsync(playlist)
                : await service.CheckPlaylistForNewVideosStreamingAsync(playlist, _ => { })).Success.Should().BeTrue();
    }

    private async Task AssertPictureAsync(string? url, bool file)
    {
        var video = (await _videos.GetAllAsync()).Should().ContainSingle().Subject;
        video.ThumbnailUrl.Should().Be(url);
        if (!file)
        {
            video.ThumbnailFilePath.Should().BeNull();
            video.ThumbnailDisplay.Should().Be(url);
            return;
        }

        var expected = Path.Combine(_folder, ".thumbs", "Source", Id + ".jpg");
        video.ThumbnailFilePath.Should().Be(expected);
        video.ThumbnailDisplay.Should().Be(expected);
        File.ReadAllBytes(expected).Should().Equal(PictureHost.Picture);
        Directory.GetFiles(Path.GetDirectoryName(expected)!).Should().ContainSingle("no half-written file is left");
    }

    private sealed class PictureHost : HttpMessageHandler
    {
        public static readonly byte[] Picture = [0xFF, 0xD8, 0xFF, 1, 2, 3];
        public ConcurrentQueue<Uri> Requests { get; } = new();
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public bool Hang { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request.RequestUri!);
            if (Hang)
                await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(Status) { Content = new ByteArrayContent(Picture) };
        }
    }
}
