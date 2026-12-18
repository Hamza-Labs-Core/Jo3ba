using System;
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
using YoutubeDLSharp.Options;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The playlist order of a download profile (Tartube's playlist_reverse and playlist_random): checks of the channels
/// and playlists with the profile ask yt-dlp for their items in that order. Also the site options of Settings →
/// Network, which checks use as downloads do.
/// </summary>
public sealed class SubscriptionPlaylistOrderTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly ProfileRepository _profiles;
    private readonly AppSettings _settings = new() { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads" };
    private static readonly string[] Ids = ["ord00000001", "ord00000002", "ord00000003", "ord00000004", "ord00000005"];

    public SubscriptionPlaylistOrderTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        var factory = new TestDbContextFactory(options);
        _channels = new ChannelRepository(factory);
        _playlists = new PlaylistRepository(factory);
        _videos = new VideoRepository(factory);
        _profiles = new ProfileRepository(factory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Theory]
    [InlineData(PlaylistOrder.Normal, null)]
    [InlineData(PlaylistOrder.Reverse, "--playlist-reverse")]
    [InlineData(PlaylistOrder.Random, "--playlist-random")]
    public void ApplyTo_AddsTheSwitchOfTheOrder(PlaylistOrder order, string? flag)
    {
        var options = new OptionSet();

        PlaylistOrders.ApplyTo(options, order);

        PlaylistOrders.Flag(order).Should().Be(flag);
        YtDlpArgs.Count(options, "--playlist-reverse").Should().Be(order == PlaylistOrder.Reverse ? 1 : 0);
        YtDlpArgs.Count(options, "--playlist-random").Should().Be(order == PlaylistOrder.Random ? 1 : 0);
    }

    [Theory]
    [InlineData(PlaylistOrder.Normal, 5)]
    [InlineData(PlaylistOrder.Reverse, 0)]
    [InlineData(PlaylistOrder.Random, 0)]
    public void KnownVideoLimit_IsOff_WhenTheNewestDoNotComeFirst(PlaylistOrder order, int expected) =>
        PlaylistOrders.KnownVideoLimit(5, order).Should().Be(expected);

    [Fact]
    public void OrderOfAProfile_IsNormal_WithoutAProfile()
    {
        PlaylistOrders.Of(null).Should().Be(PlaylistOrder.Normal);
        PlaylistOrders.For(new Channel { Name = "c", Url = "u", DownloadProfile = new DownloadProfile { Name = "p", PlaylistOrder = PlaylistOrder.Random } })
            .Should().Be(PlaylistOrder.Random);
    }

    [Theory]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Background)]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Details)]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Streaming)]
    public async Task ChannelCheck_AsksForTheItemsInItsProfilesOrder(SubscriptionServiceTests.ChannelCheck check)
    {
        var channel = await AddChannelWithProfileAsync(PlaylistOrder.Reverse);
        var runner = Returning(Ids);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, runner);

        await CheckChannelAsync(service, check, channel.Id);

        var fetch = runner.FetchCalls.Should().ContainSingle().Subject.Options!;
        YtDlpArgs.Count(fetch, "--playlist-reverse").Should().Be(1);
        YtDlpArgs.Count(fetch, "--playlist-random").Should().Be(0);
    }

    [Fact]
    public async Task ChannelCheck_WithoutAProfile_KeepsTheSitesOrder()
    {
        var channel = await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@order", Name = "Order", IsSubscribed = true, CreatedAt = DateTime.UtcNow });
        var runner = Returning(Ids);

        await new SubscriptionService(_channels, _playlists, _videos, _settings, runner).CheckChannelForNewVideosAsync(channel.Id);

        YtDlpArgs.Count(runner.FetchCalls.Single().Options!, "--playlist-reverse", "--playlist-random").Should().Be(0);
    }

    [Fact]
    public async Task ChannelCheck_InAnotherOrder_DoesNotStopAfterKnownVideos()
    {
        _settings.StopCheckAfterKnownVideos = 2;
        var channel = await AddChannelWithProfileAsync(PlaylistOrder.Reverse);
        foreach (var id in Ids.Take(3))
            await AddDownloadedAsync(id);

        var result = await new SubscriptionService(_channels, _playlists, _videos, _settings, Returning(Ids))
            .CheckChannelForNewVideosStreamingAsync(channel.Id, _ => { });

        result.NewVideos.Select(v => v.Url).Should().Equal(
            "https://www.youtube.com/watch?v=ord00000004", "https://www.youtube.com/watch?v=ord00000005");
        result.StoppedEarly.Should().BeFalse();
    }

    [Fact]
    public async Task PlaylistCheck_UsesItsProfilesOrder_InEveryKindOfCheck()
    {
        var profile = await _profiles.AddAsync(new DownloadProfile { Name = "Shuffled", PlaylistOrder = PlaylistOrder.Random });
        var playlist = await _playlists.AddAsync(new Playlist
        {
            Url = "https://www.youtube.com/playlist?list=order",
            Name = "Order",
            IsSubscribed = true,
            DownloadProfileId = profile.Id,
            CreatedAt = DateTime.UtcNow
        });
        var runner = Returning(Ids);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, runner);

        await service.CheckPlaylistForNewVideosAsync(playlist.Id);
        await service.CheckPlaylistForNewVideosWithDetailsAsync(playlist.Id);
        await service.CheckPlaylistForNewVideosStreamingAsync(playlist.Id, _ => { });

        runner.FetchCalls.Should().HaveCount(3).And.OnlyContain(call =>
            YtDlpArgs.Count(call.Options!, "--playlist-random") == 1 && YtDlpArgs.Count(call.Options!, "--playlist-reverse") == 0);
    }

    [Fact]
    public async Task Checks_UseTheGeoBypassAndUserAgentOfSettings()
    {
        _settings.Network.GeoBypass = GeoBypassMode.Country;
        _settings.Network.GeoBypassCountry = "fr";
        _settings.Network.UserAgent = "Agent/1.0 (Test)";
        var channel = await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@site", Name = "Site", IsSubscribed = true, CreatedAt = DateTime.UtcNow });
        var runner = Returning(Ids);

        await new SubscriptionService(_channels, _playlists, _videos, _settings, runner).CheckChannelForNewVideosAsync(channel.Id);

        var fetch = runner.FetchCalls.Single().Options!;
        YtDlpArgs.Values(fetch, "--geo-bypass-country").Should().Equal("FR");
        YtDlpArgs.Values(fetch, "--user-agent").Should().Equal("Agent/1.0 (Test)");
    }

    private async Task<Channel> AddChannelWithProfileAsync(PlaylistOrder order)
    {
        var profile = await _profiles.AddAsync(new DownloadProfile { Name = $"Order {order}", PlaylistOrder = order });
        var channel = await _channels.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@order",
            Name = "Order",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        await new SubscriptionService(_channels, _playlists, _videos, _settings, Returning(Ids)).SetChannelDownloadProfileAsync(channel.Id, profile.Id);
        return channel;
    }

    private static FakeYtDlpRunner Returning(string[] ids) => new()
    {
        FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
        {
            Title = "Order",
            Entries = ids.Select(id => new VideoData { ID = id, Title = $"Video {id}" }).ToArray()
        }))
    };

    private async Task AddDownloadedAsync(string id) => await _videos.AddAsync(new Video
    {
        Url = $"https://www.youtube.com/watch?v={id}",
        Title = id,
        Status = DownloadStatus.Complete,
        CreatedAt = DateTime.UtcNow
    });

    private static async Task CheckChannelAsync(SubscriptionService service, SubscriptionServiceTests.ChannelCheck check, int channelId)
    {
        switch (check)
        {
            case SubscriptionServiceTests.ChannelCheck.Background:
                await service.CheckChannelForNewVideosAsync(channelId);
                break;
            case SubscriptionServiceTests.ChannelCheck.Details:
                await service.CheckChannelForNewVideosWithDetailsAsync(channelId);
                break;
            default:
                await service.CheckChannelForNewVideosStreamingAsync(channelId, _ => { });
                break;
        }
    }
}
