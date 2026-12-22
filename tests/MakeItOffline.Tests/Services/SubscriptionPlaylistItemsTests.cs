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
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Checks of a channel or playlist with an item list such as <c>1,3,5-7</c> (yt-dlp --playlist-items), its own or its
/// download profile's, with the order, "at most N new videos" and "stop after known videos". Also the referer and the
/// certificate choice of Settings → Network, which checks use as downloads do.
/// </summary>
public sealed class SubscriptionPlaylistItemsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly ProfileRepository _profiles;
    private readonly AppSettings _settings = new() { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads" };
    private static readonly string[] Ids = ["itm00000001", "itm00000002", "itm00000003", "itm00000004", "itm00000005"];

    public SubscriptionPlaylistItemsTests()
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
    [InlineData(SubscriptionServiceTests.ChannelCheck.Background)]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Details)]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Streaming)]
    public async Task ChannelCheck_AsksForItsItemList_AndNoStartOrEnd(SubscriptionServiceTests.ChannelCheck check)
    {
        var channel = await AddChannelAsync();
        var runner = Returning(Ids);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, runner);
        await service.SetChannelPlaylistRangeAsync(channel.Id, PlaylistRange.Of(null, null, null, "1,3,5-7"));

        await CheckChannelAsync(service, check, channel.Id);

        // The channel's plain address is first asked for its tabs, which this one does not have
        runner.FetchCalls.Should().HaveCount(2);
        var fetch = runner.FetchCalls[1].Options!;
        YtDlpArgs.Values(fetch, "--playlist-items").Should().Equal("1,3,5-7");
        YtDlpArgs.Values(fetch, "--playlist-start").Should().BeEmpty();
        YtDlpArgs.Values(fetch, "--playlist-end").Should().BeEmpty();
    }

    [Fact]
    public async Task ChannelCheck_ReadsNoMoreEntriesThanTheListNames()
    {
        var channel = await AddChannelAsync();
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, Returning(Ids));
        await service.SetChannelPlaylistRangeAsync(channel.Id, PlaylistRange.Of(null, null, null, "4,9"));

        var result = await service.CheckChannelForNewVideosStreamingAsync(channel.Id, _ => { });

        result.NewVideos.Should().HaveCount(2, "the list names two items");
    }

    [Fact]
    public async Task ChannelCheck_WithAnItemList_DoesNotStopAfterKnownVideos_AndTakesAtMostTheNewVideosSet()
    {
        _settings.StopCheckAfterKnownVideos = 2;
        var channel = await AddChannelAsync();
        foreach (var id in Ids.Take(3))
            await AddDownloadedAsync(id);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, Returning(Ids));
        await service.SetChannelPlaylistRangeAsync(channel.Id, PlaylistRange.Of(null, null, 1, "1-5"));

        var result = await service.CheckChannelForNewVideosStreamingAsync(channel.Id, _ => { });

        result.StoppedEarly.Should().BeFalse();
        result.NewVideos.Select(v => v.Url).Should().Equal("https://www.youtube.com/watch?v=itm00000004");
        service.KnownVideoLimitFor((await _channels.GetByIdAsync(channel.Id))!).Should().Be(0);
    }

    [Fact]
    public async Task ChannelCheck_WithoutAListOfItsOwn_UsesItsProfilesList_InItsProfilesOrder()
    {
        var profile = await _profiles.AddAsync(new DownloadProfile { Name = "Picked", PlaylistItems = "2,4", PlaylistOrder = PlaylistOrder.Reverse });
        var channel = await AddChannelAsync();
        var runner = Returning(Ids);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, runner);
        await service.SetChannelDownloadProfileAsync(channel.Id, profile.Id);

        await service.CheckChannelForNewVideosAsync(channel.Id);

        var fetch = runner.FetchCalls.Last().Options!;
        YtDlpArgs.Values(fetch, "--playlist-items").Should().Equal("2,4");
        YtDlpArgs.Count(fetch, "--playlist-reverse").Should().Be(1);
    }

    [Fact]
    public async Task PlaylistCheck_UsesItsItemList_InEveryKindOfCheck()
    {
        var playlist = await _playlists.AddAsync(new Playlist
        {
            Url = "https://www.youtube.com/playlist?list=items",
            Name = "Items",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        var runner = Returning(Ids);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, runner);
        await service.SetPlaylistPlaylistRangeAsync(playlist.Id, PlaylistRange.Of(null, null, null, "3-5"));

        await service.CheckPlaylistForNewVideosAsync(playlist.Id);
        await service.CheckPlaylistForNewVideosWithDetailsAsync(playlist.Id);
        await service.CheckPlaylistForNewVideosStreamingAsync(playlist.Id, _ => { });

        runner.FetchCalls.Should().HaveCount(3).And.OnlyContain(call =>
            YtDlpArgs.Values(call.Options!, "--playlist-items").SequenceEqual(new[] { "3-5" }) &&
            YtDlpArgs.Values(call.Options!, "--playlist-end").Count == 0);
    }

    [Fact]
    public async Task SetRange_SavesTheList_AndRefusesABadOne_KeepingTheOldRange()
    {
        var channel = await AddChannelAsync();
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, Returning(Ids));
        await service.SetChannelPlaylistRangeAsync(channel.Id, PlaylistRange.Of(null, null, null, "1, 3"));

        PlaylistRange.Of((await _channels.GetByIdAsync(channel.Id))!).Items.Should().Be("1,3");

        var bad = () => service.SetChannelPlaylistRangeAsync(channel.Id, PlaylistRange.Of(null, null, null, "1,7-5"));
        var both = () => service.SetChannelPlaylistRangeAsync(channel.Id, PlaylistRange.Of(2, null, null, "1,3"));

        await bad.Should().ThrowAsync<ArgumentException>().WithMessage("In \"7-5\", the last item comes before the first one.*");
        await both.Should().ThrowAsync<ArgumentException>().WithMessage("Use either the item list or From item and To item, not both.*");
        PlaylistRange.Of((await _channels.GetByIdAsync(channel.Id))!).Items.Should().Be("1,3");

        await service.SetChannelPlaylistRangeAsync(channel.Id, PlaylistRange.None);
        (await _channels.GetByIdAsync(channel.Id))!.PlaylistItems.Should().BeNull();
    }

    [Fact]
    public async Task SavingAChannelReadBeforehand_KeepsTheListSetMeanwhile()
    {
        var channel = await AddChannelAsync();
        var stale = (await _channels.GetByIdAsync(channel.Id))!;
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, Returning(Ids));
        await service.SetChannelPlaylistRangeAsync(channel.Id, PlaylistRange.Of(null, null, null, "2"));

        stale.Name = "Renamed";
        await _channels.UpdateAsync(stale);

        (await _channels.GetByIdAsync(channel.Id))!.PlaylistItems.Should().Be("2");
    }

    [Fact]
    public async Task Checks_UseTheRefererAndCertificateChoiceOfSettings()
    {
        _settings.Network.Referer = "https://example.com/embed";
        _settings.Network.SkipCertificateChecks = true;
        var channel = await AddChannelAsync();
        var runner = Returning(Ids);

        await new SubscriptionService(_channels, _playlists, _videos, _settings, runner).CheckChannelForNewVideosAsync(channel.Id);

        var fetch = runner.FetchCalls.Single().Options!;
        YtDlpArgs.Values(fetch, "--referer").Should().Equal("https://example.com/embed");
        YtDlpArgs.Count(fetch, "--no-check-certificates").Should().Be(1);
    }

    private Task<Channel> AddChannelAsync() => _channels.AddAsync(new Channel
    {
        Url = "https://www.youtube.com/@items",
        Name = "Items",
        IsSubscribed = true,
        CreatedAt = DateTime.UtcNow
    });

    private static FakeYtDlpRunner Returning(string[] ids) => new()
    {
        FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
        {
            Title = "Items",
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
